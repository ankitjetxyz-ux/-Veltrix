namespace Veltrix.Core.Models;

using System.Text.Json.Serialization;

/// <summary>
/// Base class for all optimization actions.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(SetPowerPolicyAction), "power")]
[JsonDerivedType(typeof(SetEnergySaverAction), "energy-saver")]
[JsonDerivedType(typeof(SetDisplayProfileAction), "display")]
[JsonDerivedType(typeof(SetBackgroundPolicyAction), "background")]
[JsonDerivedType(typeof(SetProcessPowerThrottlingAction), "throttling")]
[JsonDerivedType(typeof(CompositeAction), "composite")]
[JsonDerivedType(typeof(NoAction), "none")]
public abstract record OptimizationAction
{
    /// <summary>Unique identifier for this action type.</summary>
    public abstract string ActionType { get; }

    /// <summary>Human-readable description of what this action does.</summary>
    public abstract string Description { get; }

    /// <summary>Estimated impact of this action.</summary>
    public virtual ActionImpact Impact => ActionImpact.Moderate;

    /// <summary>Whether this action can be safely reversed.</summary>
    public virtual bool IsReversible => true;
}

public sealed record SetEnergySaverAction : OptimizationAction
{
    public required bool Enabled { get; init; }
    public override string ActionType => "SetEnergySaver";
    public override string Description => Enabled ? "Enable Windows Energy Saver" : "Disable Windows Energy Saver";
}

/// <summary>
/// Action to change the system power policy.
/// </summary>
public sealed record SetPowerPolicyAction : OptimizationAction
{
    public override string ActionType => "SetPowerPolicy";
    public override string Description => $"Switch to {Policy} power plan";

    public required PowerPolicy Policy { get; init; }

    /// <summary>Previous power policy for restoration.</summary>
    public PowerPolicy? PreviousPolicy { get; init; }

    public override ActionImpact Impact => Policy switch
    {
        PowerPolicy.HighPerformance => ActionImpact.High,
        PowerPolicy.UltimatePerformance => ActionImpact.VeryHigh,
        PowerPolicy.PowerSaver => ActionImpact.Moderate,
        _ => ActionImpact.Low
    };
}

/// <summary>
/// Action to change display brightness/profile.
/// </summary>
public sealed record SetDisplayProfileAction : OptimizationAction
{
    public override string ActionType => "SetDisplayProfile";
    public override string Description => $"Apply {Profile} display profile";

    public required DisplayProfile Profile { get; init; }

    /// <summary>Specific brightness percentage (0-100), if applicable.</summary>
    public int? BrightnessPercent { get; init; }

    /// <summary>Previous display settings for restoration.</summary>
    public DisplayProfile? PreviousProfile { get; init; }
    public int? PreviousBrightness { get; init; }

    public override ActionImpact Impact => ActionImpact.Low;
}

/// <summary>
/// Action to adjust background process throttling.
/// </summary>
public sealed record SetBackgroundPolicyAction : OptimizationAction
{
    public override string ActionType => "SetBackgroundPolicy";
    public override string Description => $"Set background policy to {Policy}";

    public required BackgroundPolicy Policy { get; init; }

    /// <summary>Specific process IDs to throttle/unthrottle.</summary>
    public IReadOnlyList<int> TargetProcessIds { get; init; } = Array.Empty<int>();

    /// <summary>Previous background policy for restoration.</summary>
    public BackgroundPolicy? PreviousPolicy { get; init; }

    public override ActionImpact Impact => Policy switch
    {
        BackgroundPolicy.Minimal => ActionImpact.Moderate,
        BackgroundPolicy.Reduce => ActionImpact.Low,
        _ => ActionImpact.Low
    };
}

/// <summary>
/// Action to enable/disable per-process power throttling.
/// </summary>
public sealed record SetProcessPowerThrottlingAction : OptimizationAction
{
    public override string ActionType => "SetProcessPowerThrottling";
    public override string Description => $"{(Enable ? "Enable" : "Disable")} power throttling for {ProcessCount} process(es)";

    public required bool Enable { get; init; }
    public required IReadOnlyList<int> ProcessIds { get; init; }
    public int ProcessCount => ProcessIds.Count;

    public override ActionImpact Impact => ActionImpact.Low;
}

/// <summary>
/// Composite action containing multiple sub-actions.
/// </summary>
public sealed record CompositeAction : OptimizationAction
{
    public override string ActionType => "Composite";
    public override string Description => $"Apply {Actions.Count} optimization(s)";

    public required IReadOnlyList<OptimizationAction> Actions { get; init; }

    public override ActionImpact Impact => Actions.Max(a => a.Impact);

    public override bool IsReversible => Actions.All(a => a.IsReversible);
}

/// <summary>
/// No action needed.
/// </summary>
public sealed record NoAction : OptimizationAction
{
    public override string ActionType => "NoAction";
    public override string Description => "No optimization needed";
    public required string Reason { get; init; }

    public override ActionImpact Impact => ActionImpact.None;
    public override bool IsReversible => true;
}

/// <summary>
/// Impact level of an optimization action.
/// </summary>
public enum ActionImpact
{
    None = 0,
    Low = 1,
    Moderate = 2,
    High = 3,
    VeryHigh = 4,
}
