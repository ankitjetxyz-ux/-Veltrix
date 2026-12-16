namespace Veltrix.Core.Capabilities.Adapters;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;

/// <summary>
/// Base interface for OEM-specific hardware adapters.
/// </summary>
public interface IOemAdapter : ICapability
{
    /// <summary>OEM vendor name.</summary>
    string VendorName { get; }

    /// <summary>Supported device models (partial match).</summary>
    IReadOnlyList<string> SupportedModels { get; }

    /// <summary>Checks if this adapter applies to the current hardware.</summary>
    Task<bool> IsApplicableAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets thermal/fan control capability if supported.</summary>
    IThermalCapability? GetThermalCapability();

    /// <summary>Gets GPU performance control capability if supported.</summary>
    IGpuPerformanceCapability? GetGpuCapability();

    /// <summary>Gets power/battery management extensions if supported.</summary>
    IPowerExtensionsCapability? GetPowerExtensionsCapability();
}

/// <summary>
/// Thermal and fan control capability.
/// </summary>
public interface IThermalCapability : ICapability
{
    Task<FanProfile> GetCurrentFanProfileAsync(CancellationToken cancellationToken = default);
    Task<CapabilityResult> SetFanProfileAsync(FanProfile profile, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<FanSensor>> GetFanSensorsAsync(CancellationToken cancellationToken = default);
    Task<ThermalThrottlingInfo> GetThermalThrottlingAsync(CancellationToken cancellationToken = default);
    bool IsFanControlSupported { get; }
}

/// <summary>
/// GPU performance capability (per-vendor overclock/underclock, power limits).
/// </summary>
public interface IGpuPerformanceCapability : ICapability
{
    Task<GpuProfile> GetCurrentGpuProfileAsync(CancellationToken cancellationToken = default);
    Task<CapabilityResult> SetGpuProfileAsync(GpuProfile profile, CancellationToken cancellationToken = default);
    Task<GpuMetrics> GetGpuMetricsAsync(CancellationToken cancellationToken = default);
    bool IsPowerLimitControlSupported { get; }
    bool IsClockControlSupported { get; }
}

/// <summary>
/// Power management extensions (battery charge thresholds, conservation modes).
/// </summary>
public interface IPowerExtensionsCapability : ICapability
{
    Task<BatteryChargeThresholds> GetChargeThresholdsAsync(CancellationToken cancellationToken = default);
    Task<CapabilityResult> SetChargeThresholdsAsync(int startPercent, int stopPercent, CancellationToken cancellationToken = default);
    Task<BatteryConservationMode> GetConservationModeAsync(CancellationToken cancellationToken = default);
    Task<CapabilityResult> SetConservationModeAsync(BatteryConservationMode mode, CancellationToken cancellationToken = default);
    bool IsChargeThresholdSupported { get; }
    bool IsConservationModeSupported { get; }
}

// Data types for OEM capabilities
public enum FanProfile { Silent = 1, Balanced = 2, Performance = 3, Custom = 4, Auto = 5 }
public enum GpuProfile { PowerSaver = 1, Balanced = 2, Performance = 3, MaxPerformance = 4, Custom = 5 }
public enum BatteryConservationMode { Disabled = 0, Enabled = 1, Adaptive = 2 }

public sealed record FanSensor(string Name, int CurrentRpm, int MinRpm, int MaxRpm, bool IsGpuFan);
public sealed record FanProfileInfo(FanProfile Profile, string Description, IReadOnlyList<FanCurvePoint> Curve);
public sealed record FanCurvePoint(int TempCelsius, int FanPercent);
public sealed record ThermalThrottlingInfo(bool IsThrottling, int ThrottleReason, double CurrentTemp, double ThrottleTemp);

public sealed record GpuProfileInfo(GpuProfile Profile, string Description, int PowerLimitPercent, int CoreClockOffset, int MemoryClockOffset);
public sealed record GpuMetrics(double CoreClock, double MemoryClock, double Temperature, double PowerDraw, double Utilization, double FanSpeed);

public sealed record BatteryChargeThresholds(int StartThresholdPercent, int StopThresholdPercent);