namespace Veltrix.Service.Monitoring;

using System.Collections.Concurrent;
using System.Threading.Channels;
using Veltrix.Core.Capabilities.Windows;
using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Veltrix.Service.State;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using static Veltrix.Core.Models.SystemControlIds;

public sealed partial class ApplicationAutomation(WindowsApplications applications, ApplicationProfileStore profiles,
    ApplicationExecutionBridge bridge, ApplicationAuthentication authentication,
    ITelemetryCapability telemetry, SqliteStateStore storage, IAuditLogger audit, ILogger<ApplicationAutomation> logger)
    : BackgroundService
{
    private readonly object _foregroundGate = new();
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly ConcurrentDictionary<string, ApplicationExecution> _results = new();
    private readonly Channel<(ApplicationExecution Execution, AuditEntry Audit)> _executionHistory =
        Channel.CreateBounded<(ApplicationExecution, AuditEntry)>(new BoundedChannelOptions(32)
        {
            SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest
        });
    private WindowsApplications.Foreground? _foreground;
    private WindowsApplications.Foreground? _focusedApp;
    private WindowsApplications.TiledEnvironment? _sharing;
    private CancellationTokenSource? _work;
    private long _generation;
    private DateTimeOffset _foregroundObservedAt;
    private volatile bool _windowsLocked;
    private Session? _session;
    private ApplicationExecution? _latest;
    private UserPreferences? _cachedPreferences;
    private sealed record SaverRequest(bool? Enabled, TaskCompletionSource<EnergySaverOverrideResult> Completion,
        CancellationToken Cancellation);
    private SaverRequest? _saverRequest;
    private bool _saverOverrideActive;
    private int _lastPowerSource;
    private int _displayChanged;
    private string? _manualSaverResult;
    private string? _energySaverRule;
    private ApplicationCapabilities _capabilities = new([], null, null, null, null, null, false);
    private DateTimeOffset _nextHelloCheck;
    private Task<bool>? _helloAvailability;
    private ApplicationExecutionBridge.Brightness? _managedBrightness;
    private ApplicationExecutionBridge.PowerReading? _managedPower;
    private bool? _managedSaver;
    private PowerSource _managedSaverSource;

    public ApplicationExecution? Latest => Volatile.Read(ref _latest);
    public ApplicationCapabilities Capabilities => Volatile.Read(ref _capabilities);
    public string? ManualSaverResult => Volatile.Read(ref _manualSaverResult);
    internal string? EnergySaverRule => Utility.Mode == UtilityMode.Disabled ? null : Volatile.Read(ref _energySaverRule);

    internal ApplicationCatalog GetCatalog(bool refresh)
    {
        if (refresh || applications.Discovery is { IsRefreshing: false, CompletedAt: null, Error: null })
            applications.RequestRefresh(refresh);
        var entries = applications.List(_results, Volatile.Read(ref _foreground)?.App.Id,
            out var discovery);
        return new(entries, Capabilities, profiles.Current.Baseline, bridge.Hardware, Utility, discovery);
    }

    public ApplicationProfile? SaveProfile(ApplicationProfileUpdate update)
    {
        var app = applications.Find(update.Id) ?? throw new ArgumentException("The application could not be found.");
        if (!applications.CanConfigure(app)) throw new ArgumentException("This application is excluded.");
        var original = profiles.Current.Profiles.GetValueOrDefault(app.Id);
        if (update.Profile is { } edited)
        {
            if (edited.Controls is null) throw new ArgumentException("The profile is missing its controls.");
            var savedControls = original?.GetControls();
            var updatedControls = edited.GetControls();
            IReadOnlyList<SystemControl>? metadata = null;
            foreach (var (id, control) in updatedControls)
            {
                if (control is null) throw new ArgumentException("A saved control is missing its value.");
                if (!control.Enabled || savedControls?.GetValueOrDefault(id)?.Value == control.Value) continue;
                metadata ??= DescribeApplicationControls(app, includeCurrent: false);
                var descriptor = metadata.FirstOrDefault(entry => entry.Id == id);
                if (descriptor?.CanConfigure != true || !descriptor.Accepts(control.Value))
                    throw new ArgumentException($"{descriptor?.Name ?? id} is unavailable or its value is invalid.");
            }
            if (updatedControls.GetValueOrDefault(PowerScheme) is { Enabled: true } newPlan &&
                updatedControls.GetValueOrDefault(PowerMode) is { Enabled: true } newMode &&
                (newPlan != savedControls?.GetValueOrDefault(PowerScheme) || newMode != savedControls?.GetValueOrDefault(PowerMode)))
                throw new ArgumentException("Choose a Windows power plan or a Windows power mode for this profile.");
        }
        var saved = profiles.Save(app.Id, update.Profile, app, update.ExpectedVersion, update.ExpectedModifiedAt);
        if (LocksApp(original) != LocksApp(saved)) CancelAccessPrompt(app.Id);
        lock (_foregroundGate)
        {
            if (_foreground?.App.Id == app.Id || _focusedApp?.App.Id == app.Id) _work?.Cancel();
        }
        Wake();
        return saved;
    }

    public void SaveBaseline(ApplicationBaseline baseline)
    {
        if (baseline.Brightness is < 10 or > 100 || baseline.Power is { } p && !Enum.IsDefined(p))
            throw new ArgumentException("Select supported baseline values.");
        profiles.Update(s => s with { Baseline = baseline });
        RequestRefresh();
    }

    internal async Task<EnergySaverOverrideResult> ChangeSaverOverrideAsync(bool? enabled, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(16));
        var completion = new TaskCompletionSource<EnergySaverOverrideResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_foregroundGate)
        {
            if (Utility.Mode == UtilityMode.Disabled || _windowsLocked)
                throw new InvalidOperationException("Enable the utility and unlock Windows to change Energy Saver.");
            if (_saverRequest is not null) throw new InvalidOperationException("An Energy Saver request is already queued.");
            _saverRequest = new(enabled, completion, deadline.Token);
            _work?.Cancel();
        }
        Wake();
        try { return await completion.Task.WaitAsync(deadline.Token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new TimeoutException("Windows did not confirm the Energy Saver setting in time."); }
        finally
        {
            lock (_foregroundGate)
            {
                if (_saverRequest?.Completion == completion) _saverRequest = null;
            }
        }
    }

    public void RequestRefresh()
    {
        lock (_foregroundGate)
        {
            Volatile.Write(ref _cachedPreferences, null);
            _work?.Cancel();
        }
        Wake();
    }

    private void Wake()
    {
        try { _wake.Release(); }
        catch (SemaphoreFullException) { }
    }

    private void Observe(nint window)
    {
        var observedAt = DateTimeOffset.UtcNow;
        try
        {
            CancelObsoleteAccessPrompt();
            var previous = Volatile.Read(ref _foreground);
            var previousFocus = Volatile.Read(ref _focusedApp);
            var desktop = applications.ResolveDesktop(window, previousFocus);
            var focused = desktop ?? (previousFocus is not null && previousFocus.App.Id != WindowsApplications.Desktop.Id &&
                previousFocus.Window == window && WindowsApplications.IsPresentable(window)
                ? previousFocus : applications.Resolve(window));
            if (window != WindowsApplications.CurrentWindow) return;
            if (focused is not null && LockWindow(focused, requestVerification: true)) return;
            _accessActivation.Observe(window, transient: applications.IsTransientWindow(window));
            if (desktop is null && applications.KeepsEnvironment(window, previousFocus)) return;
            var sharing = applications.DetectSharing(focused);
            lock (_foregroundGate)
            {
                if (_windowsLocked || !ReferenceEquals(_foreground, previous) || !ReferenceEquals(_focusedApp, previousFocus) ||
                    window != WindowsApplications.CurrentWindow) return;
                var focusChanged = !Equals(previousFocus, focused);
                var sharingChanged = sharing?.Monitor != _sharing?.Monitor ||
                    sharing is not null && (_sharing is null || !sharing.Windows.SequenceEqual(_sharing.Windows));
                var newEnvironment = sharing?.Monitor != _sharing?.Monitor ||
                    previous?.App.Id != (sharing is null ? focused?.App.Id : WindowsApplications.Sharing.Id);
                if (!newEnvironment && !focusChanged && !sharingChanged) return;
                _focusedApp = focused;
                _sharing = sharing;
                var foreground = sharing is null ? focused : newEnvironment
                    ? new(WindowsApplications.Sharing, focused!.Window, focused.ProcessId, focused.ProcessStart)
                    : previous;
                if (newEnvironment)
                {
                    _generation++;
                    _foregroundObservedAt = observedAt;
                    _work?.Cancel();
                    _companionAction = null;
                    Volatile.Write(ref _energySaverRule, null);
                    if (foreground is null) PublishLatest(null);
                    else if (Utility.Mode != UtilityMode.Disabled)
                    {
                        var nextProfile = profiles.Current.Profiles.GetValueOrDefault(foreground.App.Id);
                        PublishLatest(new(_generation, foreground.App, observedAt,
                            nextProfile?.Version ?? 0, nextProfile?.Enabled == true ? "Applying…" :
                                nextProfile is null ? "Not Configured" : "Configuration disabled",
                            TiledWindows: sharing?.Windows));
                    }
                }
                else
                {
                    if (sharing is null) _work?.Cancel();
                    else if (sharingChanged && Latest is { } snapshot)
                        PublishLatest(snapshot with { TiledWindows = sharing.Windows });
                }
                _foreground = foreground;
            }
            Wake();
        }
        catch (Exception ex) { logger.LogDebug(ex, "Could not resolve an interactive foreground window"); }
    }

    private void SessionChanged(object sender, SessionSwitchEventArgs args)
    {
        if (args.Reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)) return;
        lock (_foregroundGate)
        {
            _windowsLocked = args.Reason == SessionSwitchReason.SessionLock;
            if (_windowsLocked)
            {
                _manualControl?.Result.TrySetException(new InvalidOperationException("Windows locked before the system change."));
                _manualControl = null;
            }
            _work?.Cancel();
        }
        if (_windowsLocked) CancelAccessPrompt();
        Wake();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        try
        {
            foreach (var result in storage.LoadApplicationExecutions())
                _results[result.Application.Id] = result;
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or System.Text.Json.JsonException)
        { logger.LogWarning(ex, "Previous application execution results are unavailable"); }
        IDisposable? hook = null;
        IDisposable? powerEvents = null;
        IDisposable? audioEvents = null;
        var inventory = bridge.RefreshInventoryAsync(stoppingToken);
        SystemEvents.SessionSwitch += SessionChanged;
        using var discovery = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var refresh = RefreshCatalogAsync(discovery.Token);
        var history = PersistExecutionHistoryAsync(stoppingToken);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await ProcessRestoreAsync(stoppingToken);
                if (Volatile.Read(ref _cachedPreferences) is null)
                    Volatile.Write(ref _cachedPreferences, await storage.LoadPreferencesAsync(stoppingToken) ?? UserPreferences.FirstRun);
                if (Utility.Mode == UtilityMode.Disabled)
                {
                    hook?.Dispose();
                    if (hook is not null)
                    {
                        SystemEvents.DisplaySettingsChanged -= DisplayChanged;
                        SystemEvents.PowerModeChanged -= DevicesChanged;
                    }
                    hook = null;
                    powerEvents?.Dispose();
                    powerEvents = null;
                    audioEvents?.Dispose();
                    audioEvents = null;
                    await _wake.WaitAsync(stoppingToken);
                    continue;
                }
                if (hook is null)
                {
                    SystemEvents.DisplaySettingsChanged += DisplayChanged;
                    SystemEvents.PowerModeChanged += DevicesChanged;
                    bridge.InvalidateDevices();
                    hook = WindowsApplications.Observe(Observe, window => Volatile.Read(ref _foreground)?.Window == window,
                        ObserveShownWindow);
                    audioEvents = bridge.ObserveAudioDevices(() => { bridge.InvalidateDevices(); Wake(); });
                }
                powerEvents ??= WindowsEnergySaverStatus.Observe(Wake);
                Observe(WindowsApplications.CurrentWindow);
                using var work = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                WindowsApplications.Foreground? target;
                long generation;
                WindowsApplications.Foreground? focused;
                DateTimeOffset observedAt;
                bool locked;
                lock (_foregroundGate)
                {
                    _work = work;
                    target = _foreground;
                    focused = _focusedApp;
                    generation = _generation;
                    observedAt = _foregroundObservedAt;
                    locked = _windowsLocked;
                }
                try
                {
                    if (!locked) await TickAsync(target, focused, generation, observedAt, work.Token, stoppingToken);
                }
                catch (OperationCanceledException) when (work.IsCancellationRequested) { }
                catch (Exception ex) { logger.LogError(ex, "Application configuration could not be reconciled"); }
                finally
                {
                    lock (_foregroundGate) _work = null;
                }
                await _wake.WaitAsync(TimeSpan.FromSeconds(2), stoppingToken);
            }
        }
        finally
        {
            hook?.Dispose();
            powerEvents?.Dispose();
            audioEvents?.Dispose();
            SystemEvents.SessionSwitch -= SessionChanged;
            SystemEvents.DisplaySettingsChanged -= DisplayChanged;
            SystemEvents.PowerModeChanged -= DevicesChanged;
            CancelAccessPrompt();
            await discovery.CancelAsync();
            try { await refresh; }
            catch (OperationCanceledException) { }
            try { await inventory; }
            catch (OperationCanceledException) { }
            _executionHistory.Writer.TryComplete();
            try { await history; }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        }
    }

    private void DevicesChanged(object? sender, EventArgs args) { bridge.InvalidateDevices(); Wake(); }
    private void DisplayChanged(object? sender, EventArgs args)
    {
        Interlocked.Exchange(ref _displayChanged, 1);
        DevicesChanged(sender, args);
    }

    private async Task RefreshCatalogAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            if (Utility.Mode != UtilityMode.Disabled) await applications.RefreshAsync(false, token);
            await Task.Delay(TimeSpan.FromMinutes(2), token);
        }
    }

    private async Task TickAsync(WindowsApplications.Foreground? target, WindowsApplications.Foreground? focused,
        long generation, DateTimeOffset observedAt, CancellationToken token, CancellationToken stoppingToken)
    {
        var isSharing = target?.App.Id == WindowsApplications.Sharing.Id;
        ApplicationProfile? profile = null;
        var profileRead = false;
        bool Current()
        {
            if (token.IsCancellationRequested || generation != Interlocked.Read(ref _generation) ||
                !ReferenceEquals(target, Volatile.Read(ref _foreground))) return false;
            if (profileRead && target is not null &&
                !ReferenceEquals(profiles.Current.Profiles.GetValueOrDefault(target.App.Id), profile))
                return false;
            var latestWindow = WindowsApplications.CurrentWindow;
            if (isSharing)
            {
                var actualFocus = Volatile.Read(ref _focusedApp);
                if (actualFocus?.Window != latestWindow || !WindowsApplications.IsPresentable(latestWindow))
                    Observe(latestWindow);
                return !token.IsCancellationRequested && ReferenceEquals(target, Volatile.Read(ref _foreground));
            }
            if (target?.App.Id == WindowsApplications.Desktop.Id)
            {
                if (applications.ResolveDesktop(latestWindow, target) is not null || applications.KeepsEnvironment(latestWindow, target)) return true;
            }
            else if (latestWindow == target?.Window && WindowsApplications.IsPresentable(latestWindow) ||
                applications.KeepsEnvironment(latestWindow, target) && applications.ResolveDesktop(latestWindow, target) is null)
                return true;
            Observe(latestWindow);
            return target is null && !token.IsCancellationRequested;
        }

        if (!Current()) return;
        var settings = profiles.Current;
        profile = target is null ? null : settings.Profiles.GetValueOrDefault(target.App.Id);
        profileRead = true;
        var configurationReadAt = DateTimeOffset.UtcNow;
        var battery = await telemetry.GetBatteryInfoAsync(token);
        Volatile.Write(ref _lastPowerSource, (int)battery.PowerSource);
        if (Interlocked.Exchange(ref _displayChanged, 0) != 0)
            await bridge.RefreshDisplaysAsync(token);
        var now = DateTimeOffset.UtcNow;
        var initialCaps = Capabilities;
        if (_helloAvailability is { IsCompletedSuccessfully: true } helloProbe)
        {
            initialCaps = initialCaps with { WindowsHello = helloProbe.Result };
            _helloAvailability = null;
        }
        if (now >= _nextHelloCheck && _helloAvailability is not { IsCompleted: false })
        {
            _helloAvailability = Task.Run(ApplicationAuthentication.AvailableAsync);
            _ = _helloAvailability.ContinueWith(_ => Wake(), TaskScheduler.Default);
            _nextHelloCheck = now.AddSeconds(30);
        }
        var requestedControls = profile?.GetControls();
        string? Desired(string id)
        {
            if (requestedControls?.GetValueOrDefault(id) is not { Enabled: true } value ||
                value.Source.HasValue && value.Source != battery.PowerSource) return null;
            return value.Value;
        }
        var prefs = Volatile.Read(ref _cachedPreferences);
        if (prefs is null)
        {
            prefs = await storage.LoadPreferencesAsync(token) ?? UserPreferences.FirstRun;
            lock (_foregroundGate)
            {
                token.ThrowIfCancellationRequested();
                Volatile.Write(ref _cachedPreferences, prefs);
            }
        }
        var last = _session;
        if ((last is not null || target is not null) && last?.Generation != generation)
        {
            PublishSaverDetail(null);
            _session = target is null ? null : new(generation, target.App, observedAt);
            if (target is not null)
                logger.LogDebug("Application {Application} activation {Activation} observed at {ObservedAt}; configuration read at {ReadAt}",
                    target.App.Id, generation, observedAt, configurationReadAt);
        }
        var session = _session;
        if (session is not null && (session.ProfileVersion != (profile?.Version ?? 0) ||
            session.ProfileModifiedAt != profile?.ModifiedAt))
        {
            session.ProfileVersion = profile?.Version ?? 0;
            session.ProfileModifiedAt = profile?.ModifiedAt;
            session.Brightness.ResetRequest();
            session.Power.ResetRequest();
            session.Saver.ResetRequest();
            session.Controls.Clear();
        }

        // Observe power and saver before writing. A plan change can itself change Energy Saver.
        var readPower = bridge.ReadPower(battery.PowerSource);
        var powerModes = await bridge.ModesAsync(readPower, token);
        PublishCapabilities(initialCaps with
        {
            EnergySaver = battery.EnergySaverEnabled, Power = readPower?.Policy,
            PowerModes = powerModes, PowerLabel = readPower?.Label, CanControlSaver = bridge.CanControlSaver(battery)
        });

        var context = CreateAudit(target?.App.Name ?? "Energy Saver", now);
        if (session is not null)
        {
            if (session.PowerSource != battery.PowerSource)
            {
                session.PowerSource = battery.PowerSource;
                session.Power.NewObservationContext();
                session.Saver.NewObservationContext();
            }
            if (session.Power.Observe(readPower, battery.PowerSource,
                requestedControls?.GetValueOrDefault(PowerMode)?.RespectManualOverride != false))
            {
                _managedPower = null;
                _legacyOwned.Remove((PowerMode, battery.PowerSource));
            }
            if (session.Saver.Observe(battery.EnergySaverEnabled, battery.PowerSource,
                requestedControls?.GetValueOrDefault(EnergySaver)?.RespectManualOverride != false))
            {
                _managedSaver = null;
                _legacyOwned.Remove((EnergySaver, battery.PowerSource));
            }
        }
        ClearChangedOwnership(readPower, battery);
        if (await ProcessManualControlAsync(session, battery, stoppingToken))
        {
            battery = await telemetry.GetBatteryInfoAsync(stoppingToken);
            readPower = bridge.ReadPower(battery.PowerSource);
            session?.Saver.AcceptActual(battery.EnergySaverEnabled, battery.PowerSource);
            session?.Saver.ResetRequest();
        }
        SaverRequest? manual;
        lock (_foregroundGate) { manual = _saverRequest; _saverRequest = null; }
        if (manual is { Cancellation.IsCancellationRequested: false })
        {
            string detail;
            var verified = false;
            try
            {
                bool CanChangeSaver() => !manual.Cancellation.IsCancellationRequested && !_windowsLocked &&
                    Utility.Mode != UtilityMode.Disabled;
                if (!CanChangeSaver()) detail = "Energy Saver conditions changed before the request could finish.";
                else if (manual.Enabled is bool requested)
                {
                    var source = battery.PowerSource;
                    var result = await bridge.SetSaverAsync(requested, context, CanChangeSaver, manual.Cancellation, waitForPanel: true);
                    battery = await telemetry.GetBatteryInfoAsync(stoppingToken);
                    verified = result.Status.StartsWith("Windows confirms", StringComparison.Ordinal) &&
                        battery.PowerSource == source && battery.EnergySaverEnabled == requested;
                    detail = !verified && result.Status.StartsWith("Windows confirms", StringComparison.Ordinal)
                        ? "The Energy Saver reading changed before verification finished." : result.Status;
                    lock (_foregroundGate)
                    {
                        if (verified && CanChangeSaver())
                        {
                            Volatile.Write(ref _saverOverrideActive, true);
                            _managedSaver = null;
                            _legacyOwned.Remove((EnergySaver, source));
                        }
                    }
                    if (session is not null) session.Saver.Result = detail;
                }
                else
                {
                    var restoreError = await bridge.RestoreSaverAsync(manual.Cancellation);
                    battery = await telemetry.GetBatteryInfoAsync(stoppingToken);
                    if (restoreError is null)
                    {
                        Volatile.Write(ref _saverOverrideActive, false);
                        bridge.ResumeSaverPolicy();
                        session?.Saver.AcceptActual(battery.EnergySaverEnabled, battery.PowerSource);
                        session?.Saver.ReleaseOverride();
                        Wake();
                    }
                    detail = restoreError ?? "Energy Saver policy resumed.";
                    verified = restoreError is null;
                }
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
            { detail = "Windows did not confirm the Energy Saver setting in time."; }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Manual Energy Saver change could not be completed");
                detail = "Energy Saver control failed. See the agent log.";
            }
            PublishCapabilities(Capabilities with { EnergySaver = battery.EnergySaverEnabled });
            PublishSaverDetail(detail);
            SignalLiveChange();
            manual.Completion.TrySetResult(new(battery.EnergySaverEnabled, verified,
                Volatile.Read(ref _saverOverrideActive), detail));
        }
        var overrideActive = Volatile.Read(ref _saverOverrideActive);

        var active = Utility.Mode == UtilityMode.Active;
        var saverSetting = profile?.Enabled == true ? Desired(EnergySaver) : null;
        var saverPolicy = Enum.TryParse<ApplicationSaver>(saverSetting, out var savedSaver)
            ? (ApplicationSaver?)savedSaver : null;
        Volatile.Write(ref _energySaverRule, overrideActive || session?.Saver.Overridden == true ? "Manual override" :
            !active || prefs.RequireConfirmation ? "Automation paused" : saverPolicy switch
            {
                ApplicationSaver.Enable or ApplicationSaver.Disable => "Active application profile",
                ApplicationSaver.Unchanged => "Preserve current state",
                _ => null
            });
        bool? globalTarget = null;
        string? globalStatus = null;
        async Task ApplyGlobalAsync()
        {
            if (!active || prefs.RequireConfirmation || overrideActive || manual is not null || session?.Saver.Overridden == true ||
                saverPolicy is ApplicationSaver.Enable or ApplicationSaver.Disable or ApplicationSaver.Unchanged || !Current()) return;
            var previousSaver = battery.EnergySaverEnabled;
            var global = await bridge.ApplyGlobalSaverAsync(battery, prefs with { AutomationEnabled = true }, context, Current, token);
            globalTarget = global.Target;
            globalStatus = global.Status;
            if (Current()) Volatile.Write(ref _energySaverRule, bridge.GlobalSaverRule);
            if (global.Actual is bool actual && previousSaver is bool before && actual != before &&
                global.Status.StartsWith("Windows confirms", StringComparison.Ordinal))
                RememberLegacy(EnergySaver, battery.PowerSource, before, actual);
            if (global.Actual is bool verified)
            {
                battery = battery with { EnergySaverEnabled = verified };
                PublishCapabilities(Capabilities with { EnergySaver = verified });
                if (global.Status.StartsWith("Windows confirms", StringComparison.Ordinal))
                    session?.Saver.AcceptActual(verified, battery.PowerSource);
            }
            PublishSaverDetail(global.Status);
        }
        if (target is null || session is null)
        {
            PublishBrightness(await Task.Run(bridge.ReadBrightness, token));
            bridge.RefreshControls(Capabilities, battery);
            await ApplyGlobalAsync();
            return;
        }
        if (!Current()) return;
        var authenticated = focused is null || HasWindowAccess(focused);
        var lockStatus = !authenticated ? "Windows Hello verification required" :
            focused is not null && RequiresAccess(focused) ? "Windows Hello verified" : null;
        var allowed = active && !prefs.RequireConfirmation && applications.CanConfigure(target.App) &&
            !prefs.BlockedProcesses.Contains(Path.GetFileNameWithoutExtension(target.App.Path ?? target.App.Name));
        var configured = profile?.Enabled == true;
        var applyBaseline = !isSharing && !configured && settings.Baseline.Enabled;
        if (session.AutomationWasEnabled != active || session.Baseline != settings.Baseline)
        {
            session.Brightness.ResetRequest();
            session.Power.ResetRequest();
            session.Saver.ResetRequest();
        }
        session.AutomationWasEnabled = active;
        session.Baseline = settings.Baseline;
        var status = !authenticated ? "Verification required" : configured
            ? allowed ? "Applying configuration" : !active ? "Activate the utility to apply the saved profile" :
                prefs.RequireConfirmation ? "Automatic changes are blocked by the confirmation preference" : "Application excluded from automation"
            : profile is null ? "Not Configured" : "Configuration disabled";

        var canApply = authenticated && allowed;
        if (canApply && configured && !session.DispatchLogged)
        {
            session.DispatchLogged = true;
            logger.LogDebug("Application {Application} activation {Activation} dispatched at {DispatchAt}",
                target.App.Id, generation, DateTimeOffset.UtcNow);
        }
        var powerBefore = readPower?.Label;
        var saverBefore = battery.EnergySaverEnabled;
        long? powerDuration = null, saverDuration = null;
        var baseline = settings.Baseline;
        var restoreBaseline = applyBaseline;
        var brightnessSetting = configured && Desired(Brightness) is not null
            ? requestedControls?.GetValueOrDefault(Brightness) : null;
        var brightnessTarget = canApply && int.TryParse(brightnessSetting?.Value, out var wantedBrightness)
            ? wantedBrightness : canApply && restoreBaseline ? baseline.Brightness : null;

        async Task ApplyTargetSaverAsync(bool enabled)
        {
            if (overrideActive || !Current() || !session.Saver.Begin(enabled,
                (battery.PowerSource, readPower?.Scheme, battery.EnergySaverEnabled.HasValue, battery.PercentRemaining < 20),
                requestedControls?.GetValueOrDefault(EnergySaver)?.Timing == ControlTiming.OnActivation)) return;
            try
            {
                var started = System.Diagnostics.Stopwatch.StartNew();
                var result = await bridge.SetSaverAsync(enabled, context, Current, token);
                saverDuration = started.ElapsedMilliseconds;
                if (result.Status.StartsWith("Windows confirms", StringComparison.Ordinal) &&
                    battery.EnergySaverEnabled != result.Actual)
                {
                    var restore = !restoreBaseline && requestedControls?.GetValueOrDefault(EnergySaver)?.Restore != false;
                    if (restore && battery.EnergySaverEnabled is bool original && result.Actual is bool actual)
                        RememberLegacy(EnergySaver, battery.PowerSource, original, actual);
                    _managedSaver = restore ? result.Actual : null;
                    _managedSaverSource = battery.PowerSource;
                }
                session.Saver.Complete(result.Actual, battery.PowerSource, result.Status);
                battery = battery with { EnergySaverEnabled = result.Actual };
                PublishCapabilities(Capabilities with { EnergySaver = result.Actual });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Application Energy Saver could not be changed");
                session.Saver.Result = "Energy Saver control failed. See the agent log.";
            }
        }

        if (canApply && configured)
            BeginProfileDisplay(session, profile!, requestedControls!, battery.PowerSource, token);
        else if (Latest is not { } previousDisplay || previousDisplay.SessionId != generation ||
            previousDisplay.ProfileVersion != session.ProfileVersion || previousDisplay.Status != status)
            PublishLatest(new(session.Generation, target.App, session.Started, session.ProfileVersion, status,
                Authentication: lockStatus, TiledWindows: Volatile.Read(ref _sharing)?.Windows), token);

        // Keep power-plan writes and Saver ordered. Other providers can apply independently.
        var brightnessWork = Task.Run(() => ReconcileBrightnessAsync(target, session, brightnessSetting, brightnessTarget,
            restoreBaseline, Current, token), CancellationToken.None);
        ApplicationExecutionBridge.Brightness? brightness;
        ControlExecution? brightnessResult;
        Task independentWork = Task.CompletedTask;
        try
        {
            bridge.RefreshControls(Capabilities, battery);
            if (canApply && Current())
            {
                if (configured)
                {
                    var observedBattery = battery;
                    independentWork = Task.Run(() => ReconcileControlsAsync(profile!, target, session, observedBattery,
                        prefs, false, Current, token), CancellationToken.None);
                    if (await ReconcileControlsAsync(profile!, target, session, battery, prefs, true, Current, token))
                    {
                        battery = await telemetry.GetBatteryInfoAsync(token);
                        readPower = bridge.ReadPower(battery.PowerSource);
                        session.Saver.AcceptActual(battery.EnergySaverEnabled, battery.PowerSource);
                        session.Saver.ResetRequest();
                    }
                }
                var planSelected = configured && Desired(PowerScheme) is not null;
                PowerPolicy? desiredPower = configured
                    ? !planSelected && Enum.TryParse<PowerPolicy>(Desired(PowerMode), out var wantedPower) ? wantedPower : null
                    : restoreBaseline ? baseline.Power : null;
                bool? desiredSaver = configured ? saverPolicy switch { ApplicationSaver.Enable => true, ApplicationSaver.Disable => false, _ => null } :
                    restoreBaseline ? baseline.EnergySaver : null;
                if (desiredSaver == false && battery.EnergySaverEnabled == true && desiredPower is not null)
                    await ApplyTargetSaverAsync(false);
                if (readPower is not null && desiredPower is PowerPolicy mode && Current() &&
                    session.Power.Begin(mode, (battery.PowerSource, battery.EnergySaverEnabled, battery.PercentRemaining >= prefs.MinBatteryForPerformance),
                        requestedControls?.GetValueOrDefault(PowerMode)?.Timing == ControlTiming.OnActivation))
                {
                    var high = mode is PowerPolicy.HighPerformance or PowerPolicy.UltimatePerformance;
                    var thermal = high ? await telemetry.GetThermalStateAsync(token) : ThermalState.Unknown;
                    if (high && ((int)thermal > (int)prefs.MaxThermalForPerformance ||
                        battery.PowerSource != PowerSource.AC &&
                        (mode == PowerPolicy.UltimatePerformance || !prefs.AllowHighPerformanceOnBattery ||
                        battery.PercentRemaining < prefs.MinBatteryForPerformance || battery.EnergySaverEnabled == true)))
                        session.Power.Defer("Battery or thermal safeguards deferred this mode");
                    else
                    {
                        try
                        {
                            var started = System.Diagnostics.Stopwatch.StartNew();
                            var result = bridge.SetPower(readPower, mode, Current, token);
                            powerDuration = started.ElapsedMilliseconds;
                            if (result.Result.StartsWith("Verified", StringComparison.Ordinal) && result.Actual != readPower)
                            {
                                var restore = !restoreBaseline && requestedControls?.GetValueOrDefault(PowerMode)?.Restore != false;
                                if (restore && result.Actual is not null)
                                    RememberLegacy(PowerMode, battery.PowerSource, readPower, result.Actual);
                                _managedPower = restore ? result.Actual : null;
                            }
                            session.Power.Complete(result.Actual, battery.PowerSource, result.Result);
                            if (readPower != result.Actual)
                            {
                                battery = await telemetry.GetBatteryInfoAsync(CancellationToken.None);
                                // Do not treat power-plan side effects as manual Saver changes.
                                session.Saver.AcceptActual(battery.EnergySaverEnabled, battery.PowerSource);
                                session.Saver.ResetRequest();
                            }
                            readPower = result.Actual;
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            logger.LogWarning(ex, "Application power mode could not be changed");
                            session.Power.Result = "Power mode control failed. See the agent log.";
                        }
                    }
                }

                if (configured && Desired(PowerMode) is { } selectedPower)
                {
                    var observed = LegacyResult(PowerMode, "Windows power mode", "Windows power modes and plans", selectedPower,
                        powerBefore, readPower?.Label, planSelected ? "The saved power plan takes priority" :
                            session.Power.Result ?? "Waiting for the Windows power mode",
                        target, generation, session.Power.Overridden, powerDuration ?? 0) with { Saved = selectedPower };
                    PublishControl(session.RecordLegacy(observed, powerDuration.HasValue), token);
                }

                if (desiredSaver is bool enabled) await ApplyTargetSaverAsync(enabled);
                else await ApplyGlobalAsync();
            }
            if (canApply && configured && saverSetting is not null)
            {
                var desiredValue = saverPolicy switch { ApplicationSaver.Enable => true, ApplicationSaver.Disable => false, _ => globalTarget };
                var executionTarget = desiredValue.HasValue ? desiredValue.Value ? "On" : "Off" : "Unchanged";
                var preserveSaver = saverPolicy == ApplicationSaver.Unchanged || desiredValue is null &&
                    (globalStatus == "Windows managed" || globalStatus?.StartsWith("Windows manages", StringComparison.Ordinal) == true ||
                        globalStatus?.StartsWith("Keeping the current", StringComparison.Ordinal) == true);
                var observed = LegacyResult(EnergySaver, "Energy Saver", "Windows Energy Saver controller", executionTarget,
                    saverBefore?.ToString(), battery.EnergySaverEnabled?.ToString(),
                    (overrideActive ? "Manual Energy Saver override" : preserveSaver && battery.EnergySaverEnabled.HasValue
                        ? "Verified Windows Energy Saver state" : null) ??
                    session.Saver.Result ?? globalStatus ??
                    "Waiting for Energy Saver availability", target, generation, overrideActive || session.Saver.Overridden ||
                        globalStatus == "Keeping the Energy Saver setting changed outside Veltrix.", saverDuration ?? 0)
                    with { Saved = saverSetting };
                PublishControl(session.RecordLegacy(observed, saverDuration.HasValue), token);
            }
        }
        finally
        {
            try { await independentWork; }
            finally
            {
                var panel = await brightnessWork;
                brightness = panel.Actual;
                brightnessResult = panel.Result;
                if (panel.ReleasedOwnership)
                {
                    _managedBrightness = null;
                    _legacyOwned.Remove((Brightness, PowerSource.Unknown));
                }
                if (panel.Ownership is not null && panel.Actual is not null)
                {
                    _managedBrightness = panel.Actual;
                    RememberLegacy(Brightness, PowerSource.Unknown, panel.Ownership, panel.Actual);
                }
                if (Current()) PublishBrightness(brightness);
            }
        }
        if (!Current()) return;

        if (profile?.OemProfile is { } oem && configured && canApply)
        {
            const string detail = "This OEM performance profile has no execution provider.";
            PublishControl(new(target.App.Id, generation, "oem.performance", "Manufacturer performance",
                null, oem, null, "Manufacturer integration", ControlOutcome.Unsupported, 0, detail, oem), token);
        }

        var results = configured && canApply
            ? (Latest?.ControlResults ?? []).Where(result => result.ActivationId == generation && result.ApplicationId == target.App.Id).ToList()
            : new List<ControlExecution>();
        if (brightnessResult is not null && results.All(result => result.Id != Brightness)) results.Add(brightnessResult);
        if (configured && canApply) status = ExecutionStatus(results);
        var companion = authenticated && allowed && configured && Desired(Companion) == "true";
        var media = companion && profile is not null
            ? await UpdateCompanionAsync(profile with { CompanionPanel = true }, target, session, battery, Current, token) : null;
        if (!Current()) return;
        var execution = new ApplicationExecution(session.Generation, target.App, session.Started, session.ProfileVersion,
            status, brightness?.Value, readPower?.Label, battery.EnergySaverEnabled,
            session.Brightness.Overridden, session.Power.Overridden, session.Saver.Overridden,
            session.Brightness.Result, session.Power.Result, session.Saver.Result, lockStatus, results, companion, media,
            TiledWindows: Volatile.Read(ref _sharing)?.Windows);
        PublishCapabilities(Capabilities with
        {
            Brightness = brightness?.Value, Power = readPower?.Policy, PowerLabel = readPower?.Label,
            EnergySaver = battery.EnergySaverEnabled
        });
        if (!PublishLatest(execution, token)) return;
        var old = _results.GetValueOrDefault(target.App.Id);
        _results[target.App.Id] = execution;
        if (execution != old && (old is null || old.SessionId != execution.SessionId ||
            old.ProfileVersion != execution.ProfileVersion || old.Status != execution.Status ||
            old.BrightnessResult != execution.BrightnessResult || old.PowerResult != execution.PowerResult ||
            old.SaverResult != execution.SaverResult || !results.SequenceEqual(old.ControlResults ?? []) ||
            old.BrightnessOverride != execution.BrightnessOverride ||
            old.PowerOverride != execution.PowerOverride || old.SaverOverride != execution.SaverOverride))
        {
            var detail = string.Join(" · ", new[] { execution.Status, execution.BrightnessResult, execution.PowerResult,
                execution.SaverResult }.Where(s => !string.IsNullOrWhiteSpace(s))
                .Concat(results.Where(result => !ApplicationExecutionBridge.IsLegacyControl(result.Id))
                    .Select(result => $"{result.Name} · {result.Outcome}")));
            _executionHistory.Writer.TryWrite((execution, context with { Reason = DecisionReason.Create("Application profile",
                new Dictionary<string, object> { ["ForegroundObservedAt"] = session.Started, ["ConfigurationReadAt"] = configurationReadAt,
                    ["ResultPublishedAt"] = DateTimeOffset.UtcNow }, detail) }));
        }
    }

    private async Task PersistExecutionHistoryAsync(CancellationToken token)
    {
        await foreach (var entry in _executionHistory.Reader.ReadAllAsync(token))
        {
            try
            {
                if (!storage.CanPersistHistory()) continue;
                storage.SaveApplicationExecution(entry.Execution);
                await audit.LogAsync(entry.Audit, token);
            }
            catch (Exception ex) when (ex is IOException or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Application execution history could not be saved");
            }
        }
    }

    internal static bool? SelectSaver(ApplicationSaver selection, UserPreferences preferences, BatteryInfo battery)
    {
        if (selection == ApplicationSaver.Unchanged) return null;
        if (selection == ApplicationSaver.Enable) return true;
        if (selection == ApplicationSaver.Disable) return false;
        if (preferences.EnergySaver == EnergySaverPreference.AlwaysOn) return true;
        if (preferences.EnergySaver == EnergySaverPreference.AlwaysOff) return false;
        if (preferences.EnergySaver != EnergySaverPreference.Automatic || battery.PowerSource != PowerSource.Battery)
            return null;
        var rules = preferences.EnergySaverRules;
        if (battery.PercentRemaining is < 0 or > 100) return null;
        if (battery.PercentRemaining < 20) return true;
        if (rules.UseBatteryBreakpoints)
        {
            if (battery.PercentRemaining <= rules.EnableAtPercent) return true;
            if (battery.PercentRemaining >= rules.DisableAtPercent) return false;
            return null;
        }
        return rules.EnableWhenUnplugged ? true : null;
    }

    private void ClearChangedOwnership(ApplicationExecutionBridge.PowerReading? power, BatteryInfo battery)
    {
        if (_managedPower is { } old && power is { } currentPower && currentPower.Source == old.Source && currentPower != old)
            _managedPower = null;
        if (_managedSaverSource == battery.PowerSource && battery.EnergySaverEnabled.HasValue &&
            _managedSaver != battery.EnergySaverEnabled)
            _managedSaver = null;
    }

    private static string? BrightnessIdentity(ApplicationExecutionBridge.Brightness? value) => value is null ? null :
        value.Panel ?? $"monitor:{value.External}";

    private static AuditEntry CreateAudit(string name, DateTimeOffset now) => new()
    {
        Timestamp = now, ActivityType = ActivityType.Unknown, ForegroundProcess = name,
        Reason = DecisionReason.Create("Application profile", new Dictionary<string, object>(), "Foreground application"),
        ProposedAction = new NoAction { Reason = "Application profile" }, SafetyChecks = []
    };

    private sealed class Session(long generation, DiscoveredApplication app, DateTimeOffset started)
    {
        public long Generation { get; } = generation;
        public DiscoveredApplication Application { get; } = app;
        public DateTimeOffset Started { get; } = started;
        public bool DispatchLogged { get; set; }
        public long ProfileVersion { get; set; }
        public DateTimeOffset? ProfileModifiedAt { get; set; }
        public bool AutomationWasEnabled { get; set; }
        public PowerSource PowerSource { get; set; }
        public ApplicationBaseline? Baseline { get; set; }
        public SessionCapability<int?> Brightness { get; } = new();
        public SessionCapability<ApplicationExecutionBridge.PowerReading?> Power { get; } = new();
        public SessionCapability<bool?> Saver { get; } = new();
        public ConcurrentDictionary<string, ControlTracking> Controls { get; } = new();
        private readonly Dictionary<string, ControlExecution> _legacyResults = new();
        public ControlExecution RecordLegacy(ControlExecution result, bool attempted)
        {
            lock (_legacyResults)
            {
                if (!attempted && _legacyResults.TryGetValue(result.Id, out var last) &&
                    last.Saved == result.Saved && last.Requested == result.Requested && last.Actual == result.Actual &&
                    last.Detail == result.Detail && (last.Outcome == result.Outcome || last.IsVerified && result.IsVerified))
                    return last;
                return _legacyResults[result.Id] = result;
            }
        }
    }

    internal sealed class SessionCapability<T>(TimeProvider? clock = null)
    {
        private readonly TimeProvider _clock = clock ?? TimeProvider.System;
        private object? _request;
        private object? _identity;
        private T? _expected;
        private bool _verified;
        private int _attempts;
        private DateTimeOffset _retryAt;
        public bool Overridden { get; private set; }
        public string? Result { get; set; }

        public bool Observe(T? actual, object? identity, bool respectManual = true)
        {
            if (Overridden || _expected is null || actual is null || !Equals(_identity, identity) ||
                EqualityComparer<T?>.Default.Equals(_expected, actual))
                return false;
            if (respectManual) Preserve();
            else
            {
                AcceptActual(actual, identity);
                ResetRequest();
            }
            return true;
        }

        public bool Begin(object requested, object? condition, bool once = false)
        {
            var key = (requested, condition);
            if (Overridden) return false;
            if (!Equals(_request, key))
            {
                _request = key;
                _attempts = 0;
                _verified = false;
                _retryAt = default;
            }
            if (_verified || _attempts >= (once ? 1 : 3) || _clock.GetUtcNow() < _retryAt) return false;
            _attempts++;
            _retryAt = _clock.GetUtcNow().AddSeconds(2);
            return true;
        }

        public void Complete(T? actual, object? identity, string result)
        {
            _verified = result.StartsWith("Verified", StringComparison.Ordinal) ||
                result.StartsWith("Windows confirms", StringComparison.Ordinal);
            if (_verified) AcceptActual(actual, identity);
            Result = result;
        }

        internal void Defer(string reason)
        {
            Result = reason;
            _attempts = 0;
            _retryAt = _clock.GetUtcNow().AddSeconds(4);
        }

        public void AcceptActual(T? actual, object? identity)
        {
            _expected = actual;
            _identity = identity;
        }

        public void Preserve()
        {
            Overridden = true;
            Result = "Session override";
        }

        public void ReleaseOverride()
        {
            Overridden = false;
            ResetRequest();
        }

        public void ResetRequest()
        {
            _request = null;
            _verified = false;
            _attempts = 0;
            _retryAt = default;
            if (!Overridden) Result = null;
        }

        public void NewObservationContext()
        {
            AcceptActual(default, null);
            ResetRequest();
        }
    }
}
