namespace Veltrix.Core.DecisionEngine.Strategies;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;

/// <summary>
/// Strategy for AI/ML inference workloads.
/// </summary>
public sealed class AiInferenceStrategy : IActivityStrategy
{
    public ActivityType ActivityType => ActivityType.AiInference;

    public bool IsApplicable(ActivityContext context, SystemState state)
    {
        return context.Type == ActivityType.AiInference
            && context.Confidence >= 0.7
            && (context.Signals.Any(signal => signal.Source == "user_rule")
                || state.GpuUsagePercent.GetValueOrDefault() > 30 || state.CpuUsagePercent > 50);
    }

    public Task<OptimizationAction?> ProposeActionAsync(
        ActivityContext context,
        SystemState state,
        UserPreferences preferences,
        CancellationToken cancellationToken = default)
    {
        var prefs = preferences.GetForActivity(ActivityType.AiInference);
        var actions = new List<OptimizationAction>();

        actions.Add(new SetPowerPolicyAction { Policy = prefs.PowerPolicy });

        if (prefs.DisplayProfile != DisplayProfile.Neutral)
        {
            actions.Add(new SetDisplayProfileAction { Profile = prefs.DisplayProfile });
        }

        if (prefs.BackgroundPolicy != BackgroundPolicy.Normal)
        {
            actions.Add(new SetBackgroundPolicyAction { Policy = prefs.BackgroundPolicy });
        }

        var result = actions.Count switch
        {
            0 => null,
            1 => actions[0],
            _ => new CompositeAction { Actions = actions }
        };

        return Task.FromResult(result);
    }
}
