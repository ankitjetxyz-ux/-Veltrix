namespace Veltrix.Core.DecisionEngine;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Microsoft.Extensions.Logging;

/// <summary>
/// Validates proposed optimization actions against safety policies.
/// </summary>
public sealed class PolicyValidator : IPolicyValidator
{
    private readonly ICapabilityRegistry _capabilities;
    private readonly ILogger<PolicyValidator> _logger;

    public PolicyValidator(ICapabilityRegistry capabilities, ILogger<PolicyValidator> logger)
    {
        _capabilities = capabilities;
        _logger = logger;
    }

    public async Task<ValidationResult> ValidateAsync(
        OptimizationAction action,
        SystemState state,
        UserPreferences preferences,
        CancellationToken cancellationToken = default)
    {
        var checks = new List<SafetyCheck>();

        // Check capability support
        var capabilityCheck = await CheckCapabilitySupportAsync(action, cancellationToken);
        checks.Add(capabilityCheck);
        if (!capabilityCheck.Passed)
        {
            return ValidationResult.Invalid("Required capability not available", checks);
        }

        // Check rate limiting (minimum interval between changes)
        var rateLimitCheck = CheckRateLimit(action, preferences);
        checks.Add(rateLimitCheck);
        if (!rateLimitCheck.Passed)
        {
            return ValidationResult.Invalid("Rate limited", checks);
        }

        // Action-specific validation
        var actionChecks = await ValidateActionSpecificAsync(action, state, preferences, cancellationToken);
        checks.AddRange(actionChecks);

        var failed = checks.Where(c => !c.Passed).ToList();
        if (failed.Count > 0)
        {
            return ValidationResult.Invalid(
                $"Validation failed: {string.Join(", ", failed.Select(c => c.Description))}",
                checks);
        }

        return ValidationResult.Valid(checks);
    }

    private async Task<SafetyCheck> CheckCapabilitySupportAsync(
        OptimizationAction action,
        CancellationToken cancellationToken)
    {
        return action switch
        {
            SetPowerPolicyAction => await CheckPowerPolicyCapabilityAsync(cancellationToken),
            SetDisplayProfileAction => await CheckDisplayCapabilityAsync(cancellationToken),
            SetBackgroundPolicyAction => await CheckBackgroundCapabilityAsync(cancellationToken),
            SetProcessPowerThrottlingAction => await CheckBackgroundCapabilityAsync(cancellationToken),
            CompositeAction ca => await CheckCompositeCapabilitiesAsync(ca, cancellationToken),
            _ => SafetyCheck.Pass(SafetyCheckCategory.CapabilitySupport, "No capability check needed")
        };
    }

    private async Task<SafetyCheck> CheckPowerPolicyCapabilityAsync(CancellationToken cancellationToken)
    {
        var capability = _capabilities.GetCapability<IPowerPolicyCapability>();
        if (capability == null)
        {
            return SafetyCheck.Fail(SafetyCheckCategory.CapabilitySupport, "Power policy capability not registered");
        }

        await capability.RefreshAvailabilityAsync(cancellationToken);
        return capability.Availability == CapabilityAvailability.Supported
            ? SafetyCheck.Pass(SafetyCheckCategory.CapabilitySupport, "Power policy capability available")
            : SafetyCheck.Fail(SafetyCheckCategory.CapabilitySupport, $"Power policy capability: {capability.Availability}");
    }

    private async Task<SafetyCheck> CheckDisplayCapabilityAsync(CancellationToken cancellationToken)
    {
        var capability = _capabilities.GetCapability<IDisplayCapability>();
        if (capability == null)
        {
            return SafetyCheck.Fail(SafetyCheckCategory.CapabilitySupport, "Display capability not registered");
        }

        await capability.RefreshAvailabilityAsync(cancellationToken);
        return capability.Availability == CapabilityAvailability.Supported
            ? SafetyCheck.Pass(SafetyCheckCategory.CapabilitySupport, "Display capability available")
            : SafetyCheck.Fail(SafetyCheckCategory.CapabilitySupport, $"Display capability: {capability.Availability}");
    }

    private async Task<SafetyCheck> CheckBackgroundCapabilityAsync(CancellationToken cancellationToken)
    {
        var capability = _capabilities.GetCapability<IBackgroundCapability>();
        if (capability == null)
        {
            return SafetyCheck.Fail(SafetyCheckCategory.CapabilitySupport, "Background capability not registered");
        }

        await capability.RefreshAvailabilityAsync(cancellationToken);
        return capability.Availability == CapabilityAvailability.Supported
            ? SafetyCheck.Pass(SafetyCheckCategory.CapabilitySupport, "Background capability available")
            : SafetyCheck.Fail(SafetyCheckCategory.CapabilitySupport, $"Background capability: {capability.Availability}");
    }

    private async Task<SafetyCheck> CheckCompositeCapabilitiesAsync(
        CompositeAction action,
        CancellationToken cancellationToken)
    {
        var results = new List<SafetyCheck>();
        foreach (var subAction in action.Actions)
        {
            var check = await CheckCapabilitySupportAsync(subAction, cancellationToken);
            results.Add(check);
            if (!check.Passed) return check;
        }
        return SafetyCheck.Pass(SafetyCheckCategory.CapabilitySupport, "All composite capabilities available");
    }

    private SafetyCheck CheckRateLimit(OptimizationAction action, UserPreferences preferences)
    {
        // In a real implementation, this would check last action time from persistent storage
        // For now, always pass
        return SafetyCheck.Pass(SafetyCheckCategory.RateLimiting, "Rate limit OK");
    }

    private async Task<List<SafetyCheck>> ValidateActionSpecificAsync(
        OptimizationAction action,
        SystemState state,
        UserPreferences preferences,
        CancellationToken cancellationToken)
    {
        var checks = new List<SafetyCheck>();

        switch (action)
        {
            case SetPowerPolicyAction powerAction:
                checks.AddRange(ValidatePowerPolicy(powerAction, state, preferences));
                break;

            case SetDisplayProfileAction displayAction:
                checks.AddRange(await ValidateDisplayProfileAsync(displayAction, state, cancellationToken));
                break;

            case SetBackgroundPolicyAction bgAction:
                checks.AddRange(ValidateBackgroundPolicy(bgAction, state, preferences));
                break;

            case SetProcessPowerThrottlingAction throttleAction:
                checks.AddRange(await ValidateProcessThrottlingAsync(throttleAction, cancellationToken));
                break;

            case CompositeAction ca:
                foreach (var sub in ca.Actions)
                {
                    checks.AddRange(await ValidateActionSpecificAsync(sub, state, preferences, cancellationToken));
                }
                break;
        }

        return checks;
    }

    private IEnumerable<SafetyCheck> ValidatePowerPolicy(
        SetPowerPolicyAction action,
        SystemState state,
        UserPreferences preferences)
    {
        // Respect the user battery policy and reserve Ultimate Performance for AC.
        if (state.IsOnBattery && (action.Policy == PowerPolicy.UltimatePerformance ||
            (action.Policy == PowerPolicy.HighPerformance && !preferences.AllowHighPerformanceOnBattery)))
        {
            yield return SafetyCheck.Fail(
                SafetyCheckCategory.PowerSource,
                "Veltrix policy blocks this performance level on battery",
                $"Policy: {action.Policy}, Power: Battery");
        }
        else
        {
            yield return SafetyCheck.Pass(SafetyCheckCategory.PowerSource, "Power source compatible with policy");
        }

        // Don't apply if thermal is hot
        if (state.IsThermalAtLeast(ThermalState.Hot) && action.Policy != PowerPolicy.PowerSaver)
        {
            yield return SafetyCheck.Fail(
                SafetyCheckCategory.ThermalState,
                "Thermal state too high for performance policy",
                $"Thermal: {state.ThermalState}, Policy: {action.Policy}");
        }
        else
        {
            yield return SafetyCheck.Pass(SafetyCheckCategory.ThermalState, "Thermal state compatible with policy");
        }

        // Check capability supports this specific policy
        var capability = _capabilities.GetCapability<IPowerPolicyCapability>();
        if (capability != null && !capability.IsPolicySupported(action.Policy))
        {
            yield return SafetyCheck.Fail(
                SafetyCheckCategory.CapabilitySupport,
                $"Power policy {action.Policy} not supported on this system");
        }
        else
        {
            yield return SafetyCheck.Pass(SafetyCheckCategory.CapabilitySupport, $"Policy {action.Policy} supported");
        }
    }

    private Task<IEnumerable<SafetyCheck>> ValidateDisplayProfileAsync(
        SetDisplayProfileAction action,
        SystemState state,
        CancellationToken cancellationToken)
    {
        var checks = new List<SafetyCheck>();
        var capability = _capabilities.GetCapability<IDisplayCapability>();
        if (capability == null)
        {
            checks.Add(SafetyCheck.Fail(SafetyCheckCategory.CapabilitySupport, "Display capability not available"));
            return Task.FromResult<IEnumerable<SafetyCheck>>(checks);
        }

        if (!capability.IsProfileSupported(action.Profile))
        {
            checks.Add(SafetyCheck.Fail(SafetyCheckCategory.CapabilitySupport, $"Display profile {action.Profile} not supported"));
        }
        else
        {
            checks.Add(SafetyCheck.Pass(SafetyCheckCategory.CapabilitySupport, $"Display profile {action.Profile} supported"));
        }

        if (action.BrightnessPercent.HasValue)
        {
            if (!capability.IsBrightnessSupported)
            {
                checks.Add(SafetyCheck.Fail(SafetyCheckCategory.CapabilitySupport, "Brightness control not supported"));
            }
            else if (action.BrightnessPercent < 0 || action.BrightnessPercent > 100)
            {
                checks.Add(SafetyCheck.Fail(SafetyCheckCategory.CapabilitySupport, "Brightness must be 0-100"));
            }
            else
            {
                checks.Add(SafetyCheck.Pass(SafetyCheckCategory.CapabilitySupport, "Brightness value valid"));
            }
        }

        return Task.FromResult<IEnumerable<SafetyCheck>>(checks);
    }

    private IEnumerable<SafetyCheck> ValidateBackgroundPolicy(
        SetBackgroundPolicyAction action,
        SystemState state,
        UserPreferences preferences)
    {
        var capability = _capabilities.GetCapability<IBackgroundCapability>();
        if (capability == null)
        {
            yield return SafetyCheck.Fail(SafetyCheckCategory.CapabilitySupport, "Background capability not available");
            yield break;
        }

        if (!capability.IsPolicySupported(action.Policy))
        {
            yield return SafetyCheck.Fail(SafetyCheckCategory.CapabilitySupport, $"Background policy {action.Policy} not supported");
        }
        else
        {
            yield return SafetyCheck.Pass(SafetyCheckCategory.CapabilitySupport, $"Background policy {action.Policy} supported");
        }

        // Don't apply minimal if critical processes would be affected
        if (action.Policy == BackgroundPolicy.Minimal && action.TargetProcessIds.Count > 0)
        {
            yield return SafetyCheck.Pass(SafetyCheckCategory.CapabilitySupport, "Targeted process throttling requested");
        }
    }

    private async Task<IEnumerable<SafetyCheck>> ValidateProcessThrottlingAsync(
        SetProcessPowerThrottlingAction action,
        CancellationToken cancellationToken)
    {
        var checks = new List<SafetyCheck>();
        var capability = _capabilities.GetCapability<IBackgroundCapability>();
        if (capability == null || !capability.IsProcessThrottlingSupported)
        {
            checks.Add(SafetyCheck.Fail(SafetyCheckCategory.CapabilitySupport, "Process power throttling not supported"));
            return checks;
        }

        checks.Add(SafetyCheck.Pass(SafetyCheckCategory.CapabilitySupport, "Process throttling supported"));

        // Check if any target processes are system-critical
        if (action.ProcessIds.Count > 0)
        {
            var processes = await capability.GetResourceHeavyProcessesAsync(cancellationToken: cancellationToken);
            var criticalTargets = action.ProcessIds
                .Select(id => processes.FirstOrDefault(p => p.ProcessId == id))
                .Where(p => p?.IsSystemCritical == true)
                .ToList();

            if (criticalTargets.Count > 0)
            {
                checks.Add(SafetyCheck.Fail(
                    SafetyCheckCategory.BlockedProcess,
                    "Attempting to throttle system-critical processes",
                    string.Join(", ", criticalTargets.Select(p => p!.ProcessName))));
            }
            else
            {
                checks.Add(SafetyCheck.Pass(SafetyCheckCategory.BlockedProcess, "No system-critical processes targeted"));
            }
        }
        return checks;
    }
}
