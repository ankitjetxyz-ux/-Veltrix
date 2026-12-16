namespace Veltrix.Core.Models;

/// <summary>
/// Current system state snapshot for decision making.
/// </summary>
public sealed record SystemState
{
    /// <summary>Current CPU usage percentage (0-100).</summary>
    public required double CpuUsagePercent { get; init; }

    /// <summary>Current GPU usage percentage (0-100), if available.</summary>
    public double? GpuUsagePercent { get; init; }
    public string? GpuStatus { get; init; }
    public double? DiskBytesPerSecond { get; init; }
    public double? NetworkBytesPerSecond { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<int> VideoDecodeProcesses { get; init; } = Array.Empty<int>();

    /// <summary>Current memory pressure (0-100, where 100 = critical).</summary>
    public required double MemoryPressurePercent { get; init; }

    /// <summary>Current battery percentage (0-100).</summary>
    public required int BatteryPercent { get; init; }
    public bool IsBatteryCharging { get; init; }
    public bool? EnergySaverEnabled { get; init; }

    /// <summary>Current power source.</summary>
    public required PowerSource PowerSource { get; init; }

    /// <summary>Current thermal state.</summary>
    public required ThermalState ThermalState { get; init; }

    /// <summary>Whether the system is in a modern standby / connected standby state.</summary>
    public bool IsModernStandby { get; init; }

    /// <summary>Time since last user input.</summary>
    public required TimeSpan IdleTime { get; init; }

    /// <summary>Number of logical processors.</summary>
    public int ProcessorCount { get; init; } = Environment.ProcessorCount;

    /// <summary>Total physical memory in bytes.</summary>
    public long TotalMemoryBytes { get; init; }

    /// <summary>Available memory in bytes.</summary>
    public long AvailableMemoryBytes { get; init; }

    /// <summary>Timestamp of this snapshot.</summary>
    public required DateTimeOffset Timestamp { get; init; }

    /// <summary>Additional hardware-specific metrics.</summary>
    public IReadOnlyDictionary<string, object> ExtendedMetrics { get; init; } =
        new Dictionary<string, object>();

    /// <summary>
    /// Creates a SystemState with typical defaults for testing.
    /// </summary>
    public static SystemState Create(
        double cpu = 20,
        double? gpu = null,
        double memory = 40,
        int battery = 80,
        PowerSource powerSource = PowerSource.AC,
        ThermalState thermal = ThermalState.Cool,
        TimeSpan? idleTime = null)
    {
        return new SystemState
        {
            CpuUsagePercent = cpu,
            GpuUsagePercent = gpu,
            MemoryPressurePercent = memory,
            BatteryPercent = battery,
            PowerSource = powerSource,
            ThermalState = thermal,
            IdleTime = idleTime ?? TimeSpan.Zero,
            Timestamp = DateTimeOffset.UtcNow,
            TotalMemoryBytes = 16L * 1024 * 1024 * 1024, // 16GB default
            AvailableMemoryBytes = 8L * 1024 * 1024 * 1024 // 8GB default
        };
    }

    /// <summary>
    /// Checks if the system is on battery power.
    /// </summary>
    public bool IsOnBattery => PowerSource == PowerSource.Battery;

    /// <summary>
    /// Checks if thermal state is at or above the given threshold.
    /// </summary>
    public bool IsThermalAtLeast(ThermalState threshold) =>
        (int)ThermalState >= (int)threshold;

    /// <summary>
    /// Checks if battery is at or below the given percentage.
    /// </summary>
    public bool IsBatteryAtOrBelow(int percent) => BatteryPercent <= percent;
}
