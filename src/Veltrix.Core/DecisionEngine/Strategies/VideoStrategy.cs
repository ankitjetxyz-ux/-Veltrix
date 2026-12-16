namespace Veltrix.Core.DecisionEngine.Strategies;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;

/// <summary>
/// Strategy for video playback activities.
/// </summary>
public sealed class VideoStrategy : IActivityStrategy
{
    public ActivityType ActivityType => ActivityType.Video;

    public bool IsApplicable(ActivityContext context, SystemState state)
    {
        return context.Type == ActivityType.Video && context.Confidence >= 0.7;
    }

    public Task<OptimizationAction?> ProposeActionAsync(
        ActivityContext context,
        SystemState state,
        UserPreferences preferences,
        CancellationToken cancellationToken = default)
    {
        var prefs = preferences.GetForActivity(ActivityType.Video);
        var actions = new List<OptimizationAction>();

        // Display profile - neutral for video
        if (prefs.DisplayProfile != DisplayProfile.Neutral)
        {
            actions.Add(new SetDisplayProfileAction { Profile = prefs.DisplayProfile });
        }

        actions.Add(new SetPowerPolicyAction { Policy = prefs.PowerPolicy });

        return Task.FromResult<OptimizationAction?>(actions.Count == 1 ? actions[0] : new CompositeAction { Actions = actions });
    }
}
