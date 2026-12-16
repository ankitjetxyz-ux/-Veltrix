namespace Veltrix.Core.DecisionEngine.Strategies;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;

public sealed class DesktopStrategy(ActivityType activityType = ActivityType.Desktop) : IActivityStrategy
{
    public ActivityType ActivityType => activityType;

    public bool IsApplicable(ActivityContext context, SystemState state) =>
        context.Type == activityType;

    public Task<OptimizationAction?> ProposeActionAsync(
        ActivityContext context, SystemState state, UserPreferences preferences, CancellationToken cancellationToken = default) =>
        Task.FromResult<OptimizationAction?>(new SetPowerPolicyAction
        {
            Policy = preferences.GetForActivity(activityType).PowerPolicy
        });
}
