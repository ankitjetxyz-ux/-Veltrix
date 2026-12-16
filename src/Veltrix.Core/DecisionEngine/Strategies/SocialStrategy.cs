namespace Veltrix.Core.DecisionEngine.Strategies;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;

/// <summary>
/// Strategy for social media and short-form video activities.
/// </summary>
public sealed class SocialStrategy : IActivityStrategy
{
    public ActivityType ActivityType => ActivityType.Social;

    public bool IsApplicable(ActivityContext context, SystemState state)
    {
        return context.Type == ActivityType.Social && context.Confidence >= 0.6;
    }

    public Task<OptimizationAction?> ProposeActionAsync(
        ActivityContext context,
        SystemState state,
        UserPreferences preferences,
        CancellationToken cancellationToken = default)
    {
        var prefs = preferences.GetForActivity(ActivityType.Social);
        var actions = new List<OptimizationAction>();

        if (prefs.DisplayProfile != DisplayProfile.Neutral)
        {
            actions.Add(new SetDisplayProfileAction { Profile = prefs.DisplayProfile });
        }

        actions.Add(new SetPowerPolicyAction { Policy = prefs.PowerPolicy });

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
