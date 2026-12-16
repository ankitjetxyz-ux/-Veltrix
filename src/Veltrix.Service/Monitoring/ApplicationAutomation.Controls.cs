namespace Veltrix.Service.Monitoring;

using System.Collections.Concurrent;
using System.Diagnostics;
using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Microsoft.Extensions.Logging;
using static Veltrix.Core.Models.SystemControlIds;

public sealed partial class ApplicationAutomation
{
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly ConcurrentDictionary<(string Id, string Device), OwnedControl> _owned = new();
    private readonly Dictionary<(string Id, PowerSource Source), OwnedLegacy> _legacyOwned = new();
    private UtilityRestoreRequest? _restoreRequest;
    private volatile bool _exitRequested;
    private CompanionAction? _companionAction;
    private (ManualSystemControl Change, TaskCompletionSource<ControlExecution> Result, CancellationToken Token)? _manualControl;

    public UtilityState Utility
    {
        get
        {
            var settings = profiles.Current;
            var mode = _exitRequested ? UtilityMode.Disabled :
                settings.Mode ?? (Volatile.Read(ref _cachedPreferences)?.AutomationEnabled == true ? UtilityMode.Active : UtilityMode.Paused);
            return new(mode, settings.Restoration, mode == UtilityMode.Active);
        }
    }

    public async Task UpdateUtilityAsync(UtilityUpdate update, CancellationToken token)
    {
        if (update.Mode.HasValue && !Enum.IsDefined(update.Mode.Value) ||
            update.Restoration.HasValue && !Enum.IsDefined(update.Restoration.Value))
            throw new ArgumentException("The utility setting is invalid.");
        await _lifecycle.WaitAsync(token);
        try
        {
            var previous = Utility;
            if (update.Mode.HasValue || update.Restoration.HasValue)
            {
                profiles.Update(settings => settings with
                {
                    Mode = update.Mode ?? settings.Mode, Restoration = update.Restoration ?? settings.Restoration
                });
                SignalLiveChange();
            }
            if (update.Exit || update.Mode is UtilityMode.Paused or UtilityMode.Disabled && previous.Mode != Utility.Mode)
            {
                var request = new UtilityRestoreRequest(update.Restoration ?? previous.Restoration, _foreground);
                lock (_foregroundGate)
                {
                    _exitRequested |= update.Exit;
                    _saverRequest?.Completion.TrySetException(new InvalidOperationException("The utility state changed before execution."));
                    _saverRequest = null;
                    if (update.Exit || update.Mode == UtilityMode.Disabled)
                        Volatile.Write(ref _saverOverrideActive, false);
                    _manualControl?.Result.TrySetException(new InvalidOperationException("The utility state changed before execution."));
                    _manualControl = null;
                    _companionAction = null;
                    _work?.Cancel();
                    _restoreRequest = request;
                }
                CancelAccessPrompt();
                Wake();
                await request.Completed.Task.WaitAsync(token);
            }
            else RequestRefresh();
        }
        finally { _lifecycle.Release(); }
    }

    internal IReadOnlyList<SystemControl> GetApplicationControls(string id, bool includeCurrent)
    {
        var app = applications.Find(id) ?? throw new ArgumentException("Application not found.");
        if (!applications.CanConfigure(app)) throw new ArgumentException("This application is excluded.");
        return DescribeApplicationControls(app, includeCurrent);
    }

    internal async Task RefreshHardwareAsync(CancellationToken token)
    {
        await bridge.RefreshInventoryAsync(token);
        try { await bridge.InspectSaverShellAsync(token); }
        catch (Exception ex) when (!token.IsCancellationRequested) { logger.LogDebug(ex, "Could not verify the Energy Saver accessibility control"); }
        bridge.InvalidateDevices();
        Wake();
    }

    private IReadOnlyList<SystemControl> DescribeApplicationControls(DiscoveredApplication app, bool includeCurrent)
    {
        var focused = includeCurrent ? Volatile.Read(ref _foreground) : null;
        var target = includeCurrent ? focused?.App.Id == app.Id ? focused : applications.FindWindow(app.Id) : null;
        if (includeCurrent && target is null && app.Id == WindowsApplications.Desktop.Id)
            target = new(app, 0, 0, 0);
        return bridge.Describe(app, target, readAudio: includeCurrent, source: (PowerSource)Volatile.Read(ref _lastPowerSource));
    }

    internal Task<ControlExecution> RequestSystemControlAsync(ManualSystemControl change, CancellationToken token)
    {
        lock (_foregroundGate)
        {
            if (Utility.Mode == UtilityMode.Disabled || _windowsLocked)
                throw new InvalidOperationException("Enable the utility and unlock Windows before changing a system control.");
            if (change.Id is not (Brightness or SpeakerVolume or SpeakerMute or PowerMode or DisplayTimeout or SleepTimeout))
                throw new ArgumentException("This system control is unavailable.");
            if (_manualControl is not null) throw new InvalidOperationException("Another system change is pending.");
            var result = new TaskCompletionSource<ControlExecution>(TaskCreationOptions.RunContinuationsAsynchronously);
            _manualControl = (change, result, token);
            Wake();
            return result.Task.WaitAsync(token);
        }
    }

    private async Task<bool> ProcessManualControlAsync(Session? session, BatteryInfo battery, CancellationToken token)
    {
        (ManualSystemControl Change, TaskCompletionSource<ControlExecution> Result, CancellationToken Token)? pending;
        lock (_foregroundGate) { pending = _manualControl; _manualControl = null; }
        if (pending is not { } item) return false;
        try
        {
            var change = item.Change;
            bool CanWrite() => !token.IsCancellationRequested && !item.Token.IsCancellationRequested &&
                Utility.Mode != UtilityMode.Disabled && !_windowsLocked;
            var desktop = WindowsApplications.Desktop;
            var target = new WindowsApplications.Foreground(desktop, 0, 0, 0);
            var descriptor = bridge.Describe(desktop, readAudio: false).FirstOrDefault(control => control.Id == change.Id);
            if (!CanWrite() || descriptor?.CanConfigure != true || !descriptor.Accepts(change.Value))
                throw new InvalidOperationException("This control or value is currently unavailable.");
            ControlExecution result;
            if (change.Id == Brightness)
            {
                var brightness = bridge.ReadBrightness() ?? throw new InvalidOperationException("No writable brightness interface is available.");
                var timer = Stopwatch.StartNew();
                var (actual, status) = await bridge.SetBrightnessAsync(brightness, int.Parse(change.Value, System.Globalization.CultureInfo.InvariantCulture), CanWrite);
                result = LegacyResult(Brightness, descriptor.Name, descriptor.Provider, change.Value, brightness.Value.ToString(),
                    actual?.Value.ToString(), status, target, _generation, false, timer.ElapsedMilliseconds);
                PublishBrightness(actual);
                if (result.IsVerified)
                {
                    _managedBrightness = null;
                    _legacyOwned.Remove((Brightness, PowerSource.Unknown));
                    session?.Brightness.Preserve();
                }
            }
            else if (change.Id == PowerMode)
            {
                var before = bridge.ReadPower(battery.PowerSource) ?? throw new InvalidOperationException("Windows power mode is unavailable.");
                var mode = Enum.Parse<PowerPolicy>(change.Value);
                var prefs = Volatile.Read(ref _cachedPreferences) ?? UserPreferences.FirstRun;
                if (mode is PowerPolicy.HighPerformance or PowerPolicy.UltimatePerformance &&
                    ((int)await telemetry.GetThermalStateAsync(token) > (int)prefs.MaxThermalForPerformance ||
                     battery.PowerSource != PowerSource.AC && (mode == PowerPolicy.UltimatePerformance ||
                         !prefs.AllowHighPerformanceOnBattery || battery.PercentRemaining < prefs.MinBatteryForPerformance || battery.EnergySaverEnabled == true)))
                    throw new InvalidOperationException("Battery or thermal safeguards deferred this mode.");
                var timer = Stopwatch.StartNew();
                var (actual, status) = bridge.SetPower(before, mode, CanWrite, token);
                result = LegacyResult(PowerMode, descriptor.Name, descriptor.Provider, change.Value, before.Label,
                    actual?.Label, status, target, _generation, false, timer.ElapsedMilliseconds);
                if (result.IsVerified)
                {
                    PublishCapabilities(Capabilities with { PowerLabel = actual?.Label, Power = actual?.Policy });
                    _managedPower = null;
                    _legacyOwned.Remove((PowerMode, battery.PowerSource));
                    session?.Power.Preserve();
                    if (session is not null) session.Controls.GetOrAdd(PowerScheme, static _ => new()).Override = true;
                }
            }
            else
            {
                var before = bridge.TryRead(change.Id, target, battery.PowerSource);
                (result, _) = await bridge.ApplyAsync(descriptor, change.Value, before, target, _generation,
                    battery.PowerSource, CanWrite, token);
                if (result.IsVerified)
                {
                    if (before is not null) _owned.TryRemove((change.Id, before.Identity), out _);
                    if (session is not null) session.Controls.GetOrAdd(change.Id, static _ => new()).Override = true;
                }
            }
            item.Result.TrySetResult(result);
            return change.Id is PowerMode or DisplayTimeout or SleepTimeout;
        }
        catch (Exception ex)
        {
            item.Result.TrySetException(ex);
            return false;
        }
    }

    public void RequestCompanionAction(CompanionAction action)
    {
        if (action.Control is not (AppVolume or AppMute or "playPause" or "previous" or "next"))
            throw new ArgumentException("Unsupported companion action.");
        if (action.Control == AppVolume && (!int.TryParse(action.Value, out var volume) || volume is < 0 or > 100) ||
            action.Control == AppMute && action.Value is not ("true" or "false"))
            throw new ArgumentException("The requested audio value is invalid.");
        lock (_foregroundGate)
        {
            if (Utility.Mode != UtilityMode.Active || Latest is not { CompanionPanel: true, Media: not null } active ||
                active.Application.Id != action.ApplicationId || active.SessionId != action.ActivationId)
                throw new InvalidOperationException("The application is no longer active.");
            _companionAction = action;
        }
        Wake();
    }

    private async Task ProcessRestoreAsync(CancellationToken token)
    {
        UtilityRestoreRequest? pending;
        lock (_foregroundGate) { pending = _restoreRequest; _restoreRequest = null; }
        if (pending is null) return;
        try
        {
            _session = null;
            lock (_foregroundGate) { _foreground = null; }
            if (pending.Policy == UtilityRestoration.Preserve) return;
            var battery = await telemetry.GetBatteryInfoAsync(token);
            var baseline = profiles.Current.Baseline;
            var target = pending.Foreground;
            if (pending.Policy == UtilityRestoration.Previous)
            {
                // Restore settings in their owning power plan before restoring the active plan.
                foreach (var ((id, _), record) in _owned.OrderByDescending(entry => ControlOrder(entry.Key.Id)))
                {
                    if (record.Scope == ControlScope.System && record.Source != PowerSource.Unknown &&
                        record.Source != battery.PowerSource) continue;
                    bridge.Restore(id, record.Original, record.Expected, record.Target, battery.PowerSource);
                }
            }
            foreach (var ((id, source), owned) in _legacyOwned)
            {
                if (source != PowerSource.Unknown && source != battery.PowerSource) continue;
                var previous = pending.Policy == UtilityRestoration.Previous;
                if (id == Brightness && bridge.ReadBrightness() is { } brightness &&
                    owned.Expected is ApplicationExecutionBridge.Brightness expected &&
                    SameBrightness(brightness, expected) &&
                    (previous ? (owned.Original as ApplicationExecutionBridge.Brightness)?.Value : baseline.Brightness) is int level)
                    await bridge.SetBrightnessAsync(brightness, level, () => true);
                if (id == PowerMode && bridge.ReadPower(source) is { } power && Equals(owned.Expected, power) &&
                    (previous ? (owned.Original as ApplicationExecutionBridge.PowerReading)?.Policy : baseline.Power) is PowerPolicy mode)
                    bridge.SetPower(power, mode, () => true, token);
                if (id == EnergySaver && Equals(owned.Expected, battery.EnergySaverEnabled))
                {
                    if (previous)
                    {
                        var restored = await bridge.RestoreSaverAsync(token);
                        if (restored is not null) logger.LogWarning("{RestoreFailure}", restored);
                        else if (source == PowerSource.AC && owned.Original is bool original)
                        {
                            var actual = await telemetry.GetBatteryInfoAsync(token);
                            if (actual.EnergySaverEnabled != original)
                                await bridge.SetSaverAsync(original, CreateAudit(target?.App.Name ?? "Energy Saver", DateTimeOffset.UtcNow),
                                    () => true, token);
                        }
                    }
                    else if (baseline.EnergySaver is bool desired)
                        await bridge.SetSaverAsync(desired, CreateAudit(target?.App.Name ?? "Energy Saver", DateTimeOffset.UtcNow),
                            () => true, token);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Some settings could not be restored while stopping automation");
        }
        finally
        {
            _owned.Clear();
            _legacyOwned.Clear();
            _managedBrightness = null;
            _managedPower = null;
            _managedSaver = null;
            PublishLatest(null);
            pending.Completed.TrySetResult();
        }
    }

    private async Task<bool> ReconcileControlsAsync(ApplicationProfile profile, WindowsApplications.Foreground target,
        Session session, BatteryInfo battery, UserPreferences preferences, bool planControls, Func<bool> current, CancellationToken token)
    {
        var metadata = bridge.Describe(target.App, target, readAudio: false)
            .ToDictionary(control => control.Id, StringComparer.Ordinal);
        bool changedScheme = false;
        foreach (var (id, setting) in profile.Controls.Where(entry => !ApplicationExecutionBridge.IsLegacyControl(entry.Key) &&
            (entry.Key is PowerScheme or DisplayTimeout or SleepTimeout or ProcessorEfficiency) == planControls)
            .OrderBy(entry => ControlOrder(entry.Key)))
        {
            if (!setting.Enabled || setting.Source is PowerSource required && required != battery.PowerSource || !current()) continue;
            var tracked = session.Controls.GetOrAdd(id, static _ => new());
            var descriptor = metadata.GetValueOrDefault(id);
            void Report(ControlExecution result)
            {
                tracked.Result = result with { Saved = setting.Value };
                PublishControl(tracked.Result, token);
            }
            if (descriptor is null)
            {
                Report(new(target.App.Id, session.Generation, id, id, null, setting.Value, null,
                    "Windows", ControlOutcome.Waiting, 0, "The capability is currently unavailable."));
                continue;
            }
            if (tracked.NextAttempt > DateTimeOffset.UtcNow && tracked.Reading is null) continue;
            var actual = bridge.TryRead(id, target, battery.PowerSource);
            if (descriptor.Scope == ControlScope.Window && tracked.Reading is { } trackedWindow &&
                actual is not null && actual.Identity != trackedWindow.Identity)
            {
                tracked = new ControlTracking();
                session.Controls[id] = tracked;
            }
            if (tracked.Reading is { } previous && actual is not null && actual.DiffersFrom(previous))
            {
                _owned.TryRemove((id, actual.Identity), out _);
                if (setting.RespectManualOverride)
                    tracked.Override = true;
            }
            if (tracked.Override)
            {
                Report(new(target.App.Id, session.Generation, id, descriptor.Name, tracked.Reading?.Value,
                    setting.Value, actual?.Value, descriptor.Provider, ControlOutcome.Overridden, 0));
                tracked.Reading = actual;
                continue;
            }
            if (tracked.Result?.IsVerified == true && tracked.Reading?.Identity == actual?.Identity &&
                actual?.Matches(setting.Value) == true) continue;
            if (actual is null && setting.Timing == ControlTiming.OnActivation && tracked.Result is not null) continue;
            if (tracked.NextAttempt > DateTimeOffset.UtcNow) continue;
            if (actual is null && DateTimeOffset.UtcNow - session.Started > TimeSpan.FromMinutes(2) &&
                tracked.Result?.Outcome == ControlOutcome.Waiting) continue;
            if (tracked.Attempts >= 3 && tracked.Result?.Outcome is ControlOutcome.Failed or ControlOutcome.PermissionRequired)
                continue;
            if (id == PowerScheme && await bridge.PowerPlanBlockedAsync(setting.Value, battery, preferences, telemetry, token))
            {
                Report(new(target.App.Id, session.Generation, id, descriptor.Name, actual?.Value, setting.Value,
                    actual?.Value, descriptor.Provider, ControlOutcome.Waiting, 0, "Battery or thermal safeguards deferred this plan."));
                tracked.NextAttempt = DateTimeOffset.UtcNow.AddSeconds(4);
                continue;
            }
            var result = await bridge.ApplyAsync(descriptor, setting.Value, actual, target, session.Generation,
                battery.PowerSource, current, token);
            if (result.Result.Outcome == ControlOutcome.Verified && actual is not null && result.Actual is not null && setting.Restore)
            {
                var key = (id, result.Actual.Identity);
                var original = _owned.TryGetValue(key, out var existing) && !actual.DiffersFrom(existing.Expected)
                    ? existing.Original : actual;
                _owned[key] = new(original, result.Actual, target,
                    id is PowerScheme or WindowTopmost or WindowMonitor or WindowPlacement or AppVolume or AppMute or
                    SpeakerVolume or SpeakerMute or MicrophoneVolume or MicrophoneMute or ProcessPriority or ProcessEfficiency
                    ? PowerSource.Unknown : battery.PowerSource,
                    descriptor.Scope);
            }
            changedScheme |= id == PowerScheme && result.Result.Outcome == ControlOutcome.Verified;
            Report(result.Result);
            if (result.Result.IsVerified) tracked.Reading = result.Actual;
            tracked.Attempts++;
            tracked.NextAttempt = DateTimeOffset.UtcNow.AddSeconds(result.Result.Outcome == ControlOutcome.Waiting ? 1 : 2);
        }
        return changedScheme;
    }

    private async Task<CompanionMedia?> UpdateCompanionAsync(ApplicationProfile profile, WindowsApplications.Foreground target,
        Session session, BatteryInfo battery, Func<bool> current, CancellationToken token)
    {
        CompanionAction? action;
        lock (_foregroundGate) { action = _companionAction; _companionAction = null; }
        if (action is not null && action.ApplicationId == target.App.Id && action.ActivationId == session.Generation && current())
        {
            if (action.Control is AppVolume or AppMute &&
                bridge.Describe(target.App).FirstOrDefault(c => c.Id == action.Control) is { } descriptor)
            {
                var actual = bridge.TryRead(action.Control, target, battery.PowerSource);
                var result = await bridge.ApplyAsync(descriptor, action.Value, actual, target, session.Generation,
                    battery.PowerSource, current, token);
                if (session.Controls.TryGetValue(action.Control, out var tracked) && result.Result.IsVerified)
                {
                    tracked.Override = true;
                    if (actual is not null) _owned.TryRemove((action.Control, actual.Identity), out _);
                }
            }
            else await bridge.InvokeMediaAsync(target.App, action.Control, token);
        }
        if (!profile.CompanionPanel || !current()) return null;
        return await bridge.ReadMediaAsync(target, token);
    }

    private void RememberLegacy(string id, PowerSource source, object original, object expected)
    {
        var key = (id, source);
        if (_legacyOwned.TryGetValue(key, out var previous) &&
            (original is ApplicationExecutionBridge.Brightness current && previous.Expected is ApplicationExecutionBridge.Brightness expectedBrightness
                ? SameBrightness(current, expectedBrightness) : Equals(previous.Expected, original)))
            original = previous.Original;
        _legacyOwned[key] = new(original, expected);
    }

    private static bool SameBrightness(ApplicationExecutionBridge.Brightness a, ApplicationExecutionBridge.Brightness b) =>
        a.Panel == b.Panel && a.External == b.External && a.Value == b.Value;

    private static int ControlOrder(string id) => id switch
    {
        PowerScheme => 0,
        DisplayTimeout or SleepTimeout or ProcessorEfficiency => 1,
        WindowMonitor => 2,
        WindowPlacement => 3,
        _ => 4
    };

    private static ControlExecution LegacyResult(string id, string name, string provider, string desired,
        string? previous, string? actual, string? detail, WindowsApplications.Foreground target,
        long generation, bool overridden, long duration = 0)
    {
        var outcome = overridden ? ControlOutcome.Overridden : detail is null ? ControlOutcome.Pending :
            actual is null ? ControlOutcome.Waiting :
            detail.StartsWith("Verified", StringComparison.Ordinal) || detail.StartsWith("Windows confirms", StringComparison.Ordinal)
                ? previous == actual ? ControlOutcome.AlreadyApplied : ControlOutcome.Verified
                : detail.Contains("denied", StringComparison.OrdinalIgnoreCase) || detail.Contains("AccessDenied", StringComparison.Ordinal)
                    ? ControlOutcome.PermissionRequired
                    : detail.Contains("deferred", StringComparison.OrdinalIgnoreCase) ||
                        detail.StartsWith("Waiting", StringComparison.Ordinal) ? ControlOutcome.Waiting : ControlOutcome.Failed;
        return new(target.App.Id, generation, id, name, previous, desired, actual, provider, outcome, duration, detail);
    }

    private sealed record OwnedControl(ControlReading Original, ControlReading Expected,
        WindowsApplications.Foreground Target, PowerSource Source, ControlScope Scope);
    private sealed record OwnedLegacy(object Original, object Expected);
    private sealed record UtilityRestoreRequest(UtilityRestoration Policy, WindowsApplications.Foreground? Foreground)
    {
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class ControlTracking
    {
        public ControlReading? Reading { get; set; }
        public ControlExecution? Result { get; set; }
        public bool Override { get; set; }
        public int Attempts { get; set; }
        public DateTimeOffset NextAttempt { get; set; }
    }
}

