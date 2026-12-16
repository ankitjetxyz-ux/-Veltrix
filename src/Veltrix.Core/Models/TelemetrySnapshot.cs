namespace Veltrix.Core.Models;

using System.Text.Json;

/// <summary>
/// Telemetry snapshot for historical analysis.
/// </summary>
public sealed record TelemetrySnapshot
{
    /// <summary>Unique identifier.</summary>
    public long Id { get; init; }

    /// <summary>When the snapshot was taken.</summary>
    public required DateTimeOffset Timestamp { get; init; }

    /// <summary>CPU usage percentage.</summary>
    public double CpuUsagePercent { get; init; }

    /// <summary>GPU usage percentage (if available).</summary>
    public double? GpuUsagePercent { get; init; }

    /// <summary>Memory pressure percentage.</summary>
    public double MemoryPressurePercent { get; init; }

    /// <summary>Battery percentage.</summary>
    public int BatteryPercent { get; init; }

    /// <summary>Power source.</summary>
    public PowerSource PowerSource { get; init; }

    /// <summary>Thermal state.</summary>
    public ThermalState ThermalState { get; init; }

    /// <summary>Foreground application process name.</summary>
    public string ForegroundApp { get; init; } = "";

    /// <summary>Activity type at snapshot time.</summary>
    public ActivityType ActivityType { get; init; } = ActivityType.Unknown;

    /// <summary>Whether automation was enabled.</summary>
    public bool AutomationEnabled { get; init; }

    /// <summary>Extended metrics (JSON).</summary>
    public string? ExtendedMetricsJson { get; init; }

    public double? ReadMetric(string name)
    {
        if (ExtendedMetricsJson is null) return null;
        try
        {
            using var data = JsonDocument.Parse(ExtendedMetricsJson);
            return data.RootElement.ValueKind == JsonValueKind.Object &&
                data.RootElement.TryGetProperty(name, out var metric) &&
                metric.ValueKind == JsonValueKind.Number && metric.TryGetDouble(out var value) && double.IsFinite(value)
                ? value : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Creates a snapshot from a SystemState.
    /// </summary>
    public static TelemetrySnapshot FromSystemState(
        SystemState state,
        string foregroundApp,
        ActivityType activityType,
        bool automationEnabled)
    {
        var extended = new Dictionary<string, object>(state.ExtendedMetrics);
        if (state.DiskBytesPerSecond is >= 0 and < double.PositiveInfinity)
            extended[nameof(SystemState.DiskBytesPerSecond)] = state.DiskBytesPerSecond.Value;
        if (state.NetworkBytesPerSecond is >= 0 and < double.PositiveInfinity)
            extended[nameof(SystemState.NetworkBytesPerSecond)] = state.NetworkBytesPerSecond.Value;
        return new TelemetrySnapshot
        {
            Timestamp = state.Timestamp,
            CpuUsagePercent = state.CpuUsagePercent,
            GpuUsagePercent = state.GpuUsagePercent,
            MemoryPressurePercent = state.MemoryPressurePercent,
            BatteryPercent = state.BatteryPercent,
            PowerSource = state.PowerSource,
            ThermalState = state.ThermalState,
            ForegroundApp = foregroundApp,
            ActivityType = activityType,
            AutomationEnabled = automationEnabled,
            ExtendedMetricsJson = extended.Count > 0
                ? JsonSerializer.Serialize(extended)
                : null
        };
    }
}