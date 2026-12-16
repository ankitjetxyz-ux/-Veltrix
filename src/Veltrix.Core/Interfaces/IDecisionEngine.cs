namespace Veltrix.Core.Interfaces;

using Veltrix.Core.Models;

/// <summary>
/// Core decision engine for optimization decisions.
/// </summary>
public interface IDecisionEngine
{
    /// <summary>Evaluates the current context and proposes an optimization action.</summary>
    Task<DecisionResult> EvaluateAsync(
        ActivityContext activityContext,
        SystemState systemState,
        UserPreferences preferences,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Strategy for a specific activity type.
/// </summary>
public interface IActivityStrategy
{
    /// <summary>The activity type this strategy handles.</summary>
    ActivityType ActivityType { get; }

    /// <summary>Proposes an optimization action for the given context.</summary>
    Task<OptimizationAction?> ProposeActionAsync(
        ActivityContext context,
        SystemState state,
        UserPreferences preferences,
        CancellationToken cancellationToken = default);

    /// <summary>Checks if this strategy is applicable to the current context.</summary>
    bool IsApplicable(ActivityContext context, SystemState state);
}

/// <summary>
/// Validates proposed actions against safety constraints.
/// </summary>
public interface IPolicyValidator
{
    /// <summary>Validates a proposed action.</summary>
    Task<ValidationResult> ValidateAsync(
        OptimizationAction action,
        SystemState state,
        UserPreferences preferences,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Result of policy validation.
/// </summary>
public sealed record ValidationResult
{
    public required bool IsValid { get; init; }
    public required IReadOnlyList<SafetyCheck> SafetyChecks { get; init; }
    public string? RejectionReason { get; init; }

    public static ValidationResult Valid(IReadOnlyList<SafetyCheck> checks) =>
        new() { IsValid = true, SafetyChecks = checks };

    public static ValidationResult Invalid(string reason, IReadOnlyList<SafetyCheck> checks) =>
        new() { IsValid = false, SafetyChecks = checks, RejectionReason = reason };
}