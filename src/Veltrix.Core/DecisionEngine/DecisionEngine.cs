namespace Veltrix.Core.DecisionEngine;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Microsoft.Extensions.Logging;

/// <summary>
/// Core decision engine implementation.
/// </summary>
public sealed class DecisionEngine : IDecisionEngine
{
    private readonly IReadOnlyList<IActivityStrategy> _strategies;
    private readonly IPolicyValidator _validator;
    private readonly ILogger<DecisionEngine> _logger;

    public DecisionEngine(
        IEnumerable<IActivityStrategy> strategies,
        IPolicyValidator validator,
        ILogger<DecisionEngine> logger)
    {
        _strategies = strategies.OrderBy(s => s.ActivityType).ToList();
        _validator = validator;
        _logger = logger;
    }

    public async Task<DecisionResult> EvaluateAsync(
        ActivityContext activityContext,
        SystemState systemState,
        UserPreferences preferences,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var safetyChecks = new List<SafetyCheck>();

        try
        {
            // Check master automation toggle
            if (!preferences.AutomationEnabled)
            {
                safetyChecks.Add(SafetyCheck.Fail(
                    SafetyCheckCategory.UserOverride,
                    "Automation is disabled",
                    "Master automation toggle is off"));
                return DecisionResult.NoAction("Automation disabled", safetyChecks);
            }

            var manual = preferences.ManualPowerPolicy;
            OptimizationAction proposedAction;
            if (manual is PowerPolicy manualPolicy)
            {
                proposedAction = new SetPowerPolicyAction { Policy = manualPolicy };
            }
            else
            {
                if (!preferences.GetForActivity(activityContext.Type).Enabled)
                    return DecisionResult.NoAction($"Optimization disabled for {activityContext.Type}", safetyChecks);

                if (preferences.BlockedProcesses.Contains(activityContext.ForegroundProcessName))
                {
                    safetyChecks.Add(SafetyCheck.Fail(SafetyCheckCategory.BlockedProcess,
                        "Foreground process is excluded from automatic power changes"));
                    return DecisionResult.NoAction("Blocked process", safetyChecks);
                }

                var strategy = _strategies.FirstOrDefault(s =>
                    s.ActivityType == activityContext.Type && s.IsApplicable(activityContext, systemState));
                if (strategy is null)
                    return DecisionResult.NoAction("No applicable strategy for the current activity", safetyChecks);

                var proposal = await strategy.ProposeActionAsync(activityContext, systemState, preferences, cancellationToken);
                if (proposal is null)
                    return DecisionResult.NoAction("Strategy proposed no action", safetyChecks);
                proposedAction = activityContext.Type == ActivityType.Coding &&
                    preferences.GetForActivity(ActivityType.Coding).PowerPolicy is PowerPolicy.HighPerformance or PowerPolicy.UltimatePerformance
                        ? new SetPowerPolicyAction { Policy = PowerPolicy.Balanced }
                        : proposal;
            }

            var backgroundProtected = manual is null && preferences.ProtectBackgroundWorkloads &&
                activityContext.ConcurrentWorkloads.Count > 0;
            if (backgroundProtected)
            {
                var display = (proposedAction is CompositeAction composite
                    ? composite.Actions
                    : new[] { proposedAction }).OfType<SetDisplayProfileAction>().FirstOrDefault();

                if (display is null)
                    return DecisionResult.NoAction("Power change held to protect sustained background work.", safetyChecks);

                proposedAction = display;
            }

            var requestedPower = (proposedAction is CompositeAction plan ? plan.Actions : new[] { proposedAction })
                .OfType<SetPowerPolicyAction>().FirstOrDefault();
            if (requestedPower?.Policy is PowerPolicy.HighPerformance or PowerPolicy.UltimatePerformance)
            {
                safetyChecks.AddRange(EvaluateSafetyConstraints(systemState, preferences, requestedPower!.Policy));
                var failed = safetyChecks.FirstOrDefault(check => !check.Passed);
                if (failed is not null)
                    return DecisionResult.NoAction(failed.Description, safetyChecks);
            }

            // Validate proposed action
            var validation = await _validator.ValidateAsync(proposedAction, systemState, preferences, cancellationToken);
            if (!validation.IsValid && proposedAction is CompositeAction && requestedPower is not null)
            {
                proposedAction = requestedPower;
                validation = await _validator.ValidateAsync(proposedAction, systemState, preferences, cancellationToken);
            }

            safetyChecks.AddRange(validation.SafetyChecks);

            if (!validation.IsValid)
            {
                var validationReason = DecisionReason.Create(
                    "ValidationFailed",
                    new Dictionary<string, object> { ["rejection_reason"] = validation.RejectionReason ?? "Unknown" },
                    backgroundProtected ? "Power change held to protect sustained background work." : $"Action rejected: {validation.RejectionReason}");
                return DecisionResult.WithAction(
                    new NoAction { Reason = validation.RejectionReason ?? "Validation failed" },
                    validationReason,
                    safetyChecks);
            }

            // Build decision reason
            var reason = DecisionReason.Create(
                manual.HasValue ? "ManualPowerPolicy" : activityContext.Type.ToString(),
                new Dictionary<string, object>
                {
                    ["activity"] = activityContext.Type.ToString(),
                    ["confidence"] = activityContext.Confidence,
                    ["cpu"] = systemState.CpuUsagePercent,
                    ["battery"] = systemState.BatteryPercent,
                    ["thermal"] = systemState.ThermalState.ToString(),
                    ["power_source"] = systemState.PowerSource.ToString()
                },
                backgroundProtected ? "Power change held to protect sustained background work. Display proposal only."
                    : manual.HasValue ? $"Manual selection: {proposedAction.Description}"
                    : $"Proposed for {activityContext.Type}: {proposedAction.Description}");

            stopwatch.Stop();
            return DecisionResult.WithAction(proposedAction, reason, safetyChecks)
                with { EvaluationDuration = stopwatch.Elapsed };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during decision evaluation");
            stopwatch.Stop();
            safetyChecks.Add(SafetyCheck.Fail(
                SafetyCheckCategory.RateLimiting,
                "Decision engine error",
                ex.Message));
            return DecisionResult.NoAction($"Decision error: {ex.Message}", safetyChecks)
                with { EvaluationDuration = stopwatch.Elapsed };
        }
    }

    private IEnumerable<SafetyCheck> EvaluateSafetyConstraints(SystemState state, UserPreferences prefs, PowerPolicy policy)
    {
        // Battery check
        if (state.IsOnBattery && state.IsBatteryAtOrBelow(prefs.MinBatteryForPerformance))
        {
            yield return SafetyCheck.Fail(
                SafetyCheckCategory.BatteryLevel,
                $"Battery at {state.BatteryPercent}%, below minimum {prefs.MinBatteryForPerformance}% for performance policies",
                $"Battery: {state.BatteryPercent}%, Threshold: {prefs.MinBatteryForPerformance}%");
        }
        else
        {
            yield return SafetyCheck.Pass(
                SafetyCheckCategory.BatteryLevel,
                state.BatteryPercent < 0 ? "Battery level unavailable" : $"Battery level: {state.BatteryPercent}%");
        }

        // Thermal check
        if (state.ThermalState is ThermalState.Hot or ThermalState.Critical || (int)state.ThermalState > (int)prefs.MaxThermalForPerformance)
        {
            yield return SafetyCheck.Fail(
                SafetyCheckCategory.ThermalState,
                $"Thermal state is {state.ThermalState}, performance policies blocked",
                $"Thermal: {state.ThermalState}, Max allowed: {prefs.MaxThermalForPerformance}");
        }
        else
        {
            yield return SafetyCheck.Pass(
                SafetyCheckCategory.ThermalState,
                $"Reported thermal state: {state.ThermalState}");
        }

        // Performance power schemes require a verified AC source.
        if (state.PowerSource == PowerSource.Unknown ||
            (state.IsOnBattery && (policy == PowerPolicy.UltimatePerformance || !prefs.AllowHighPerformanceOnBattery)))
        {
            yield return SafetyCheck.Fail(
                SafetyCheckCategory.PowerSource,
                state.PowerSource == PowerSource.Unknown ? "Power source unavailable" : "Veltrix policy blocks this performance level on battery",
                $"Power source: {state.PowerSource}");
        }
        else
        {
            yield return SafetyCheck.Pass(
                SafetyCheckCategory.PowerSource,
                $"Power source allowed: {state.PowerSource}");
        }
    }
}
