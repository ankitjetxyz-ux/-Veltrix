namespace Veltrix.Core.Interfaces;

using Veltrix.Core.Models;

/// <summary>
/// Capability for collecting system telemetry.
/// </summary>
public interface ITelemetryCapability : ICapability
{
    /// <summary>Collects a full system state snapshot.</summary>
    Task<SystemState> CollectAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets current CPU usage percentage.</summary>
    Task<double> GetCpuUsageAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets current GPU usage percentage (if supported).</summary>
    Task<double?> GetGpuUsageAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets current memory pressure.</summary>
    Task<double> GetMemoryPressureAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets battery status.</summary>
    Task<BatteryInfo> GetBatteryInfoAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets current thermal state.</summary>
    Task<ThermalState> GetThermalStateAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets foreground process information.</summary>
    Task<ForegroundInfo> GetForegroundInfoAsync(CancellationToken cancellationToken = default);
    Task<ForegroundInfo> GetForegroundInfoAsync(PrivacyPreferences privacy, CancellationToken cancellationToken = default) =>
        GetForegroundInfoAsync(cancellationToken);
}

/// <summary>
/// Battery information.
/// </summary>
public sealed record BatteryInfo(
    int PercentRemaining,
    PowerSource PowerSource,
    bool IsCharging,
    TimeSpan? EstimatedTimeRemaining,
    long? DesignCapacityWh,
    long? FullChargeCapacityWh,
    bool? EnergySaverEnabled = null
);

/// <summary>
/// Foreground process information.
/// </summary>
public sealed record ForegroundInfo(
    int ProcessId,
    string ProcessName,
    string ExecutablePath,
    string? WindowTitle,
    string? CommandLine,
    DateTimeOffset StartTime
);
