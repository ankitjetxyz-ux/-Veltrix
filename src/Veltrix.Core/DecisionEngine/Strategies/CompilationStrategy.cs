namespace Veltrix.Core.DecisionEngine.Strategies;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;

/// <summary>
/// Strategy for compilation/build workloads.
/// </summary>
public sealed class CompilationStrategy : IActivityStrategy
{
    public ActivityType ActivityType => ActivityType.Compilation;

    public bool IsApplicable(ActivityContext context, SystemState state)
    {
        return context.Type == ActivityType.Compilation
            && context.Confidence >= 0.8
            && (context.Signals.Any(signal => signal.Source is "user_rule" or "active_compiler")
                || (state.CpuUsagePercent > 50 && context.Duration >= TimeSpan.FromMinutes(1)));
    }

    public Task<OptimizationAction?> ProposeActionAsync(
        ActivityContext context,
        SystemState state,
        UserPreferences preferences,
        CancellationToken cancellationToken = default)
    {
        var prefs = preferences.GetForActivity(ActivityType.Compilation);
        var actions = new List<OptimizationAction>();

        // High performance for compilation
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
