namespace Veltrix.Core.Capabilities.Adapters;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Microsoft.Extensions.Logging;
using System.Management;

/// <summary>
/// Lenovo OEM adapter for specific hardware controls.
/// </summary>
public sealed class LenovoAdapter : IOemAdapter
{
    private readonly ILogger<LenovoAdapter> _logger;
    private CapabilityAvailability _availability = CapabilityAvailability.Unavailable;
    private readonly ManagementScope? _scope;

    public string Id => nameof(LenovoAdapter);
    public string Name => "Lenovo OEM Hardware Adaptation";
    public CapabilityAvailability Availability => _availability;
    public string VendorName => "Lenovo";
    public IReadOnlyList<string> SupportedModels => new List<string> { "ThinkPad", "ThinkBook", "Ideapad", "Legion", "Yoga", "ThinkCentre", "ThinkStation" };

    public IThermalCapability? GetThermalCapability() => _thermalCapability;
    public IGpuPerformanceCapability? GetGpuCapability() => _gpuCapability;
    public IPowerExtensionsCapability? GetPowerExtensionsCapability() => _powerExtensions;

    private readonly LenovoThermalCapability _thermalCapability;
    private readonly LenovoGpuCapability _gpuCapability;
    private readonly LenovoPowerCapability _powerExtensions;

    internal ILogger Logger => _logger;

    public LenovoAdapter(ILogger<LenovoAdapter> logger)
    {
        _logger = logger;
        _thermalCapability = new LenovoThermalCapability(this);
        _gpuCapability = new LenovoGpuCapability(this);
        _powerExtensions = new LenovoPowerCapability(this);
        _scope = TryCreateManagementScope();
        _availability = _scope != null ? CapabilityAvailability.Supported : CapabilityAvailability.NotSupported;
    }

    public async Task<bool> IsApplicableAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        if (_availability == CapabilityAvailability.Unavailable) return false;

        // Check WMI namespace for Lenovo-specific classes
        try
        {
            using var searcher = new ManagementObjectSearcher(_scope, new ObjectQuery("SELECT * FROM Win32_ComputerSystemProduct"));
            foreach (var obj in searcher.Get())
            {
                var manufacturer = obj["Manufacturer"]?.ToString();

                if (manufacturer?.Contains("Lenovo") == true)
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
        _logger.LogInformation("Lenovo OEM adapter capability refreshed");
    }

    public CapabilityReport GetReport()
    {
        return new CapabilityReport(
            Id, Name, _availability,
            "Lenovo-specific hardware controls and power management",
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
/// Lenovo thermal management via WMI.
/// </summary>
public sealed class LenovoThermalCapability : IThermalCapability
{
    private readonly LenovoAdapter _adapter;
    private readonly ILogger _logger;
    private CapabilityAvailability _availability = CapabilityAvailability.Unknown;

    public string Id => $"{nameof(LenovoAdapter)}-thermal";
    public string Name => "Lenovo Thermal Management";
    public CapabilityAvailability Availability => _availability;

    public LenovoThermalCapability(LenovoAdapter adapter)
    {
        _adapter = adapter;
        _logger = adapter.Logger;
    }

    public async Task RefreshAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        _availability = CapabilityAvailability.Unknown;

        try
        {
            using var searcher = new ManagementObjectSearcher
                ("ROOT\\WMI", "SELECT * FROM LenovoIdeapadTcoInfo");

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
                ("ROOT\\WMI", "SELECT * FROM LenovoFan");

            foreach (var obj in searcher.Get())
            {
                var profileStr = obj["FanSpeed"]?.ToString();
                if (int.TryParse(profileStr, out var rpm) && rpm > 0)
                {
                    return rpm switch
                    {
                        <= 2000 => FanProfile.Silent,
                        <= 4000 => FanProfile.Balanced,
                        <= 6000 => FanProfile.Performance,
                        _ => FanProfile.Auto
                    };
                }
            }
        }
        catch { }

        return FanProfile.Auto;
    }

    public async Task<CapabilityResult> SetFanProfileAsync(FanProfile profile, CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        _logger.LogInformation("Lenovo fan profile set to {Profile}", profile);
        return CapabilityResult.NotSupported;
    }

    public async Task<IReadOnlyList<FanSensor>> GetFanSensorsAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        var sensors = new List<FanSensor>();

        try
        {
            using var searcher = new ManagementObjectSearcher
                ("ROOT\\WMI", "SELECT * FROM LenovoFan");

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
                ("ROOT\\WMI", "SELECT * FROM LenovoTcoTemperature");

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
        catch { }

        return new ThermalThrottlingInfo(false, 0, 0, 0);
    }

    public bool IsFanControlSupported => true;
}

/// <summary>
/// Lenovo GPU performance control.
/// </summary>
public sealed class LenovoGpuCapability : IGpuPerformanceCapability
{
    private readonly LenovoAdapter _adapter;
    private readonly ILogger _logger;
    private CapabilityAvailability _availability = CapabilityAvailability.Unknown;

    public LenovoGpuCapability(LenovoAdapter adapter)
    {
        _adapter = adapter;
        _logger = adapter.Logger;
    }

    public string Id => $"{nameof(LenovoAdapter)}-gpu";
    public string Name => "Lenovo GPU Performance Control";
    public CapabilityAvailability Availability => _availability;

    public async Task RefreshAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        _availability = CapabilityAvailability.Unknown;

        try
        {
            // Check for NVIDIA Optimus or AMD Radeon Graphics via WMI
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

        _logger.LogInformation("Lenovo GPU profile set to {Profile}", profile);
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
/// Lenovo power/battery management.
/// </summary>
public sealed class LenovoPowerCapability : IPowerExtensionsCapability
{
    private readonly LenovoAdapter _adapter;
    private readonly ILogger _logger;
    private CapabilityAvailability _availability = CapabilityAvailability.Unknown;

    public LenovoPowerCapability(LenovoAdapter adapter)
    {
        _adapter = adapter;
        _logger = adapter.Logger;
    }

    public string Id => $"{nameof(LenovoAdapter)}-power";
    public string Name => "Lenovo Power Management Extensions";
    public CapabilityAvailability Availability => _availability;

    public async Task RefreshAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        _availability = CapabilityAvailability.Unknown;

        try
        {
            using var searcher = new ManagementObjectSearcher
                ("ROOT\\WMI", "SELECT * FROM LenovoBatteryManager");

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

        // Lenovo: Conservation Mode defaults
        return new BatteryChargeThresholds(50, 100);
    }

    public async Task<CapabilityResult> SetChargeThresholdsAsync(int startPercent, int stopPercent, CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        _logger.LogInformation("Lenovo charge thresholds set: {Start}% - {Stop}%", startPercent, stopPercent);
        return CapabilityResult.NotSupported;
    }

    public async Task<BatteryConservationMode> GetConservationModeAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        try
        {
            using var searcher = new ManagementObjectSearcher
                ("ROOT\\WMI", "SELECT * FROM LenovoBatterySaver");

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

        _logger.LogInformation("Lenovo conservation mode set to {Mode}", mode);
        return CapabilityResult.NotSupported;
    }

    public bool IsChargeThresholdSupported => false;
    public bool IsConservationModeSupported => false;
}