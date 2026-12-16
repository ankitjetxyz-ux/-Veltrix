namespace Veltrix.Core.Models;

/// <summary>
/// Audit log entry for a decision and its outcome.
/// </summary>
public sealed record AuditEntry
{
    /// <summary>Unique identifier for this audit entry.</summary>
    public long Id { get; init; }

    /// <summary>When the decision was made.</summary>
    public required DateTimeOffset Timestamp { get; init; }

    /// <summary>The activity type that triggered the decision.</summary>
    public required ActivityType ActivityType { get; init; }

    /// <summary>Confidence of the activity classification.</summary>
    public double ActivityConfidence { get; init; }

    /// <summary>Foreground process name at decision time.</summary>
    public required string ForegroundProcess { get; init; }

    /// <summary>The reason for the decision.</summary>
    public required DecisionReason Reason { get; init; }

    /// <summary>The action that was proposed.</summary>
    public required OptimizationAction ProposedAction { get; init; }

    /// <summary>Whether the action was actually applied.</summary>
    public bool Applied { get; init; }

    /// <summary>Result of applying the action (if applied).</summary>
    public CapabilityResult? ApplyResult { get; init; }

    /// <summary>Safety checks that were evaluated.</summary>
    public required IReadOnlyList<SafetyCheck> SafetyChecks { get; init; }

    /// <summary>Data needed to restore previous state (JSON serialized).</summary>
    public string? RestoreData { get; init; }

    /// <summary>Duration of the decision evaluation in milliseconds.</summary>
    public long EvaluationDurationMs { get; init; }

    /// <summary>Duration of the action application in milliseconds.</summary>
    public long ApplyDurationMs { get; init; }

    /// <summary>System state at decision time (JSON serialized, optional).</summary>
    public string? SystemStateSnapshot { get; init; }

    /// <summary>Error message if application failed.</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>
    /// Creates an audit entry for a decision that was not applied.
    /// </summary>
    public static AuditEntry ForSkipped(
        ActivityContext context,
        SystemState state,
        DecisionResult decision)
    {
        return new AuditEntry
        {
            Timestamp = decision.Timestamp,
            ActivityType = context.Type,
            ActivityConfidence = context.Confidence,
            ForegroundProcess = context.ForegroundProcessName,
            Reason = decision.Reason,
            ProposedAction = decision.Action ?? new NoAction { Reason = "Unknown" },
            Applied = false,
            SafetyChecks = decision.SafetyChecks,
            EvaluationDurationMs = (long)decision.EvaluationDuration.TotalMilliseconds,
            SystemStateSnapshot = SerializeState(state)
        };
    }

    /// <summary>
    /// Creates an audit entry for a decision that was applied.
    /// </summary>
    public static AuditEntry ForApplied(
        ActivityContext context,
        SystemState state,
        DecisionResult decision,
        CapabilityResult result,
        TimeSpan applyDuration,
        string? restoreData = null,
        string? error = null)
    {
        return new AuditEntry
        {
            Timestamp = decision.Timestamp,
            ActivityType = context.Type,
            ActivityConfidence = context.Confidence,
            ForegroundProcess = context.ForegroundProcessName,
            Reason = decision.Reason,
            ProposedAction = decision.Action ?? new NoAction { Reason = "Unknown" },
            Applied = true,
            ApplyResult = result,
            SafetyChecks = decision.SafetyChecks,
            EvaluationDurationMs = (long)decision.EvaluationDuration.TotalMilliseconds,
            ApplyDurationMs = (long)applyDuration.TotalMilliseconds,
            RestoreData = restoreData,
            ErrorMessage = error,
            SystemStateSnapshot = SerializeState(state)
        };
    }

    private static string SerializeState(SystemState state)
    {
        return System.Text.Json.JsonSerializer.Serialize(state, new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = false,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
        });
    }
}