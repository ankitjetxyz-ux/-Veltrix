namespace Veltrix.Service.Monitoring;

using Veltrix.Core.Capabilities.Windows;
using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Microsoft.Extensions.Logging;

public sealed partial class ApplicationExecutionBridge(IPanelBrightnessProvider panel, WindowsDisplayCapability display,
    WindowsPowerPolicyCapability power, EnergySaverSession saver, WindowsApplications applications,
    Veltrix.Service.State.SqliteStateStore storage, ILogger<ApplicationExecutionBridge> logger)
{
    internal sealed record Brightness(string? Panel, string? External, int Value, IReadOnlyList<byte> Levels);
    internal sealed record PowerReading(PowerSource Source, Guid Scheme, Guid? Mode, string Label, PowerPolicy? Policy);
    private IReadOnlyList<PowerPolicy> _schemes = [];
    private DateTimeOffset _nextSchemeRead;

    internal Task RefreshDisplaysAsync(CancellationToken token) => display.RefreshAvailabilityAsync(token);

    internal Brightness? ReadBrightness()
    {
        try
        {
            if (panel.Read() is { } reading)
            {
                var levels = reading.Levels.Where(level => level is >= 10 and <= 100).Order().ToArray();
                if (levels.Length > 0) return new(reading.InstanceId, null, reading.Current, levels);
            }
        }
        catch (Exception ex) when (ex is System.Management.ManagementException or UnauthorizedAccessException or
            System.Runtime.InteropServices.COMException)
        {
            logger.LogDebug(ex, "Could not read internal panel brightness");
        }

        return display.ReadSingleExternalBrightness() is { } external
            ? new(null, external.Monitor, external.Current, Enumerable.Range(10, 91).Select(i => (byte)i).ToArray())
            : null;
    }

    internal async Task<(Brightness? Actual, string Result)> SetBrightnessAsync(Brightness before, int percent,
        Func<bool> isCurrent)
    {
        if (!isCurrent()) return (before, "Superseded");
        var rounded = before.Levels.MinBy(level => Math.Abs(level - percent));
        if (before.Value == rounded) return (before, $"Verified at {before.Value}%");
        CapabilityResult result;
        int expected;
        if (before.Panel is { } name)
        {
            var ready = panel.Read(name);
            if (ready?.Current != before.Value || !isCurrent()) return (ReadBrightness(), "Brightness changed before execution");
            result = panel.Write(name, rounded);
            expected = rounded;
        }
        else if (before.External is { } monitor &&
            display.WriteExternalBrightness(monitor, before.Value, rounded, isCurrent) is { } write)
        {
            (result, expected) = write;
        }
        else return (ReadBrightness(), "Display brightness control is unavailable");

        return await VerifyBrightnessAsync(before, expected, result, ReadBrightness, isCurrent);
    }

    internal static async Task<(Brightness? Actual, string Result)> VerifyBrightnessAsync(Brightness before, int expected,
        CapabilityResult result, Func<Brightness?> read, Func<bool> isCurrent)
    {
        bool Matches(Brightness? actual) => actual?.Value == expected &&
            actual.Panel == before.Panel && actual.External == before.External;

        var actual = read();
        if (!Matches(actual) && result is CapabilityResult.Success or CapabilityResult.UnknownError && isCurrent())
        {
            await Task.Delay(100);
            actual = read();
        }

        return (actual, Matches(actual) ? $"Verified at {expected}%" : result == CapabilityResult.Success
            ? "The display did not report the requested brightness" : $"Brightness control returned {result}");
    }

    internal Task<(bool? Actual, string Status)> SetSaverAsync(bool desired, AuditEntry context,
        Func<bool> current, CancellationToken token, bool waitForPanel = false) =>
        saver.ApplyProfileAsync(desired, context, current, token, waitForPanel);

    internal string GlobalSaverRule => saver.ActiveRule;
    internal void ResumeSaverPolicy() => saver.ResumePolicy();
    internal bool CanControlSaver(BatteryInfo battery) => saver.CanControl(battery);
    internal Task InspectSaverShellAsync(CancellationToken token) => saver.InspectShellAsync(token);

    internal async Task<(bool? Actual, string Status, bool? Target)> ApplyGlobalSaverAsync(BatteryInfo battery,
        UserPreferences preferences, AuditEntry context, Func<bool> current, CancellationToken token)
    {
        var result = await saver.ReconcileAsync(
            new ActivityContext
            {
                Type = ActivityType.Unknown, Confidence = 0, ForegroundProcessId = 0, ForegroundProcessName = context.ForegroundProcess,
                ForegroundProcessPath = "", DetectedAt = DateTimeOffset.UtcNow, Duration = TimeSpan.Zero
            }, SystemState.Create(battery: battery.PercentRemaining, powerSource: battery.PowerSource) with
            { EnergySaverEnabled = battery.EnergySaverEnabled }, preferences, context, token, current);
        return (result.Actual, result.Status, saver.GlobalTarget);
    }

    internal Task<string?> RestoreSaverAsync(CancellationToken token) => saver.RestoreAsync(token);

    internal PowerReading? ReadPower(PowerSource source)
    {
        if (power.GetActivePowerScheme() is not Guid scheme) return null;
        var mode = power.IsBalancedSchemeActive ? power.ReadPowerMode(source) : null;
        var candidates = Enum.GetValues<PowerPolicy>();
        PowerPolicy? selected = candidates.Where(p => mode.HasValue
                ? power.TryGetModeId(p, out var id) && mode == id
                : power.TryGetSchemeId(p, out var schemeId) && scheme == schemeId)
            .Select(p => (PowerPolicy?)p).FirstOrDefault();
        return new(source, scheme, mode, power.DescribeActivePower(source), selected);
    }

    internal async Task<IReadOnlyList<PowerPolicy>> ModesAsync(PowerReading? state, CancellationToken token)
    {
        if (DateTimeOffset.UtcNow >= _nextSchemeRead)
        {
            _schemes = await power.GetAvailablePoliciesAsync(token);
            _nextSchemeRead = DateTimeOffset.UtcNow.AddSeconds(30);
        }
        var canUseMode = state?.Mode is not null || state is not null && _schemes.Contains(PowerPolicy.Balanced) &&
            power.ReadPowerMode(state.Source).HasValue;
        return canUseMode ? _schemes.Concat(Enum.GetValues<PowerPolicy>().Where(p => power.TryGetModeId(p, out _)))
            .Distinct().ToArray() : _schemes;
    }

    internal (PowerReading? Actual, string Result) SetPower(PowerReading before, PowerPolicy target,
        Func<bool> isCurrent, CancellationToken token)
    {
        if (!isCurrent()) return (before, "Superseded");
        if (before.Policy == target) return (before, $"Verified {before.Label}");
        var ready = ReadPower(before.Source);
        if (ready != before || !isCurrent()) return (ready, "Power mode changed before execution");

        var result = CapabilityResult.NotSupported;
        if (power.TryGetModeId(target, out var mode))
        {
            if (before.Mode.HasValue && isCurrent())
                result = power.SetPowerMode(before.Source, mode);
            else if (_schemes.Contains(PowerPolicy.Balanced) && power.ReadPowerMode(before.Source).HasValue &&
                power.TryGetSchemeId(PowerPolicy.Balanced, out var balancedScheme) && isCurrent())
            {
                var activated = power.SetActiveScheme(balancedScheme, out _, token, isCurrent);
                if (activated == CapabilityResult.Success && isCurrent())
                {
                    result = power.SetPowerMode(before.Source, mode);
                    if (result != CapabilityResult.Success && isCurrent() &&
                        power.GetActivePowerScheme() == balancedScheme && power.ReadPowerMode(before.Source) != mode)
                        power.SetActiveScheme(before.Scheme, out _, token, isCurrent);
                }
                else result = activated;
            }
        }
        if (result == CapabilityResult.NotSupported && _schemes.Contains(target) &&
            power.TryGetSchemeId(target, out var scheme) && isCurrent())
        {
            result = power.SetActiveScheme(scheme, out _, token, isCurrent);
            if (result == CapabilityResult.Success && target == PowerPolicy.Balanced &&
                power.ReadPowerMode(before.Source) is Guid overlay && overlay != Guid.Empty &&
                power.TryGetModeId(target, out var balanced) && isCurrent())
                result = power.SetPowerMode(before.Source, balanced);
        }
        var actual = ReadPower(before.Source);
        return (actual, actual?.Policy == target
            ? $"Verified {actual.Label}" : result == CapabilityResult.Success
            ? "Windows did not report the requested power mode" : $"Power mode control returned {result}");
    }
}
