namespace Veltrix.Service.Monitoring;

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Veltrix.Core.Models;
using Veltrix.Core.Interfaces;
using Microsoft.Extensions.Logging;
using static Veltrix.Core.Models.SystemControlIds;

public sealed partial class ApplicationExecutionBridge
{
    private readonly WindowsAudioControls _audio = new(applications);
    private readonly WindowsWindowControls _windows = new(applications);
    private readonly WindowsPowerControls _powerControls = new(power);
    private readonly WindowsProcessControls _processes = new(applications);
    private readonly WindowsMediaControls _media = new();
    private readonly SemaphoreSlim _inventoryScan = new(1, 1);
    private HardwareInventory? _hardware;
    private IReadOnlyList<SystemControl> _discovered = [];
    private DateTimeOffset _nextDeviceScan;
    private DateTimeOffset _nextInventorySave;
    private int _devicesChanged = 1;

    internal HardwareInventory? Hardware => Volatile.Read(ref _hardware);
    internal void InvalidateDevices() => Interlocked.Exchange(ref _devicesChanged, 1);
    internal IDisposable? ObserveAudioDevices(Action changed) => _audio.ObserveEndpoints(changed);

    internal async Task RefreshInventoryAsync(CancellationToken token)
    {
        if (!await _inventoryScan.WaitAsync(0, token)) return;
        try
        {
            if (Hardware is null && storage.LoadHardwareInventory() is { } cached)
                Volatile.Write(ref _hardware, cached with { Controls = cached.Controls.Select(control => control with
                {
                    Availability = ControlAvailability.Unverified, Writable = false, Current = null
                }).ToArray() });
            var devices = await Task.Run(WindowsHardwareInventory.Read, token);
            var inventory = new HardwareInventory(DateTimeOffset.UtcNow, devices, []);
            Volatile.Write(ref _hardware, inventory);
            InvalidateDevices();
        }
        finally { _inventoryScan.Release(); }
    }

    internal void RefreshControls(ApplicationCapabilities snapshot, BatteryInfo battery)
    {
        var now = DateTimeOffset.UtcNow;
        bool refresh = Interlocked.Exchange(ref _devicesChanged, 0) != 0 || now >= _nextDeviceScan;
        if (refresh)
        {
            _nextDeviceScan = now.AddSeconds(60);
            _windows.Refresh();
        }
        _powerControls.Refresh(battery.PowerSource, refresh);
        var legacy = new List<SystemControl>();
        if (snapshot.Brightness is int level && snapshot.MinBrightness is int minimum && snapshot.MaxBrightness is int maximum)
            legacy.Add(new(SystemControlIds.Brightness, "Brightness", "Display and appearance", ControlKind.Range, ControlScope.System,
                "Windows WMI or monitor DDC/CI", "Read the brightness interface after setting it",
                Current: Number(level), Minimum: minimum, Maximum: maximum, Unit: "%"));
        if (snapshot.PowerModes.Count > 0)
            legacy.Add(new(PowerMode, "Windows power mode", "Power and battery", ControlKind.Choice, ControlScope.System,
                "Windows power modes and plans", "Read the active mode or plan after changing it",
                Current: snapshot.Power?.ToString(), Options: snapshot.PowerModes.Select(mode => new ControlOption(mode.ToString(), ModeName(mode))).ToArray()));
        if (snapshot.EnergySaver is bool enabled && snapshot.CanControlSaver)
        {
            var native = battery.PowerSource == PowerSource.Battery && saver.CanReadBatteryThreshold();
                legacy.Add(new(EnergySaver, "Energy Saver", "Power and battery", ControlKind.Choice, ControlScope.System,
                    native ? "Windows battery threshold" : "Quick Settings UI Automation", "Read independent Windows Energy Saver status",
                    native ? ControlAvailability.Available : ControlAvailability.Waiting,
                    Current: enabled ? "Enable" : "Disable",
                    Options: [new("Enable", "Enable"), new("Disable", "Disable"), new("Unchanged", "Unchanged"),
                        new("FollowGlobal", "Follow Global Automation")],
                    Detail: native ? null : "Windows must make the Energy Saver control accessible."));
        }
        if (snapshot.WindowsHello)
            legacy.Add(new(WindowsHello, "Lock app with Windows Hello", "Authentication and privacy", ControlKind.Choice, ControlScope.Application,
                "Windows User Consent Verifier", "Windows Hello verification receipt",
                Options: [new ControlOption(nameof(ApplicationLock.OnLaunch), "Until the app closes")],
                Detail: "Requires Windows Hello when opening this app. Verification lasts until the app fully exits."));
        if (refresh)
        {
            try { _audioMetadata = _audio.Describe(null, null).ToArray(); _audioDevices = _audio.Devices(); }
            catch (Exception ex) when (ex is COMException or InvalidCastException or NotSupportedException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Could not discover Windows audio endpoints");
            }
        }
        var deviceEntries = legacy.Concat(_audioMetadata).Concat(_powerControls.Describe(null, null))
            .Select(control => control with { DiscoveredAt = now }).ToArray();
        Volatile.Write(ref _discovered, deviceEntries);
        if (refresh && Hardware is { } inventory)
        {
            var devices = inventory.Devices.Where(device => device.Category is not ("Display" or "Audio playback" or "Audio recording"))
                .Concat(_windows.Devices()).Concat(_audioDevices).ToArray();
            var requirements = new[]
            {
                new SystemControl("thermal.oem", "Thermal profiles and fan control", "Thermal and cooling", ControlKind.Choice,
                    ControlScope.System, "Manufacturer integration", "Read back through a verified device-specific interface",
                    ControlAvailability.ManufacturerIntegrationRequired, Writable: false, Readable: false, DiscoveredAt: now),
                new SystemControl("battery.chargeLimit", "Battery health and charge limit", "Power and battery", ControlKind.Range,
                    ControlScope.System, "Manufacturer integration", "Read back through a verified charging interface",
                    ControlAvailability.ManufacturerIntegrationRequired, Writable: false, Readable: false, DiscoveredAt: now),
                new SystemControl("keyboard.illumination", "Keyboard illumination", "Device-specific", ControlKind.Range,
                    ControlScope.System, "Manufacturer integration", "Read back through a verified keyboard interface",
                    ControlAvailability.ManufacturerIntegrationRequired, Writable: false, Readable: false, DiscoveredAt: now)
            };
            inventory = new(now, devices, deviceEntries.Concat(requirements).ToArray());
            Volatile.Write(ref _hardware, inventory);
            if (now >= _nextInventorySave)
            {
                _nextInventorySave = now.AddMinutes(5);
                _ = Task.Run(() =>
                {
                    try { storage.SaveHardwareInventory(inventory); }
                    catch (Exception ex) when (ex is IOException or Microsoft.Data.Sqlite.SqliteException or ObjectDisposedException)
                    { logger.LogDebug(ex, "Could not cache the hardware inventory"); }
                });
            }
        }
    }

    private IReadOnlyList<SystemControl> _audioMetadata = [];
    private IReadOnlyList<HardwareDevice> _audioDevices = [];

    internal IReadOnlyList<SystemControl> Describe(DiscoveredApplication? app, WindowsApplications.Foreground? foreground = null,
        bool readAudio = true, PowerSource source = PowerSource.Unknown)
    {
        var controls = Volatile.Read(ref _discovered);
        if (app is null) return controls;
        if (app.Id == WindowsApplications.Desktop.Id || app.Id == WindowsApplications.Sharing.Id)
            return controls.Where(control => control.Scope == ControlScope.System).Select(control =>
                readAudio && foreground is not null && Provider(control.Id) is not null
                    ? control with { Current = TryRead(control.Id, foreground, source)?.Value ?? control.Current }
                    : control).ToArray();
        var hasAudio = readAudio && foreground is not null && TryRead(AppVolume, foreground, PowerSource.Unknown) is not null;
        var applicable = controls.Select(control =>
        {
            if (control.Id is AppVolume or AppMute) return control with
            {
                Relevant = hasAudio,
                Availability = hasAudio ? ControlAvailability.Available : ControlAvailability.Waiting,
                Current = !readAudio || foreground is null ? null : TryRead(control.Id, foreground, PowerSource.Unknown)?.Value
            };
            if (readAudio && foreground is not null && Provider(control.Id) is not null)
                return control with { Current = TryRead(control.Id, foreground, source)?.Value ?? control.Current };
            return control;
        });
        var windowControls = _windows.Describe(app, foreground);
        return applicable.Concat(windowControls).Concat(_processes.Describe(app, foreground))
            .Append(new(Companion, "Companion panel", "Audio and multimedia",
            ControlKind.Toggle, ControlScope.Application, "Windows media sessions and Core Audio", "Read app-owned media and audio sessions",
            ControlAvailability.Waiting, Detail: "Appears when a matching media or audio session is available.",
            Relevant: hasAudio)).ToArray();
    }

    private IApplicationControlProvider? Provider(string id) => _audio.Handles(id) ? _audio :
        _windows.Handles(id) ? _windows : _powerControls.Handles(id) ? _powerControls :
        _processes.Handles(id) ? _processes : null;

    internal async Task<bool> PowerPlanBlockedAsync(string value, BatteryInfo battery, UserPreferences preferences,
        ITelemetryCapability telemetry, CancellationToken token)
    {
        if (!Guid.TryParse(value, out var scheme)) return false;
        var ultimate = power.TryGetSchemeId(PowerPolicy.UltimatePerformance, out var ultimateId) && ultimateId == scheme;
        if (!ultimate && (!power.TryGetSchemeId(PowerPolicy.HighPerformance, out var highId) || highId != scheme)) return false;
        if (battery.PowerSource != PowerSource.AC && (ultimate || !preferences.AllowHighPerformanceOnBattery ||
            battery.PercentRemaining < preferences.MinBatteryForPerformance || battery.EnergySaverEnabled == true)) return true;
        return await telemetry.GetThermalStateAsync(token) > preferences.MaxThermalForPerformance;
    }

    internal static bool IsLegacyControl(string id) => id is SystemControlIds.Brightness or PowerMode or EnergySaver or WindowsHello or Companion;

    internal ControlReading? TryRead(string id, WindowsApplications.Foreground target, PowerSource source)
    {
        try { return Provider(id)?.Read(id, target, source); }
        catch (Exception ex) when (IsProviderFailure(ex))
        {
            logger.LogDebug(ex, "Could not read {Control}", id);
            return null;
        }
    }

    internal Task<(ControlExecution Result, ControlReading? Actual)> ApplyAsync(SystemControl control,
        string desired, ControlReading? previous, WindowsApplications.Foreground target, long generation,
        PowerSource source, Func<bool> current, CancellationToken token) =>
        ExecuteAsync(Provider(control.Id), control, desired, previous, target, generation, source, current, token);

    internal static async Task<(ControlExecution Result, ControlReading? Actual)> ExecuteAsync(
        IApplicationControlProvider? provider, SystemControl control, string desired, ControlReading? previous,
        WindowsApplications.Foreground target, long generation, PowerSource source, Func<bool> current, CancellationToken token)
    {
        var stopwatch = Stopwatch.StartNew();
        (ControlExecution, ControlReading?) Result(ControlOutcome outcome, ControlReading? actual = null, string? detail = null) =>
            (new(target.App.Id, generation, control.Id, control.Name, previous?.Value, desired, actual?.Value,
                control.Provider, outcome, stopwatch.ElapsedMilliseconds, detail), actual);

        if (!current()) return Result(ControlOutcome.Cancelled);
        if (control.RestartRequired) return Result(ControlOutcome.Unsupported, detail: "This setting needs an application restart.");
        if (control.Availability == ControlAvailability.AuthorizationRequired)
            return Result(ControlOutcome.PermissionRequired, previous, control.Permission);
        if (provider is null || !control.CanConfigure)
            return Result(ControlOutcome.Unsupported, detail: control.Detail);
        if (!control.Accepts(desired)) return Result(ControlOutcome.Unsupported, previous, "The saved value is unavailable.");
        if (previous is null) return Result(ControlOutcome.Waiting, detail: control.Detail ?? "Waiting for the device or application session.");
        if (previous.Matches(desired)) return Result(ControlOutcome.AlreadyApplied, previous);

        try
        {
            provider.Write(control.Id, desired, previous, target, source, current);
            var actual = provider.Read(control.Id, target, source);
            if (control.Scope == ControlScope.Window && actual?.Matches(desired) != true && current())
            {
                // Some applications process their resize and maximize messages asynchronously.
                await Task.Delay(100, token);
                actual = provider.Read(control.Id, target, source);
            }
            if (actual?.Matches(desired) == true) return Result(ControlOutcome.Verified, actual);
            if (!current()) return Result(ControlOutcome.Cancelled, actual);
            return Result(actual is null ? ControlOutcome.Waiting : ControlOutcome.Failed, actual,
                "Windows did not read back the requested value.");
        }
        catch (Exception ex) when (IsProviderFailure(ex))
        {
            var access = ex is UnauthorizedAccessException or Win32Exception { NativeErrorCode: 5 or 1260 } ||
                ex.HResult == unchecked((int)0x80070005);
            ControlReading? observation = null;
            try { observation = provider.Read(control.Id, target, source); }
            catch (Exception readError) when (IsProviderFailure(readError)) { }
            if (observation is not null && observation.Identity == previous.Identity && observation.Matches(desired))
                return Result(ControlOutcome.Verified, observation);
            return Result(access ? ControlOutcome.PermissionRequired : ControlOutcome.Failed, observation, ex.Message);
        }
    }

    internal bool Restore(string id, ControlReading original, ControlReading expected,
        WindowsApplications.Foreground target, PowerSource source)
    {
        if (Provider(id) is not { } provider || TryRead(id, target, source) is not { } observed ||
            observed.Identity != expected.Identity || observed.DiffersFrom(expected)) return false;
        try
        {
            if (provider == _windows) _windows.Restore(id, original, observed, target, source, () => true);
            else if (original.Value is { } value) provider.Write(id, value, observed, target, source, () => true);
            else return false;
            var actual = TryRead(id, target, source);
            return actual is not null && actual.Identity == original.Identity && !actual.DiffersFrom(original) &&
                (original.Native is null || Equals(actual.Native, original.Native));
        }
        catch (Exception ex) when (IsProviderFailure(ex))
        {
            logger.LogWarning(ex, "Could not restore {Control}", id);
            return false;
        }
    }

    internal async Task<CompanionMedia?> ReadMediaAsync(WindowsApplications.Foreground target, CancellationToken token)
    {
        var media = await _media.ReadAsync(target.App, token);
        var volume = TryRead(AppVolume, target, PowerSource.Unknown)?.Value;
        var mute = TryRead(AppMute, target, PowerSource.Unknown)?.Value;
        return media is not null ? media with { Volume = volume, Muted = mute } :
            volume is not null || mute is not null ? new(null, null, false, false, false, false, volume, mute) : null;
    }

    internal Task<bool> InvokeMediaAsync(DiscoveredApplication app, string command, CancellationToken token) =>
        _media.InvokeAsync(app, command, token);

    private static bool IsProviderFailure(Exception ex) => ex is COMException or Win32Exception or UnauthorizedAccessException or
        InvalidOperationException or InvalidCastException or NotSupportedException;

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
    private static string ModeName(PowerPolicy mode) => mode switch
    {
        PowerPolicy.PowerSaver => "Best power efficiency",
        PowerPolicy.HighPerformance => "Best performance",
        PowerPolicy.UltimatePerformance => "Ultimate performance",
        _ => "Balanced"
    };
}

