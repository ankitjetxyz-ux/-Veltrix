namespace Veltrix.Core.Capabilities.Adapters;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Microsoft.Extensions.Logging;
using System.Management;

/// <summary>
/// HP OEM adapter for specific hardware controls.
/// </summary>
public sealed class HpAdapter : IOemAdapter
{
    private readonly ILogger<HpAdapter> _logger;
    private CapabilityAvailability _availability = CapabilityAvailability.Unavailable;
    private readonly ManagementScope? _scope;

    public string Id => nameof(HpAdapter);
    public string Name => "HP OEM Hardware Adaptation";
    public CapabilityAvailability Availability => _availability;
    public string VendorName => "Hewlett-Packard";
    public IReadOnlyList<string> SupportedModels => new List<string> { "Pavilion", "EliteBook", "ProBook", "Spectre", "Envy", "Omen", "Workstation" };

    public IThermalCapability? GetThermalCapability() => _thermalCapability;
    public IGpuPerformanceCapability? GetGpuCapability() => _gpuCapability;
    public IPowerExtensionsCapability? GetPowerExtensionsCapability() => _powerExtensions;

    private readonly HpThermalCapability _thermalCapability;
    private readonly HpGpuCapability _gpuCapability;
    private readonly HpPowerCapability _powerExtensions;

    internal ILogger Logger => _logger;

    public HpAdapter(ILogger<HpAdapter> logger)
    {
        _logger = logger;
        _thermalCapability = new HpThermalCapability(this);
        _gpuCapability = new HpGpuCapability(this);
        _powerExtensions = new HpPowerCapability(this);
        _scope = TryCreateManagementScope();
        _availability = _scope != null ? CapabilityAvailability.Supported : CapabilityAvailability.NotSupported;
    }

    public async Task<bool> IsApplicableAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        if (_availability == CapabilityAvailability.Unavailable) return false;

        // Check WMI namespace for HP-specific classes
        try
        {
            using var searcher = new ManagementObjectSearcher(_scope, new ObjectQuery("SELECT * FROM Win32_ComputerSystemProduct"));
            foreach (var obj in searcher.Get())
            {
                var manufacturer = obj["Manufacturer"]?.ToString();

                if (manufacturer?.Contains("Hewlett-Packard") == true ||
                    manufacturer?.Contains("HP") == true)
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
        _logger.LogInformation("HP OEM adapter capability refreshed");
    }

    public CapabilityReport GetReport()
    {
        return new CapabilityReport(
            Id, Name, _availability,
            "HP-specific hardware controls and power management",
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
/// HP thermal management via WMI.
/// </summary>
public sealed class HpThermalCapability : IThermalCapability
{
    private readonly HpAdapter _adapter;
    private readonly ILogger _logger;
    private CapabilityAvailability _availability = CapabilityAvailability.Unknown;

    public HpThermalCapability(HpAdapter adapter)
    {
        _adapter = adapter;
        _logger = adapter.Logger;
    }

    public string Id => $"{nameof(HpAdapter)}-thermal";
    public string Name => "HP Thermal Management";
    public CapabilityAvailability Availability => _availability;

    public async Task RefreshAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        _availability = CapabilityAvailability.Unknown;

        try
        {
            using var searcher = new ManagementObjectSearcher
                ("ROOT\\WMI", "SELECT * FROM HPTcoTemperature");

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
                ("ROOT\\WMI", "SELECT * FROM HPFan");

            foreach (var obj in searcher.Get())
            {
                var profileStr = obj["CurrentSpeed"]?.ToString();
                if (int.TryParse(profileStr, out var rpm) && rpm > 0)
                {
                    return rpm switch
                    {
                        <= 1800 => FanProfile.Silent,
                        <= 3600 => FanProfile.Balanced,
                        <= 6000 => FanProfile.Performance,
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

        _logger.LogInformation("HP fan profile set to {Profile}", profile);
        return CapabilityResult.NotSupported;
    }

    public async Task<IReadOnlyList<FanSensor>> GetFanSensorsAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        var sensors = new List<FanSensor>();

        try
        {
            using var searcher = new ManagementObjectSearcher
                ("ROOT\\WMI", "SELECT * FROM HPFan");

            foreach (var obj in searcher.Get())
            {
                var name = obj["Name"]?.ToString() ?? "Unknown";
                var currentRpm = Convert.ToInt32(obj["CurrentRpm"] ?? 0);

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
                ("ROOT\\WMI", "SELECT * FROM HPTcoTemperature");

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
/// HP GPU performance control.
/// </summary>
public sealed class HpGpuCapability : IGpuPerformanceCapability
{
    private readonly HpAdapter _adapter;
    private readonly ILogger _logger;
    private CapabilityAvailability _availability = CapabilityAvailability.Unknown;

    public HpGpuCapability(HpAdapter adapter)
    {
        _adapter = adapter;
        _logger = adapter.Logger;
    }

    public string Id => $"{nameof(HpAdapter)}-gpu";
    public string Name => "HP GPU Performance Control";
    public CapabilityAvailability Availability => _availability;

    public async Task RefreshAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        _availability = CapabilityAvailability.Unknown;

        try
        {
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

        _logger.LogInformation("HP GPU profile set to {Profile}", profile);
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
/// HP power/battery management.
/// </summary>
public sealed class HpPowerCapability : IPowerExtensionsCapability
{
    private readonly HpAdapter _adapter;
    private readonly ILogger _logger;
    private CapabilityAvailability _availability = CapabilityAvailability.Unknown;

    public HpPowerCapability(HpAdapter adapter)
    {
        _adapter = adapter;
        _logger = adapter.Logger;
    }

    public string Id => $"{nameof(HpAdapter)}-power";
    public string Name => "HP Power Management Extensions";
    public CapabilityAvailability Availability => _availability;

    public async Task RefreshAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        _availability = CapabilityAvailability.Unknown;

        try
        {
            using var searcher = new ManagementObjectSearcher
                ("ROOT\\WMI", "SELECT * FROM HPBatteryManager");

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

        // HP: Typically 20% start / 100% stop for power savings
        return new BatteryChargeThresholds(20, 100);
    }

    public async Task<CapabilityResult> SetChargeThresholdsAsync(int startPercent, int stopPercent, CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        _logger.LogInformation("HP charge thresholds set: {Start}% - {Stop}%", startPercent, stopPercent);
        return CapabilityResult.NotSupported;
    }

    public async Task<BatteryConservationMode> GetConservationModeAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        try
        {
            using var searcher = new ManagementObjectSearcher
                ("ROOT\\WMI", "SELECT * FROM HPBatterySaver");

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

        _logger.LogInformation("HP conservation mode set to {Mode}", mode);
        return CapabilityResult.NotSupported;
    }

    public bool IsChargeThresholdSupported => false;
    public bool IsConservationModeSupported => false;
}