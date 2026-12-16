namespace Veltrix.Service.Hosting;

using Veltrix.Core.Capabilities.Windows;
using Veltrix.Core.Models;

internal sealed class EnergySaverDiagnostics(WindowsPowerPolicyCapability power, WindowsTelemetryCapability telemetry)
{
    public async Task<int> RunAsync(string[] command)
    {
        var initial = await telemetry.GetBatteryInfoAsync();
        Console.WriteLine($"Windows {Environment.OSVersion.Version}, {initial.PowerSource}, battery {initial.PercentRemaining}%, charging {initial.IsCharging}, Energy Saver {initial.EnergySaverEnabled?.ToString() ?? "unknown"}.");
        if (power.GetActivePowerScheme() is not Guid scheme) return 1;
        var acCode = WindowsEnergySaverThreshold.Read(scheme, PowerSource.AC, out var ac);
        var dcCode = WindowsEnergySaverThreshold.Read(scheme, PowerSource.Battery, out var dc);
        Console.WriteLine($"Scheme {scheme:D}. AC threshold: {(acCode == 0 ? ac.ToString() : "unavailable")} (code {acCode}). DC threshold: {(dcCode == 0 ? dc.ToString() : "unavailable")} (code {dcCode}).");
        if (command.Length == 2)
        {
            Console.WriteLine("Direct Energy Saver setter unavailable. Threshold probing tests a separate Windows policy.");
            return initial.EnergySaverEnabled.HasValue ? 0 : 1;
        }
        if (acCode != 0 || dcCode != 0 || !initial.EnergySaverEnabled.HasValue ||
            initial.PowerSource is not (PowerSource.AC or PowerSource.Battery) ||
            initial.PercentRemaining is < 15 or > 99)
        {
            Console.Error.WriteLine("Probe requires a readable baseline and a battery between 15% and 99%.");
            return 1;
        }

        var target = command[2] == "100" ? 100u : 0u;
        var desired = target == 100;
        var onAc = initial.PowerSource == PowerSource.AC;
        var original = onAc ? ac : dc;
        if (original == target || initial.EnergySaverEnabled == desired)
        {
            Console.Error.WriteLine("The threshold or actual state already matches the probe target. No transition can be demonstrated.");
            return 1;
        }

        var record = Path.Combine(Path.GetTempPath(), $"Veltrix-energy-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(record, $"Scheme {scheme:D}; AC {ac}; DC {dc}; source {initial.PowerSource}; probe threshold {target}");
        Console.WriteLine($"Restoration record: {record}");
        var transitioned = false;
        var restored = false;
        try
        {
            if (power.GetActivePowerScheme() == scheme && Write(target) == 0 &&
                power.GetActivePowerScheme() == scheme)
            {
                var result = power.SetActiveScheme(scheme, out var code);
                Console.WriteLine($"PowerSetActiveScheme code: {code} ({result}).");
                if (result == CapabilityResult.Success)
                    transitioned = await WaitForStateAsync(desired);
            }
        }
        finally
        {
            if (Read(out var current) == 0 && current == target && Write(original) == 0 &&
                power.GetActivePowerScheme() == scheme)
                power.SetActiveScheme(scheme);
            restored = Read(out var final) == 0 && final == original;
            var stateRestored = await WaitForStateAsync(initial.EnergySaverEnabled.Value);
            Console.WriteLine($"Threshold restored: {restored}. Initial Energy Saver state restored: {stateRestored}.");
            restored &= stateRestored;
            if (restored) File.Delete(record);
        }
        return transitioned && restored ? 0 : 1;

        uint Read(out uint value) => WindowsEnergySaverThreshold.Read(scheme, initial.PowerSource, out value);

        uint Write(uint value)
        {
            var code = WindowsEnergySaverThreshold.Write(scheme, initial.PowerSource, value);
            Console.WriteLine($"Write {initial.PowerSource} threshold {value}: native code {code}.");
            return code;
        }

        async Task<bool> WaitForStateAsync(bool expected)
        {
            var observed = await telemetry.GetBatteryInfoAsync();
            for (var attempt = 0; attempt < 20 && observed.PowerSource == initial.PowerSource &&
                 observed.EnergySaverEnabled != expected; attempt++)
            {
                await Task.Delay(250);
                observed = await telemetry.GetBatteryInfoAsync();
            }
            Console.WriteLine($"Expected {expected}, observed {observed.EnergySaverEnabled?.ToString() ?? "unknown"} on {observed.PowerSource}.");
            return observed.PowerSource == initial.PowerSource && observed.EnergySaverEnabled == expected;
        }
    }

}
