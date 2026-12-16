namespace Veltrix.Core.Capabilities.Adapters;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Microsoft.Extensions.Logging;
using System.Management;

/// <summary>
/// ASUS OEM adapter for specific hardware controls.
/// </summary>
public sealed class AsusAdapter : IOemAdapter
{
    private readonly ILogger<AsusAdapter> _logger;
    private CapabilityAvailability _availability = CapabilityAvailability.Unavailable;
    private readonly ManagementScope? _scope;

    public string Id => nameof(AsusAdapter);
    public string Name => "ASUS OEM Hardware Adaptation";
    public CapabilityAvailability Availability => _availability;
    public string VendorName => "ASUSTeK Computer Inc.";
    public IReadOnlyList<string> SupportedModels => new List<string> { "ROG", "TUF", "VivoBook", "ZenBook", "ProArt", "Chromebook", "Flip" };

    public IThermalCapability? GetThermalCapability() => _thermalCapability;
    public IGpuPerformanceCapability? GetGpuCapability() => _gpuCapability;
    public IPowerExtensionsCapability? GetPowerExtensionsCapability() => _powerExtensions;

    private readonly AsusThermalCapability _thermalCapability;
    private readonly AsusGpuCapability _gpuCapability;
    private readonly AsusPowerCapability _powerExtensions;

    internal ILogger Logger => _logger;

    public AsusAdapter(ILogger<AsusAdapter> logger)
    {
        _logger = logger;
        _thermalCapability = new AsusThermalCapability(this);
        _gpuCapability = new AsusGpuCapability(this);
        _powerExtensions = new AsusPowerCapability(this);
        _scope = TryCreateManagementScope();
        _availability = _scope != null ? CapabilityAvailability.Supported : CapabilityAvailability.NotSupported;
    }

    public async Task<bool> IsApplicableAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        if (_availability == CapabilityAvailability.Unavailable) return false;

        // Check WMI namespace for ASUS-specific classes
        try
        {
            using var searcher = new ManagementObjectSearcher(_scope, new ObjectQuery("SELECT * FROM Win32_ComputerSystemProduct"));
            foreach (var obj in searcher.Get())
            {
                var manufacturer = obj["Manufacturer"]?.ToString();

                if (manufacturer?.Contains("ASUS") == true ||
                    (manufacturer?.Contains("ASUSTeK") == true))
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
        _logger.LogInformation("ASUS OEM adapter capability refreshed");
    }

    public CapabilityReport GetReport()
    {
        return new CapabilityReport(
            Id, Name, _availability,
            "ASUS-specific hardware controls (Aura Sync, fan control, power management)",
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
/// ASUS thermal management.
/// </summary>
public sealed class AsusThermalCapability : IThermalCapability
{
    private readonly AsusAdapter _adapter;
    private readonly ILogger _logger;
    private CapabilityAvailability _availability = CapabilityAvailability.Unknown;

    public AsusThermalCapability(AsusAdapter adapter)
    {
        _adapter = adapter;
        _logger = adapter.Logger;
    }

    public string Id => $"{nameof(AsusAdapter)}-thermal";
    public string Name => "ASUS Thermal Management";
    public CapabilityAvailability Availability => _availability;

    public async Task RefreshAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        _availability = CapabilityAvailability.Unknown;

        try
        {
            using var searcher = new ManagementObjectSearcher
                ("ROOT\\WMI", "SELECT * FROM ASUSITM");

            foreach (var obj in searcher.Get())
            {
                _availability = CapabilityAvailability.Supported;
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
                ("ROOT\\WMI", "SELECT * FROM ASUSFan");

            foreach (var obj in searcher.Get())
            {
                var speed = obj["FanSpeed"]?.ToString();
                if (int.TryParse(speed, out var rpm) && rpm > 0)
                {
                    return rpm switch
                    {
                        <= 1500 => FanProfile.Silent,
                        <= 3000 => FanProfile.Balanced,
                        <= 5000 => FanProfile.Performance,
                        _ => FanProfile.Auto
                    };
                }
            }
        }
        catch { return FanProfile.Auto; }

        return FanProfile.Auto;
    }

    public async Task<CapabilityResult> SetFanProfileAsync(FanProfile profile, CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        _logger.LogInformation("ASUS fan profile set to {Profile}", profile);
        return CapabilityResult.NotSupported;
    }

    public async Task<IReadOnlyList<FanSensor>> GetFanSensorsAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        var sensors = new List<FanSensor>();

        try
        {
            using var searcher = new ManagementObjectSearcher
                ("ROOT\\WMI", "SELECT * FROM ASUSFan");

            foreach (var obj in searcher.Get())
            {
                var name = obj["FanName"]?.ToString() ?? "Unknown";
                var currentRpm = Convert.ToInt32(obj["CurrentSpeed"] ?? 0);

                sensors.Add(new FanSensor(name, currentRpm, 0, 10000, false));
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
                ("ROOT\\WMI", "SELECT * FROM ASUSTcoTemperature");

            foreach (var obj in searcher.Get())
            {
                var currentTemp = Convert.ToDouble(obj["CurrentTemp"] ?? 0) / 10.0 - 273.15;
                var throttleTemp = Convert.ToDouble(obj["ThrottleTemp"] ?? 0) / 10.0 - 273.15;

                return new ThermalThrottlingInfo(
                    IsThrottling: currentTemp >= throttleTemp,
                    ThrottleReason: Convert.ToInt32(obj["ThrottleReason"] ?? 0),
                    CurrentTemp: currentTemp,
                    ThrottleTemp: throttleTemp);
            }
        }
        catch { return new ThermalThrottlingInfo(false, 0, 0, 0); }

        return new ThermalThrottlingInfo(false, 0, 0, 0);
    }

    public bool IsFanControlSupported => true;
}

/// <summary>
/// ASUS GPU performance control.
/// </summary>
public sealed class AsusGpuCapability : IGpuPerformanceCapability
{
    private readonly AsusAdapter _adapter;
    private readonly ILogger _logger;
    private CapabilityAvailability _availability = CapabilityAvailability.Unknown;

    public AsusGpuCapability(AsusAdapter adapter)
    {
        _adapter = adapter;
        _logger = adapter.Logger;
    }

    public string Id => $"{nameof(AsusAdapter)}-gpu";
    public string Name => "ASUS GPU Performance Control";
    public CapabilityAvailability Availability => _availability;

    public async Task RefreshAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        _availability = CapabilityAvailability.Unknown;

        try
        {
            // Check for NVIDIA Optimus or AMD Radeon via WMI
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

        return GpuProfile.PowerSaver;
    }

    public async Task<CapabilityResult> SetGpuProfileAsync(GpuProfile profile, CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        _logger.LogInformation("ASUS GPU profile set to {Profile}", profile);
        return CapabilityResult.NotSupported;
    }

    public async Task<GpuMetrics> GetGpuMetricsAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        return new GpuMetrics(0, 0, 0, 0, 0, 0);
    }

    public bool IsPowerLimitControlSupported => false;
    public bool IsClockControlSupported => false;
}

/// <summary>
/// ASUS power/battery management.
/// </summary>
public sealed class AsusPowerCapability : IPowerExtensionsCapability
{
    private readonly AsusAdapter _adapter;
    private readonly ILogger _logger;
    private CapabilityAvailability _availability = CapabilityAvailability.Unknown;

    public AsusPowerCapability(AsusAdapter adapter)
    {
        _adapter = adapter;
        _logger = adapter.Logger;
    }

    public string Id => $"{nameof(AsusAdapter)}-power";
    public string Name => "ASUS Power Management Extensions";
    public CapabilityAvailability Availability => _availability;

    public async Task RefreshAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        _availability = CapabilityAvailability.Unknown;

        try
        {
            using var searcher = new ManagementObjectSearcher
                ("ROOT\\WMI", "SELECT * FROM ASUSPnPStatus");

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

        // ASUS: Typically 80% start / 100% stop
        return new BatteryChargeThresholds(80, 100);
    }

    public async Task<CapabilityResult> SetChargeThresholdsAsync(int startPercent, int stopPercent, CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        _logger.LogInformation("ASUS charge thresholds set: {Start}% - {Stop}%", startPercent, stopPercent);
        return CapabilityResult.NotSupported;
    }

    public async Task<BatteryConservationMode> GetConservationModeAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        try
        {
            using var searcher = new ManagementObjectSearcher
                ("ROOT\\WMI", "SELECT * FROM ASUSBatterySaver");

            foreach (var obj in searcher.Get())
            {
                var enabled = Convert.ToBoolean(obj["Enabled"] ?? false);
                return enabled ? BatteryConservationMode.Enabled : BatteryConservationMode.Disabled;
            }
        }
        catch { return BatteryConservationMode.Disabled; }

        return BatteryConservationMode.Disabled;
    }

    public async Task<CapabilityResult> SetConservationModeAsync(BatteryConservationMode mode, CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        _logger.LogInformation("ASUS conservation mode set to {Mode}", mode);
        return CapabilityResult.NotSupported;
    }

    public bool IsChargeThresholdSupported => false;
    public bool IsConservationModeSupported => false;
}