namespace Veltrix.Core.Capabilities.Windows;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Management;
using System.Runtime.InteropServices;

/// <summary>
/// Windows implementation of display management using DDC/CI and Monitor Configuration APIs.
/// </summary>
public sealed class WindowsDisplayCapability : IDisplayCapability
{
    private readonly ILogger<WindowsDisplayCapability> _logger;
    private readonly DisplayOptions _options;
    private CapabilityAvailability _availability = CapabilityAvailability.Unknown;
    private bool _brightnessSupported = false;
    private bool _ddcSupported = false;
    private readonly List<PhysicalMonitor> _monitors = new();
    private readonly Dictionary<DisplayProfile, (uint Red, uint Green, uint Blue)> _colorProfiles = new()
    {
        [DisplayProfile.Cool] = (6500, 6500, 10000),    // 6500K - bluish
        [DisplayProfile.Neutral] = (10000, 10000, 10000), // 6500K neutral
        [DisplayProfile.Warm] = (10000, 8000, 5000),     // 4000K - amber
    };

    public string Id => nameof(IDisplayCapability);
    public string Name => "Windows Display Management (DDC/CI + WMI)";
    public CapabilityAvailability Availability => _availability;
    public bool IsBrightnessSupported => _brightnessSupported;

    public WindowsDisplayCapability(ILogger<WindowsDisplayCapability> logger, IOptions<DisplayOptions> options)
    {
        _logger = logger;
        _options = options.Value;
    }

    public async Task RefreshAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        try
        {
            var refreshed = GetPhysicalMonitors();
            lock (_monitors)
            {
                foreach (var monitor in _monitors.Where(m => m.Handle != IntPtr.Zero))
                    DestroyPhysicalMonitor(monitor.Handle);
                _monitors.Clear();
                _monitors.AddRange(refreshed);
            }

            if (_monitors.Count > 0)
            {
                _availability = CapabilityAvailability.Supported;
                _brightnessSupported = _monitors.Any(m => m.BrightnessSupported);
                _ddcSupported = _monitors.Any(m => m.DdcSupported);

                _logger.LogInformation("Display capability available: {Count} monitors, brightness: {Brightness}, DDC/CI: {Ddc}",
                    _monitors.Count, _brightnessSupported, _ddcSupported);
            }
            else
            {
                _availability = CapabilityAvailability.NotSupported;
                _logger.LogWarning("No physical monitors detected");
            }
        }
        catch (Exception ex)
        {
            _availability = CapabilityAvailability.Unavailable;
            _logger.LogWarning(ex, "Display capability unavailable");
        }
    }

    public async Task<DisplayProfile> GetCurrentProfileAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        // Read current color temperature from first DDC-capable monitor
        var ddcMonitor = _monitors.FirstOrDefault(m => m.DdcSupported);
        if (ddcMonitor != null && ddcMonitor.Handle != IntPtr.Zero)
        {
            var (r, g, b) = GetColorGains(ddcMonitor);
            return MatchColorProfile(r, g, b);
        }
        return DisplayProfile.Neutral;
    }

    public async Task<CapabilityResult> SetProfileAsync(
        DisplayProfile profile,
        int? brightnessPercent = null,
        CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        if (!_monitors.Any())
        {
            return CapabilityResult.NotSupported;
        }

        var results = new List<CapabilityResult>();

        foreach (var monitor in _monitors)
        {
            // Apply color temperature via DDC/CI
            if (profile != DisplayProfile.Custom && monitor.DdcSupported && _colorProfiles.TryGetValue(profile, out var gains))
            {
                var result = SetColorGains(monitor, gains.Red, gains.Green, gains.Blue);
                results.Add(result);
                if (result != CapabilityResult.Success)
                {
                    _logger.LogWarning("Failed to set color profile {Profile} on monitor {Desc}: {Result}",
                        profile, monitor.Description, result);
                }
            }

            // Apply brightness
            if (brightnessPercent.HasValue && monitor.BrightnessSupported)
            {
                var brightnessResult = SetMonitorBrightness(monitor, brightnessPercent.Value);
                results.Add(brightnessResult);
                if (brightnessResult != CapabilityResult.Success)
                {
                    _logger.LogWarning("Failed to set brightness {Brightness}% on monitor {Desc}: {Result}",
                        brightnessPercent, monitor.Description, brightnessResult);
                }
            }
        }

        if (results.Count == 0 || results.All(r => r == CapabilityResult.NotSupported)) return CapabilityResult.NotSupported;
        return results.All(r => r == CapabilityResult.Success)
            ? CapabilityResult.Success
            : results.FirstOrDefault(r => r != CapabilityResult.Success && r != CapabilityResult.NotSupported, CapabilityResult.UnknownError);
    }

    public async Task<int?> GetBrightnessAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        var brightnessMonitor = _monitors.FirstOrDefault(m => m.BrightnessSupported);
        if (brightnessMonitor != null && brightnessMonitor.Handle != IntPtr.Zero)
        {
            return GetMonitorBrightness(brightnessMonitor);
        }
        return null;
    }

    public async Task<CapabilityResult> SetBrightnessAsync(
        int brightnessPercent,
        CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        if (brightnessPercent < 0 || brightnessPercent > 100)
        {
            return CapabilityResult.InvalidParameter;
        }

        if (!_brightnessSupported)
        {
            return CapabilityResult.NotSupported;
        }

        var results = new List<CapabilityResult>();
        foreach (var monitor in _monitors.Where(m => m.BrightnessSupported))
        {
            results.Add(SetMonitorBrightness(monitor, brightnessPercent));
        }

        return results.All(r => r == CapabilityResult.Success) ? CapabilityResult.Success : CapabilityResult.UnknownError;
    }

    public bool IsProfileSupported(DisplayProfile profile) => true;

    public (string Monitor, int Current)? ReadSingleExternalBrightness()
    {
        lock (_monitors)
        {
            var monitor = SingleExternalMonitor();
            if (monitor is null) return null;
            uint min = 0, max = 0, current = 0;
            if (!GetMonitorBrightness(monitor.Handle, ref min, ref current, ref max) || max <= min ||
                current < min || current > max) return null;
            return (monitor.DeviceId, (int)Math.Round(100d * (current - min) / (max - min)));
        }
    }

    public (CapabilityResult Result, int Expected)? WriteExternalBrightness(string id, int before,
        int percent, Func<bool> isCurrent)
    {
        lock (_monitors)
        {
            var monitor = SingleExternalMonitor();
            if (monitor?.DeviceId != id) return null;
            uint min = 0, max = 0, current = 0;
            if (!GetMonitorBrightness(monitor.Handle, ref min, ref current, ref max) || max <= min ||
                current < min || current > max || (int)Math.Round(100d * (current - min) / (max - min)) != before)
                return null;
            var raw = min + (uint)Math.Round((max - min) * percent / 100d);
            var expected = (int)Math.Round(100d * (raw - min) / (max - min));
            if (!isCurrent()) return null;
            return (SetMonitorBrightness(monitor.Handle, raw) ? CapabilityResult.Success : CapabilityResult.UnknownError, expected);
        }
    }

    private PhysicalMonitor? SingleExternalMonitor()
    {
        var matches = _monitors.Where(m => m.Source == MonitorSource.Dxva2 &&
            m.Handle != IntPtr.Zero && m.BrightnessSupported).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private List<PhysicalMonitor> GetPhysicalMonitors()
    {
        var monitors = new List<PhysicalMonitor>();

        try
        {
            // Method 1: EnumDisplayMonitors + GetPhysicalMonitorsFromHMONITOR (dxva2.dll)
            var callback = new MonitorEnumProc((IntPtr hMonitor, IntPtr hdc, ref RECT lprcMonitor, IntPtr dwData) =>
            {
                var info = new MONITORINFOEX { cbSize = (uint)Marshal.SizeOf<MONITORINFOEX>() };
                if (GetMonitorInfo(hMonitor, ref info))
                {
                    var physicalMonitors = GetPhysicalMonitorsFromHMONITOR(hMonitor, info.szDevice);
                    monitors.AddRange(physicalMonitors);
                }
                return true;
            });

            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "dxva2 monitor enumeration failed");
        }

        // Method 2: WMI WmiMonitorBrightness / WmiMonitorColorCharacteristics (fallback)
        if (monitors.Count == 0)
        {
            try
            {
                monitors.AddRange(GetMonitorsViaWmi());
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "WMI monitor enumeration failed");
            }
        }

        return monitors;
    }

    private List<PhysicalMonitor> GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, string device)
    {
        var result = new List<PhysicalMonitor>();
        try
        {
            uint count = 0;
            if (GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, ref count) && count > 0)
            {
                var physicalMonitors = new PHYSICAL_MONITOR[count];
                if (GetPhysicalMonitorsFromHMONITOR(hMonitor, count, physicalMonitors))
                {
                    foreach (var pm in physicalMonitors)
                    {
                        var brightnessSupported = CheckBrightnessSupport(pm.hPhysicalMonitor);
                        var ddcSupported = CheckDdcSupport(pm.hPhysicalMonitor);

                        result.Add(new PhysicalMonitor
                        {
                            Handle = pm.hPhysicalMonitor,
                            Description = pm.szPhysicalMonitorDescription,
                            DeviceId = $"{device}:{pm.szPhysicalMonitorDescription}",
                            BrightnessSupported = brightnessSupported,
                            DdcSupported = ddcSupported,
                            Source = MonitorSource.Dxva2
                        });
                    }
                }
            }
        }
        catch { }
        return result;
    }

    private List<PhysicalMonitor> GetMonitorsViaWmi()
    {
        var monitors = new List<PhysicalMonitor>();

        try
        {
            // Query WmiMonitorBrightness for brightness-capable monitors
            using var searcher = new ManagementObjectSearcher("root\\wmi", "SELECT * FROM WmiMonitorBrightness");
            foreach (ManagementObject obj in searcher.Get())
            {
                var instanceName = obj["InstanceName"]?.ToString() ?? "";
                var brightnessSupported = true; // WmiMonitorBrightness implies support

                // Try to get color characteristics
                bool ddcSupported = false;
                try
                {
                    using var colorSearcher = new ManagementObjectSearcher("root\\wmi",
                        $"SELECT * FROM WmiMonitorColorCharacteristics WHERE InstanceName = '{instanceName}'");
                    ddcSupported = colorSearcher.Get().Count > 0;
                }
                catch { }

                monitors.Add(new PhysicalMonitor
                {
                    Handle = IntPtr.Zero,
                    Description = instanceName,
                    BrightnessSupported = brightnessSupported,
                    DdcSupported = ddcSupported,
                    Source = MonitorSource.Wmi,
                    WmiInstanceName = instanceName
                });
            }
        }
        catch { }

        return monitors;
    }

    private bool CheckBrightnessSupport(IntPtr monitorHandle)
    {
        try
        {
            uint min = 0, max = 0, current = 0;
            return GetMonitorBrightness(monitorHandle, ref min, ref current, ref max);
        }
        catch { return false; }
    }

    private bool CheckDdcSupport(IntPtr monitorHandle)
    {
        try
        {
            // Try to read a VCP code (0x10 = brightness) to verify DDC/CI works
            uint current = 0, max = 0;
            return GetVCPFeature(monitorHandle, 0x10, IntPtr.Zero, ref current, ref max);
        }
        catch { return false; }
    }

    private CapabilityResult SetColorGains(PhysicalMonitor monitor, uint red, uint green, uint blue)
    {
        if (!monitor.DdcSupported || monitor.Handle == IntPtr.Zero)
        {
            return SetColorGainsWmi(monitor, red, green, blue);
        }

        try
        {
            // VCP codes: 0x16 = Red Gain, 0x18 = Green Gain, 0x1A = Blue Gain
            var results = new[]
            {
                SetVCPFeature(monitor.Handle, 0x16, red),
                SetVCPFeature(monitor.Handle, 0x18, green),
                SetVCPFeature(monitor.Handle, 0x1A, blue)
            };

            return results.All(r => r) ? CapabilityResult.Success : CapabilityResult.UnknownError;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "DDC/CI color gain failed");
            return CapabilityResult.UnknownError;
        }
    }

    private CapabilityResult SetColorGainsWmi(PhysicalMonitor monitor, uint red, uint green, uint blue)
    {
        if (string.IsNullOrEmpty(monitor.WmiInstanceName)) return CapabilityResult.NotSupported;

        try
        {
            // WMI doesn't directly support setting color gains easily
            _logger.LogDebug("WMI color gain setting not implemented");
            return CapabilityResult.NotSupported;
        }
        catch { return CapabilityResult.UnknownError; }
    }

    private (uint Red, uint Green, uint Blue) GetColorGains(PhysicalMonitor monitor)
    {
        if (!monitor.DdcSupported || monitor.Handle == IntPtr.Zero)
        {
            return (10000, 10000, 10000);
        }

        try
        {
            uint red = 0, green = 0, blue = 0;
            GetVCPFeature(monitor.Handle, 0x16, IntPtr.Zero, ref red, ref red);
            GetVCPFeature(monitor.Handle, 0x18, IntPtr.Zero, ref green, ref green);
            GetVCPFeature(monitor.Handle, 0x1A, IntPtr.Zero, ref blue, ref blue);
            return (red, green, blue);
        }
        catch { return (10000, 10000, 10000); }
    }

    private DisplayProfile MatchColorProfile(uint r, uint g, uint b)
    {
        var profiles = _colorProfiles.Select(kvp => (kvp.Key, Distance: ColorDistance(kvp.Value, (r, g, b))))
            .OrderBy(x => x.Distance)
            .ToList();

        return profiles.First().Key;
    }

    private double ColorDistance((uint R, uint G, uint B) a, (uint R, uint G, uint B) b)
    {
        var dr = (double)a.R - b.R;
        var dg = (double)a.G - b.G;
        var db = (double)a.B - b.B;
        return Math.Sqrt(dr * dr + dg * dg + db * db);
    }

    private int GetMonitorBrightness(PhysicalMonitor monitor)
    {
        if (monitor.Source == MonitorSource.Dxva2 && monitor.Handle != IntPtr.Zero)
        {
            uint min = 0, max = 0, current = 0;
            if (GetMonitorBrightness(monitor.Handle, ref min, ref current, ref max))
            {
                return (int)current;
            }
        }
        else if (monitor.Source == MonitorSource.Wmi && !string.IsNullOrEmpty(monitor.WmiInstanceName))
        {
        }

        return 50;
    }

    private CapabilityResult SetMonitorBrightness(PhysicalMonitor monitor, int brightness)
    {
        if (monitor.Source == MonitorSource.Dxva2 && monitor.Handle != IntPtr.Zero)
        {
            try
            {
                if (SetMonitorBrightness(monitor.Handle, (uint)brightness))
                {
                    return CapabilityResult.Success;
                }
                return CapabilityResult.UnknownError;
            }
            catch { return CapabilityResult.UnknownError; }
        }
        else if (monitor.Source == MonitorSource.Wmi && !string.IsNullOrEmpty(monitor.WmiInstanceName))
        {
            try
            {
                using var searcher = new ManagementObjectSearcher("root\\wmi",
                    $"SELECT * FROM WmiMonitorBrightnessMethods WHERE InstanceName = '{monitor.WmiInstanceName}'");
                foreach (ManagementObject obj in searcher.Get())
                {
                    obj.InvokeMethod("WmiSetBrightness", new object[] { uint.MaxValue, (uint)brightness });
                    return CapabilityResult.Success;
                }
            }
            catch { return CapabilityResult.UnknownError; }
        }

        return CapabilityResult.NotSupported;
    }

    public CapabilityReport GetReport()
    {
        return new CapabilityReport(
            Id, Name, _availability,
            "Windows Monitor Configuration APIs (dxva2.dll, DDC/CI via VCP codes, WMI fallback)",
            new Dictionary<string, object>
            {
                ["monitor_count"] = _monitors.Count,
                ["brightness_supported"] = _brightnessSupported,
                ["ddc_ci_supported"] = _ddcSupported,
                ["monitors"] = _monitors.Select(m => new
                {
                    description = m.Description,
                    brightness = m.BrightnessSupported,
                    ddc = m.DdcSupported,
                    source = m.Source.ToString()
                }).ToList()
            });
    }

    // P/Invoke - dxva2.dll
    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("dxva2.dll")]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, ref uint pdwNumberOfPhysicalMonitors);

    [DllImport("dxva2.dll")]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll")]
    private static extern bool DestroyPhysicalMonitor(IntPtr monitor);

    [DllImport("dxva2.dll")]
    private static extern bool GetMonitorBrightness(IntPtr hMonitor, ref uint pdwMinimumBrightness, ref uint pdwCurrentBrightness, ref uint pdwMaximumBrightness);

    [DllImport("dxva2.dll")]
    private static extern bool SetMonitorBrightness(IntPtr hMonitor, uint dwNewBrightness);

    [DllImport("dxva2.dll")]
    private static extern bool GetVCPFeature(IntPtr hMonitor, byte bVCPCode, IntPtr pvFeature, ref uint pdwCurrentValue, ref uint pdwMaximumValue);

    [DllImport("dxva2.dll")]
    private static extern bool SetVCPFeature(IntPtr hMonitor, byte bVCPCode, uint dwNewValue);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFOEX
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int left, top, right, bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    private enum MonitorSource { Dxva2, Wmi }

    private sealed class PhysicalMonitor
    {
        public IntPtr Handle { get; set; }
        public string Description { get; set; } = "";
        public string DeviceId { get; init; } = "";
        public bool BrightnessSupported { get; set; }
        public bool DdcSupported { get; set; }
        public MonitorSource Source { get; set; }
        public string? WmiInstanceName { get; set; }
    }
}

/// <summary>
/// Configuration options for display capability.
/// </summary>
public sealed class DisplayOptions
{
    public bool EnableDdcCi { get; set; } = true;
    public bool EnableWmiFallback { get; set; } = true;
    public int DefaultBrightness { get; set; } = 80;
}
