namespace Veltrix.Service.Hosting;

using System.Diagnostics;
using System.Text.RegularExpressions;
using Veltrix.Core.Capabilities.Windows;
using Veltrix.Core.Models;
using Microsoft.Extensions.Logging;

internal static class PowerDiagnostics
{
    public static async Task<int> RunAsync(string[] command)
    {
        using var logging = LoggerFactory.Create(builder => builder.AddConsole());
        var power = new WindowsPowerPolicyCapability(logging.CreateLogger<WindowsPowerPolicyCapability>());
        switch (command)
        {
            case ["energy-saver", "status"]:
            case ["energy-saver", "capabilities"]:
            case ["energy-saver", "probe-threshold", "100", "--authorize"]:
            case ["energy-saver", "probe-threshold", "0", "--authorize"]:
                return await new EnergySaverDiagnostics(power,
                    new WindowsTelemetryCapability(logging.CreateLogger<WindowsTelemetryCapability>()))
                    .RunAsync(command);
            case ["energy-saver", "inspect-shell"]:
            case ["energy-saver", "on", "--authorize"]:
            case ["energy-saver", "off", "--authorize"]:
            case ["energy-saver", "toggle", "--authorize"]:
            case ["energy-saver", "probe-shell", "--authorize"]:
                return await EnergySaverShellDiagnostics.RunAsync(command,
                    new EnergySaverShellController(new WindowsTelemetryCapability(
                        logging.CreateLogger<WindowsTelemetryCapability>())));
            case ["power", "list"]:
                foreach (var scheme in WindowsPowerPolicyCapability.EnumerateSchemes())
                    Console.WriteLine(scheme);
                return 0;
            case ["power", "status"]:
                Console.WriteLine($"Active scheme: {power.GetActivePowerScheme()}");
                Console.WriteLine($"Configured AC mode: {power.ReadPowerMode(PowerSource.AC)?.ToString() ?? "unavailable"}");
                Console.WriteLine($"Configured battery mode: {power.ReadPowerMode(PowerSource.Battery)?.ToString() ?? "unavailable"}");
                return await ReadActiveWithPowerCfgAsync() == power.GetActivePowerScheme() &&
                    power.GetActivePowerScheme().HasValue ? 0 : 1;
            case ["power", "probe-scheme", var value, "--authorize"] when Guid.TryParse(value, out var target):
                return await ProbeAsync(power, target);
            case ["power", "probe-mode", var sourceName, var policyName, "--authorize"]
                when Enum.TryParse<PowerSource>(sourceName, true, out var source) &&
                     source is PowerSource.AC or PowerSource.Battery &&
                     Enum.TryParse<PowerPolicy>(policyName, true, out var policy) &&
                     power.TryGetModeId(policy, out var mode):
                if (!power.IsBalancedSchemeActive) return 1;
                return await ProbeSettingAsync(mode, () => Task.FromResult(power.ReadPowerMode(source)), desired =>
                {
                    var result = power.SetPowerMode(source, desired, out var code);
                    Console.WriteLine($"Native {source} power-mode setter: {code?.ToString() ?? "not invoked"} ({result})");
                    return result;
                }, $"{source} configured power mode");
            default:
                Console.Error.WriteLine("Usage: system-control power {list|status|probe-scheme <installed-guid> --authorize|probe-mode <AC|Battery> <PowerSaver|Balanced|HighPerformance> --authorize}");
                Console.Error.WriteLine("       system-control energy-saver {status|capabilities|inspect-shell|on --authorize|off --authorize|toggle --authorize|probe-shell --authorize|probe-threshold <0|100> --authorize}");
                return 2;
        }
    }

    private static async Task<int> ProbeAsync(WindowsPowerPolicyCapability power, Guid target)
    {
        if (!WindowsPowerPolicyCapability.EnumerateSchemes().Contains(target) ||
            await ReadActiveWithPowerCfgAsync() != power.GetActivePowerScheme())
        {
            Console.Error.WriteLine("Probe requires a different installed scheme and an independently confirmed baseline.");
            return 1;
        }

        return await ProbeSettingAsync(target, ReadActiveWithPowerCfgAsync, desired =>
        {
            var result = power.SetActiveScheme(desired, out var code);
            Console.WriteLine($"PowerSetActiveScheme: {code?.ToString() ?? "not invoked"} ({result})");
            return result;
        }, "active scheme");
    }

    private static async Task<int> ProbeSettingAsync(Guid target, Func<Task<Guid?>> read,
        Func<Guid, CapabilityResult> write, string setting)
    {
        var baseline = await read();
        if (!baseline.HasValue || baseline == target)
        {
            Console.Error.WriteLine("Probe requires a readable baseline different from the target.");
            return 1;
        }

        var record = Path.Combine(Path.GetTempPath(), $"Veltrix-power-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(record, $"Setting: {setting}{Environment.NewLine}Original: {baseline:D}{Environment.NewLine}Probe target: {target:D}");
        Console.WriteLine($"Restoration record: {record}");
        Console.WriteLine($"Before: {baseline:D}. Target: {target:D}.");
        var verified = false;
        var restored = false;
        try
        {
            var result = write(target);
            var observed = await read();
            verified = result == CapabilityResult.Success && observed == target;
            Console.WriteLine($"Observed: {observed}. Verified: {verified}.");
        }
        finally
        {
            var current = await read();
            if (current == target)
                write(baseline.Value);
            restored = await read() == baseline;
            Console.WriteLine($"Original setting confirmed: {restored}.");
            if (restored) File.Delete(record);
        }
        return verified && restored ? 0 : 1;
    }

    private static async Task<Guid?> ReadActiveWithPowerCfgAsync()
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"))
        {
            ArgumentList = { "/getactivescheme" },
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        }) ?? throw new InvalidOperationException("Windows did not start powercfg.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            Console.Error.WriteLine("powercfg timed out.");
            return null;
        }
        var message = await output;
        Console.WriteLine($"powercfg /getactivescheme exit {process.ExitCode}: {message.Trim()}");
        var diagnostics = await error;
        if (!string.IsNullOrWhiteSpace(diagnostics)) Console.Error.WriteLine(diagnostics.Trim());
        var guid = Regex.Match(message, @"[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}");
        return process.ExitCode == 0 && Guid.TryParse(guid.Value, out var value) ? value : null;
    }
}
