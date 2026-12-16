namespace Veltrix.Core.Models;

/// <summary>
/// Result of a decision engine evaluation.
/// </summary>
public sealed record DecisionResult
{
    /// <summary>Whether any action should be taken.</summary>
    public required bool ShouldAct { get; init; }

    /// <summary>The proposed optimization action, if any.</summary>
    public OptimizationAction? Action { get; init; }

    /// <summary>Reasoning behind this decision.</summary>
    public required DecisionReason Reason { get; init; }

    /// <summary>Safety checks that were evaluated.</summary>
    public required IReadOnlyList<SafetyCheck> SafetyChecks { get; init; }

    /// <summary>Timestamp of the decision.</summary>
    public required DateTimeOffset Timestamp { get; init; }

    /// <summary>Duration of the decision evaluation.</summary>
    public TimeSpan EvaluationDuration { get; init; }

    /// <summary>
    /// Creates a result indicating no action should be taken.
    /// </summary>
    public static DecisionResult NoAction(string reason, IReadOnlyList<SafetyCheck> safetyChecks) =>
        new()
        {
            ShouldAct = false,
            Action = new NoAction { Reason = reason },
            Reason = DecisionReason.Create(
                "NoAction",
                new Dictionary<string, object> { ["reason"] = reason },
                reason),
            SafetyChecks = safetyChecks,
            Timestamp = DateTimeOffset.UtcNow
        };

    /// <summary>
    /// Creates a result with an action to execute.
    /// </summary>
    public static DecisionResult WithAction(
        OptimizationAction action,
        DecisionReason reason,
        IReadOnlyList<SafetyCheck> safetyChecks) =>
        new()
        {
            ShouldAct = action is not Veltrix.Core.Models.NoAction,
            Action = action,
            Reason = reason,
            SafetyChecks = safetyChecks,
            Timestamp = DateTimeOffset.UtcNow
        };
}

/// <summary>
/// Explanation of why a decision was made.
/// </summary>
public sealed record DecisionReason
{
    /// <summary>Primary factor that drove this decision.</summary>
    public required string PrimaryFactor { get; init; }

    /// <summary>All contributing factors with their values.</summary>
    public required IReadOnlyDictionary<string, object> ContributingFactors { get; init; }

    /// <summary>Human-readable explanation suitable for UI display.</summary>
    public required string HumanReadableExplanation { get; init; }

    /// <summary>
    /// Creates a decision reason.
    /// </summary>
    public static DecisionReason Create(
        string primaryFactor,
        IReadOnlyDictionary<string, object> factors,
        string explanation)
    {
        return new DecisionReason
        {
            PrimaryFactor = primaryFactor,
            ContributingFactors = factors,
            HumanReadableExplanation = explanation
        };
    }
}

/// <summary>
/// Result of a safety check evaluation.
/// </summary>
public sealed record SafetyCheck
{
    /// <summary>Category of this safety check.</summary>
    public required SafetyCheckCategory Category { get; init; }

    /// <summary>Whether the check passed.</summary>
    public required bool Passed { get; init; }

    /// <summary>Human-readable description of the check.</summary>
    public required string Description { get; init; }

    /// <summary>Details about the check result.</summary>
    public string? Details { get; init; }

    /// <summary>
    /// Creates a passed safety check.
    /// </summary>
    public static SafetyCheck Pass(SafetyCheckCategory category, string description, string? details = null) =>
        new() { Category = category, Passed = true, Description = description, Details = details };

    /// <summary>
    /// Creates a failed safety check.
    /// </summary>
    public static SafetyCheck Fail(SafetyCheckCategory category, string description, string? details = null) =>
        new() { Category = category, Passed = false, Description = description, Details = details };
}
