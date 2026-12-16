namespace Veltrix.Core.Models;

/// <summary>
/// Context information about the current user activity.
/// </summary>
public sealed record ActivityContext
{
    /// <summary>The classified activity type.</summary>
    public required ActivityType Type { get; init; }

    /// <summary>Confidence level of the classification (0.0 to 1.0).</summary>
    public required double Confidence { get; init; }

    /// <summary>Name of the foreground application process.</summary>
    public required string ForegroundProcessName { get; init; }

    /// <summary>Title of the foreground window (if collected).</summary>
    public string? ForegroundWindowTitle { get; init; }

    /// <summary>Full path to the foreground process executable.</summary>
    public required string ForegroundProcessPath { get; init; }

    /// <summary>Command line of the foreground process (if collected).</summary>
    public string? ForegroundCommandLine { get; init; }

    /// <summary>Process ID of the foreground application.</summary>
    public required int ForegroundProcessId { get; init; }

    /// <summary>How long this activity has been sustained.</summary>
    public required TimeSpan Duration { get; init; }

    /// <summary>Timestamp when this activity was first detected.</summary>
    public required DateTimeOffset DetectedAt { get; init; }

    public IReadOnlyList<ConcurrentWorkload> ConcurrentWorkloads { get; init; } = Array.Empty<ConcurrentWorkload>();

    /// <summary>Previous activity type (for transition detection).</summary>
    public ActivityType PreviousType { get; init; } = ActivityType.Unknown;

    /// <summary>Additional metadata for classification (extensible).</summary>
    public IReadOnlyDictionary<string, object> Metadata { get; init; } =
        new Dictionary<string, object>();

    /// <summary>Signals that contributed to this classification.</summary>
    public IReadOnlyList<ClassificationSignal> Signals { get; init; } =
        Array.Empty<ClassificationSignal>();

    /// <summary>
    /// Creates an ActivityContext for reading activities.
    /// </summary>
    public static ActivityContext ForReading(
        string processName,
        string processPath,
        int processId,
        TimeSpan duration,
        string? windowTitle = null,
        double confidence = 0.9)
    {
        return new ActivityContext
        {
            Type = ActivityType.Reading,
            Confidence = confidence,
            ForegroundProcessName = processName,
            ForegroundProcessPath = processPath,
            ForegroundProcessId = processId,
            ForegroundWindowTitle = windowTitle,
            Duration = duration,
            DetectedAt = DateTimeOffset.UtcNow,
            Signals = [new ClassificationSignal("window_title", "pdf_or_ereader", 0.8)]
        };
    }

    /// <summary>
    /// Creates an ActivityContext for video playback.
    /// </summary>
    public static ActivityContext ForVideo(
        string processName,
        string processPath,
        int processId,
        TimeSpan duration,
        string? windowTitle = null,
        double confidence = 0.85)
    {
        return new ActivityContext
        {
            Type = ActivityType.Video,
            Confidence = confidence,
            ForegroundProcessName = processName,
            ForegroundProcessPath = processPath,
            ForegroundProcessId = processId,
            ForegroundWindowTitle = windowTitle,
            Duration = duration,
            DetectedAt = DateTimeOffset.UtcNow,
            Signals = [new ClassificationSignal("process_name", "media_player", 0.7)]
        };
    }

    /// <summary>
    /// Creates an ActivityContext for coding/editing.
    /// </summary>
    public static ActivityContext ForCoding(
        string processName,
        string processPath,
        int processId,
        TimeSpan duration,
        string? windowTitle = null,
        double confidence = 0.8)
    {
        return new ActivityContext
        {
            Type = ActivityType.Coding,
            Confidence = confidence,
            ForegroundProcessName = processName,
            ForegroundProcessPath = processPath,
            ForegroundProcessId = processId,
            ForegroundWindowTitle = windowTitle,
            Duration = duration,
            DetectedAt = DateTimeOffset.UtcNow,
            Signals = [new ClassificationSignal("process_name", "ide_or_editor", 0.7)]
        };
    }

    /// <summary>
    /// Creates an ActivityContext for compilation/build workloads.
    /// </summary>
    public static ActivityContext ForCompilation(
        string processName,
        string processPath,
        int processId,
        TimeSpan duration,
        double cpuUsage,
        double confidence = 0.9)
    {
        return new ActivityContext
        {
            Type = ActivityType.Compilation,
            Confidence = confidence,
            ForegroundProcessName = processName,
            ForegroundProcessPath = processPath,
            ForegroundProcessId = processId,
            Duration = duration,
            DetectedAt = DateTimeOffset.UtcNow,
            Signals = [
                new ClassificationSignal("process_name", "build_tool", 0.6),
                new ClassificationSignal("cpu_pattern", "sustained_high", 0.9)
            ],
            Metadata = new Dictionary<string, object> { ["cpu_usage"] = cpuUsage }
        };
    }

    /// <summary>
    /// Creates an ActivityContext for AI inference workloads.
    /// </summary>
    public static ActivityContext ForAiInference(
        string processName,
        string processPath,
        int processId,
        TimeSpan duration,
        double gpuUsage,
        double confidence = 0.85)
    {
        return new ActivityContext
        {
            Type = ActivityType.AiInference,
            Confidence = confidence,
            ForegroundProcessName = processName,
            ForegroundProcessPath = processPath,
            ForegroundProcessId = processId,
            Duration = duration,
            DetectedAt = DateTimeOffset.UtcNow,
            Signals = [
                new ClassificationSignal("process_name", "ml_framework", 0.6),
                new ClassificationSignal("gpu_pattern", "sustained_compute", 0.8)
            ],
            Metadata = new Dictionary<string, object> { ["gpu_usage"] = gpuUsage }
        };
    }

    /// <summary>
    /// Creates an ActivityContext for gaming.
    /// </summary>
    public static ActivityContext ForGaming(
        string processName,
        string processPath,
        int processId,
        TimeSpan duration,
        string? windowTitle = null,
        double confidence = 0.9)
    {
        return new ActivityContext
        {
            Type = ActivityType.Gaming,
            Confidence = confidence,
            ForegroundProcessName = processName,
            ForegroundProcessPath = processPath,
            ForegroundProcessId = processId,
            ForegroundWindowTitle = windowTitle,
            Duration = duration,
            DetectedAt = DateTimeOffset.UtcNow,
            Signals = [new ClassificationSignal("process_name", "game", 0.8)]
        };
    }

    /// <summary>
    /// Creates an ActivityContext for idle state.
    /// </summary>
    public static ActivityContext ForIdle(TimeSpan duration)
    {
        return new ActivityContext
        {
            Type = ActivityType.Idle,
            Confidence = 0.95,
            ForegroundProcessName = "System",
            ForegroundProcessPath = "",
            ForegroundProcessId = 0,
            Duration = duration,
            DetectedAt = DateTimeOffset.UtcNow,
            Signals = [new ClassificationSignal("input_idle", "true", 0.9)]
        };
    }
}

/// <summary>
/// A signal that contributed to activity classification.
/// </summary>
public sealed record ClassificationSignal(
    string Source,
    string Value,
    double Weight
);

public sealed record ConcurrentWorkload(int ProcessId, string ProcessName, double LogicalCoreUsagePercent);
