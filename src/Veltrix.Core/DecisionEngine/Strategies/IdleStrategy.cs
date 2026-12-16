namespace Veltrix.Core.DecisionEngine.Strategies;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;

/// <summary>
/// Strategy for idle/light usage.
/// </summary>
public sealed class IdleStrategy : IActivityStrategy
{
    public ActivityType ActivityType => ActivityType.Idle;

    public bool IsApplicable(ActivityContext context, SystemState state)
    {
        return context.Type == ActivityType.Idle;
    }

    public Task<OptimizationAction?> ProposeActionAsync(
        ActivityContext context,
        SystemState state,
        UserPreferences preferences,
        CancellationToken cancellationToken = default)
    {
        var prefs = preferences.GetForActivity(ActivityType.Idle);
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
