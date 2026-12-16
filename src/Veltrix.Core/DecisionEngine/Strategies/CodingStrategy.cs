namespace Veltrix.Core.DecisionEngine.Strategies;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;

/// <summary>
/// Strategy for coding/editing activities.
/// </summary>
public sealed class CodingStrategy : IActivityStrategy
{
    public ActivityType ActivityType => ActivityType.Coding;

    public bool IsApplicable(ActivityContext context, SystemState state)
    {
        return context.Type == ActivityType.Coding && context.Confidence >= 0.7;
    }

    public Task<OptimizationAction?> ProposeActionAsync(
        ActivityContext context,
        SystemState state,
        UserPreferences preferences,
        CancellationToken cancellationToken = default)
    {
        var prefs = preferences.GetForActivity(ActivityType.Coding);
        var actions = new List<OptimizationAction>();

        if (prefs.DisplayProfile != DisplayProfile.Neutral)
        {
            actions.Add(new SetDisplayProfileAction { Profile = prefs.DisplayProfile });
        }

        actions.Add(new SetPowerPolicyAction { Policy = prefs.PowerPolicy });

        var result = actions.Count switch
        {
            0 => null,
            1 => actions[0],
            _ => new CompositeAction { Actions = actions }
        };

        return Task.FromResult(result);
    }
}
