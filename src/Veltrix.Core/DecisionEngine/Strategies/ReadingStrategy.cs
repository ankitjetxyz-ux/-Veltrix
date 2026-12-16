namespace Veltrix.Core.DecisionEngine.Strategies;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;

/// <summary>
/// Strategy for reading activities (PDFs, documentation, e-books).
/// </summary>
public sealed class ReadingStrategy : IActivityStrategy
{
    public ActivityType ActivityType => ActivityType.Reading;

    public bool IsApplicable(ActivityContext context, SystemState state)
    {
        return context.Type == ActivityType.Reading && context.Confidence >= 0.7;
    }

    public Task<OptimizationAction?> ProposeActionAsync(
        ActivityContext context,
        SystemState state,
        UserPreferences preferences,
        CancellationToken cancellationToken = default)
    {
        var prefs = preferences.GetForActivity(ActivityType.Reading);
        var actions = new List<OptimizationAction>();

        // Display profile
        if (prefs.DisplayProfile != DisplayProfile.Neutral)
        {
            actions.Add(new SetDisplayProfileAction
            {
                Profile = prefs.DisplayProfile
            });
        }

        actions.Add(new SetPowerPolicyAction { Policy = prefs.PowerPolicy });

        // Background policy
        if (prefs.BackgroundPolicy != BackgroundPolicy.Normal)
        {
            actions.Add(new SetBackgroundPolicyAction
            {
                Policy = prefs.BackgroundPolicy
            });
        }

        return Task.FromResult<OptimizationAction?>(actions.Count == 1 ? actions[0] : new CompositeAction { Actions = actions });
    }
}
