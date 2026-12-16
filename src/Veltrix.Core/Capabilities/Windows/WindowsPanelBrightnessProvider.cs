namespace Veltrix.Core.Capabilities.Windows;

using System.Management;
using Microsoft.Extensions.Logging;
using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;

public sealed class WindowsPanelBrightnessProvider(ILogger<WindowsPanelBrightnessProvider> logger) : IPanelBrightnessProvider
{
    private const string Scope = @"root\wmi";

    public PanelBrightness? Read(string? instanceId = null)
    {
        using var query = Search("SELECT InstanceName, CurrentBrightness, Level FROM WmiMonitorBrightness WHERE Active = TRUE");
        using var results = query.Get();
        PanelBrightness? panel = null;
        foreach (ManagementObject monitor in results)
        {
            using (monitor)
            {
                if (monitor["InstanceName"] is not string name ||
                    (instanceId is not null && !name.Equals(instanceId, StringComparison.OrdinalIgnoreCase)))
                    continue;

                if (panel is not null || monitor["CurrentBrightness"] is not byte current ||
                    monitor["Level"] is not byte[] levels || levels.Length == 0)
                    return null;

                panel = new PanelBrightness(name, current, levels);
            }
        }
        return panel;
    }

    public CapabilityResult Write(string instanceId, byte brightness)
    {
        using var query = Search("SELECT * FROM WmiMonitorBrightnessMethods WHERE Active = TRUE");
        using var results = query.Get();
        foreach (ManagementObject monitor in results)
        {
            using (monitor)
            {
                if (monitor["InstanceName"] is not string name || !name.Equals(instanceId, StringComparison.OrdinalIgnoreCase))
                    continue;

                using var input = monitor.GetMethodParameters("WmiSetBrightness");
                input["Timeout"] = 0u;
                input["Brightness"] = brightness;
                using var output = monitor.InvokeMethod("WmiSetBrightness", input, null);
                if (output?["ReturnValue"] is not uint result)
                {
                    logger.LogWarning("WmiSetBrightness returned no status code");
                    return CapabilityResult.UnknownError;
                }
                if (result != 0) logger.LogWarning("WmiSetBrightness returned 0x{Status:X8}", result);
                return result switch
                {
                    0 => CapabilityResult.Success,
                    5 => CapabilityResult.AccessDenied,
                    50 => CapabilityResult.NotSupported,
                    _ => CapabilityResult.UnknownError
                };
            }
        }
        return CapabilityResult.NotSupported;
    }

    private static ManagementObjectSearcher Search(string query) =>
        new(new ManagementScope(Scope), new ObjectQuery(query),
            new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(2) });
}
