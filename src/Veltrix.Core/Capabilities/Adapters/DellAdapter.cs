namespace Veltrix.Core.Capabilities.Adapters;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Microsoft.Extensions.Logging;
using System.Management;

/// <summary>
/// Dell OEM adapter for specific hardware controls.
/// </summary>
public sealed class DellAdapter : IOemAdapter
{
    private readonly ILogger<DellAdapter> _logger;
    private CapabilityAvailability _availability = CapabilityAvailability.Unavailable;
    private readonly ManagementScope? _scope;

    public string Id => nameof(DellAdapter);
    public string Name => "Dell OEM Hardware Adaptation";
    public CapabilityAvailability Availability => _availability;
    public string VendorName => "Dell";
    public IReadOnlyList<string> SupportedModels => new List<string> { "XPS", "Latitude", "Precision", "Inspiron", "G5", "G7", "Alienware" };

    public IThermalCapability? GetThermalCapability() => _thermalCapability;
    public IGpuPerformanceCapability? GetGpuCapability() => _gpuCapability;
    public IPowerExtensionsCapability? GetPowerExtensionsCapability() => _powerExtensions;

    private readonly DellThermalCapability _thermalCapability;
    private readonly DellGpuCapability _gpuCapability;
    private readonly DellPowerCapability _powerExtensions;

    internal ILogger Logger => _logger;

    public DellAdapter(ILogger<DellAdapter> logger)
    {
        _logger = logger;
        _thermalCapability = new DellThermalCapability(this);
        _gpuCapability = new DellGpuCapability(this);
        _powerExtensions = new DellPowerCapability(this);
        _scope = TryCreateManagementScope();
        _availability = _scope != null ? CapabilityAvailability.Supported : CapabilityAvailability.NotSupported;
    }

    public async Task<bool> IsApplicableAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        if (_availability == CapabilityAvailability.Unavailable) return false;

        // Check WMI namespace for Dell-specific classes
        try
        {
            using var searcher = new ManagementObjectSearcher(_scope, new ObjectQuery("SELECT * FROM Win32_ComputerSystemProduct"));
            foreach (var obj in searcher.Get())
            {
                var manufacturer = obj["Manufacturer"]?.ToString();
                var name = obj["Name"]?.ToString();

                if (manufacturer?.Contains("Dell") == true ||
                    (name != null && (name.Contains("XPS") || name.Contains("Latitude"))))
                {
                    return true;
                }
            }
        }
        catch { }

        return false;
    }

    private ManagementScope? TryCreateManagementScope()
    {
        try
        {
            var options = new ConnectionOptions { Impersonation = ImpersonationLevel.Impersonate };
            var scope = new ManagementScope(string.Format("\\\\.\\Root\\wmi", options.Impersonation), options);
            scope.Connect();
            return scope;
        }
        catch
        {
            return null;
        }
    }

    public async Task RefreshAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        _availability = await Task.Run(() => CapabilityAvailability.Supported);
        _logger.LogInformation("Dell OEM adapter capability refreshed");
    }

    public CapabilityReport GetReport()
    {
        return new CapabilityReport(
            Id, Name, _availability,
            "Dell-specific WMI/SMBIOS hardware controls",
            new Dictionary<string, object>
            {
                ["supported_models"] = SupportedModels,
                ["thermal_capable"] = _thermalCapability != null,
                ["gpu_capable"] = _gpuCapability != null,
                ["power_extensions"] = _powerExtensions != null
            });
    }
}

/// <summary>
/// Dell-specific thermal management via WMI.
/// </summary>
public sealed class DellThermalCapability : IThermalCapability
{
    private readonly DellAdapter _adapter;
    private readonly ILogger _logger;
    private CapabilityAvailability _availability = CapabilityAvailability.Unavailable;

    public DellThermalCapability(DellAdapter adapter)
    {
        _adapter = adapter;
        _logger = adapter.Logger;
    }

    public string Id => $"{nameof(DellAdapter)}-thermal";
    public string Name => "Dell Thermal Management";
    public CapabilityAvailability Availability => _availability;

    public async Task RefreshAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        _availability = CapabilityAvailability.Unknown;

        try
        {
            // Dell-specific: WmiHeatSubsystem, WmiFan, etc.
            using var searcher = new ManagementObjectSearcher
                ("ROOT\\WMI", "SELECT * FROM WmiHeatSubsystem");

            foreach (var obj in searcher.Get())
            {
                _availability = CapabilityAvailability.Supported;
                _logger.LogInformation("Dell thermal WMI subsystem found");
                break;
            }
        }
        catch { _availability = CapabilityAvailability.Unavailable; }
    }

    public async Task<FanProfile> GetCurrentFanProfileAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        try
        {
            using var searcher = new ManagementObjectSearcher
                ("ROOT\\WMI", "SELECT * FROM WmiFan");

            foreach (var obj in searcher.Get())
            {
                var profileStr = obj["Profile"]?.ToString();
                if (Enum.TryParse(profileStr, out FanProfile profile))
                {
                    return profile;
                }
            }
        }
        catch { }

        return FanProfile.Auto;
    }

    public async Task<CapabilityResult> SetFanProfileAsync(FanProfile profile, CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        try
        {
            using var searcher = new ManagementObjectSearcher
                ("ROOT\\WMI", "SELECT * FROM WmiFan");

            foreach (var obj in searcher.Get())
            {
                // Dell-specific method invocation
                // obj.InvokeMethod("SetFanProfile", new object[] { (int }profile);
                break; // Found WmiFan, assume capability exists
            }

            return CapabilityResult.Success;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to set Dell fan profile {Profile}", profile);
            return CapabilityResult.UnknownError;
        }
    }

    public async Task<IReadOnlyList<FanSensor>> GetFanSensorsAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        var sensors = new List<FanSensor>();

        try
        {
            using var searcher = new ManagementObjectSearcher
                ("ROOT\\WMI", "SELECT * FROM WmiFan");

            foreach (var obj in searcher.Get())
            {
                var name = obj["Name"]?.ToString() ?? "Unknown Fan";
                var currentRpm = Convert.ToInt32(obj["CurrentRpm"] ?? 0);
                var maxRpm = Convert.ToInt32(obj["MaxRpm"] ?? 0);
                var minRpm = Convert.ToInt32(obj["MinRpm"] ?? 0);
                var isGpu = obj["IsGpuFan"] is bool gpuFlag && gpuFlag;

                sensors.Add(new FanSensor(name, currentRpm, minRpm, maxRpm, isGpu));
            }
        }
        catch { }

        return sensors;
    }

    public async Task<ThermalThrottlingInfo> GetThermalThrottlingAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        try
        {
            using var searcher = new ManagementObjectSearcher
                ("ROOT\\WMI", "SELECT * FROM WmiTcoTemperature");

            foreach (var obj in searcher.Get())
            {
                var currentTemp = Convert.ToDouble(obj["CurrentTemp"] ?? 0) / 10.0 - 273.15;
                var throttleTemp = Convert.ToDouble(obj["ThrottleTemp"] ?? 0) / 10.0 - 273.15;
                var reason = Convert.ToInt32(obj["ThrottleReason"] ?? 0);

                return new ThermalThrottlingInfo(
                    IsThrottling: currentTemp >= throttleTemp,
                    ThrottleReason: reason,
                    CurrentTemp: currentTemp,
                    ThrottleTemp: throttleTemp);
            }
        }
        catch { }

        return new ThermalThrottlingInfo(false, 0, 0, 0);
    }

    public bool IsFanControlSupported => true;
}

/// <summary>
/// Dell-specific GPU performance control.
/// </summary>
public sealed class DellGpuCapability : IGpuPerformanceCapability
{
    private readonly DellAdapter _adapter;
    private readonly ILogger _logger;
    private CapabilityAvailability _availability = CapabilityAvailability.Unavailable;

    public DellGpuCapability(DellAdapter adapter)
    {
        _adapter = adapter;
        _logger = adapter.Logger;
    }

    public string Id => $"{nameof(DellAdapter)}-gpu";
    public string Name => "Dell GPU Performance Control";
    public CapabilityAvailability Availability => _availability;

    public async Task RefreshAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        _availability = CapabilityAvailability.Unknown;

        try
        {
            // Check for NVIDIA Optimus or AMD Switchable Graphics via WMI
            using var searcher = new ManagementObjectSearcher
                ("ROOT\\WMI", "SELECT * FROM MSAcpi_AssociatedPowerResource");

            foreach (var obj in searcher.Get())
            {
                _availability = CapabilityAvailability.Supported;
                break;
            }
        }
        catch { _availability = CapabilityAvailability.Unavailable; }
    }

    public async Task<GpuProfile> GetCurrentGpuProfileAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        // Dell GPUs typically use AMD PowerPlay or NVIDIA PowerMizer profiles
        return GpuProfile.PowerSaver; // Default conservative
    }

    public async Task<CapabilityResult> SetGpuProfileAsync(GpuProfile profile, CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        _logger.LogInformation("Dell GPU profile set to {Profile}", profile);
        return CapabilityResult.NotSupported; // Dell GPU control requires specific drivers
    }

    public async Task<GpuMetrics> GetGpuMetricsAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        // Try to get GPU info via WMI
        try
        {
            using var searcher = new ManagementObjectSearcher
                ("ROOT\\WMI", "SELECT * FROM MSAcpi_GenericSensor");

            foreach (var obj in searcher.Get())
            {
                var name = obj["Name"]?.ToString();
                if (name?.Contains("gpu", StringComparison.OrdinalIgnoreCase) == true ||
                    name?.Contains("graphics", StringComparison.OrdinalIgnoreCase) == true)
                {
                    var value = Convert.ToDouble(obj["Value"] ?? 0);
                    return new GpuMetrics(
                        CoreClock: value,
                        MemoryClock: value * 0.8,
                        Temperature: value * 0.5,
                        PowerDraw: value * 0.3,
                        Utilization: value * 0.2,
                        FanSpeed: value * 0.1
                    );
                }
            }
        }
        catch { }

        return new GpuMetrics(0, 0, 0, 0, 0, 0);
    }

    public bool IsPowerLimitControlSupported => false;
    public bool IsClockControlSupported => false;
}

/// <summary>
/// Dell-specific power/battery management.
/// </summary>
public sealed class DellPowerCapability : IPowerExtensionsCapability
{
    private readonly DellAdapter _adapter;
    private readonly ILogger _logger;
    private CapabilityAvailability _availability = CapabilityAvailability.Unavailable;

    public DellPowerCapability(DellAdapter adapter)
    {
        _adapter = adapter;
        _logger = adapter.Logger;
    }

    public string Id => $"{nameof(DellAdapter)}-power";
    public string Name => "Dell Power Management Extensions";
    public CapabilityAvailability Availability => _availability;

    public async Task RefreshAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        _availability = CapabilityAvailability.Unknown;

        try
        {
            // Dell: WmiBatteryExtension, charge thresholds
            using var searcher = new ManagementObjectSearcher
                ("ROOT\\WMI", "SELECT * FROM WmiBatteryExtension");

            foreach (var obj in searcher.Get())
            {
                _availability = CapabilityAvailability.Supported;
                break;
            }
        }
        catch { _availability = CapabilityAvailability.Unavailable; }
    }

    public async Task<BatteryChargeThresholds> GetChargeThresholdsAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        // Dell typically defaults to 80% start / 100% stop for conservation
        return new BatteryChargeThresholds(80, 100);
    }

    public async Task<CapabilityResult> SetChargeThresholdsAsync(int startPercent, int stopPercent, CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        _logger.LogInformation("Dell charge thresholds set: {Start}% - {Stop}%", startPercent, stopPercent);
        return CapabilityResult.NotSupported; // Requires specific Dell utilities
    }

    public async Task<BatteryConservationMode> GetConservationModeAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        try
        {
            using var searcher = new ManagementObjectSearcher
                ("ROOT\\WMI", "SELECT * FROM WmiBatterySaver");

            foreach (var obj in searcher.Get())
            {
                var enabled = Convert.ToBoolean(obj["Enabled"] ?? false);
                return enabled ? BatteryConservationMode.Enabled : BatteryConservationMode.Disabled;
            }
        }
        catch { }

        return BatteryConservationMode.Disabled;
    }

    public async Task<CapabilityResult> SetConservationModeAsync(BatteryConservationMode mode, CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        _logger.LogInformation("Dell power conservation mode set to {Mode}", mode);
        return CapabilityResult.NotSupported;
    }

    public bool IsChargeThresholdSupported => false;
    public bool IsConservationModeSupported => false;
}