namespace Veltrix.Service.Monitoring;

using System.Management;
using Microsoft.Win32;
using Veltrix.Core.Models;

internal static class WindowsHardwareInventory
{
    internal static IReadOnlyList<HardwareDevice> Read()
    {
        var devices = new List<HardwareDevice>
        {
            new("Windows", Environment.OSVersion.Version.ToString(),
                $"{System.Runtime.InteropServices.RuntimeInformation.OSArchitecture} · {Environment.ProcessorCount} logical processors")
        };
        Query("Win32_ComputerSystem", "Manufacturer, Model", item =>
            devices.Add(new("Computer", $"{item["Manufacturer"]} {item["Model"]}".Trim())));
        Query("Win32_Processor", "Name, Manufacturer, NumberOfCores, MaxClockSpeed, VirtualizationFirmwareEnabled", item =>
            devices.Add(new("Processor", item["Name"]?.ToString() ?? "Processor",
                $"{item["Manufacturer"]} · {item["NumberOfCores"]} cores · {item["MaxClockSpeed"]} MHz · firmware virtualization {item["VirtualizationFirmwareEnabled"]}")));
        Query("Win32_VideoController", "Name, DriverVersion, CurrentHorizontalResolution, CurrentVerticalResolution, CurrentRefreshRate", item =>
        {
            var details = new List<string>(3);
            if (item["DriverVersion"] is string { Length: > 0 } driver) details.Add($"Driver {driver}");
            if (item["CurrentHorizontalResolution"] is uint width && width > 0 && item["CurrentVerticalResolution"] is uint height && height > 0)
                details.Add($"{width} × {height}");
            if (item["CurrentRefreshRate"] is uint rate && rate > 1) details.Add($"{rate} Hz");
            devices.Add(new("Graphics", item["Name"]?.ToString() ?? "Graphics adapter", string.Join(" · ", details)));
        });
        Query("Win32_Battery", "Name, BatteryStatus", item =>
            devices.Add(new("Battery", item["Name"]?.ToString() ?? "Battery", $"Status code {item["BatteryStatus"]}")));
        Query("Win32_Fan", "Name", item => devices.Add(new("Cooling", item["Name"]?.ToString() ?? "Fan")));
        Query("Win32_TemperatureProbe", "Name", item => devices.Add(new("Sensor", item["Name"]?.ToString() ?? "Temperature sensor")));
        ReadManufacturerSoftware(devices);
        return devices.Distinct().ToArray();
    }

    private static void Query(string className, string fields, Action<ManagementObject> add)
    {
        try
        {
            using var search = new ManagementObjectSearcher(@"root\cimv2", $"SELECT {fields} FROM {className}",
                new EnumerationOptions { Timeout = TimeSpan.FromSeconds(2), ReturnImmediately = true });
            using var results = search.Get();
            foreach (ManagementObject item in results)
            {
                using (item) add(item);
            }
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { }
    }

    private static void ReadManufacturerSoftware(List<HardwareDevice> devices)
    {
        string[] vendors = ["ASUS", "Lenovo", "Dell", "HP ", "Acer", "MSI", "Samsung", "Gigabyte", "Surface", "LG "];
        try
        {
            foreach (var root in new[] { Registry.LocalMachine, Registry.CurrentUser })
            foreach (var location in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                         @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
            {
                using var installed = root.OpenSubKey(location);
                if (installed is null) continue;
                foreach (var key in installed.GetSubKeyNames())
                {
                    using var product = installed.OpenSubKey(key);
                    if (product?.GetValue("DisplayName") is not string name) continue;
                    var publisher = product.GetValue("Publisher") as string ?? "";
                    if (vendors.Any(vendor => name.Contains(vendor, StringComparison.OrdinalIgnoreCase) ||
                        publisher.StartsWith(vendor.Trim(), StringComparison.OrdinalIgnoreCase)))
                        devices.Add(new("Manufacturer software", name, publisher));
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
    }
}

