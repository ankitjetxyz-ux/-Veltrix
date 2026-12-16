namespace Veltrix.Core.Interfaces;

using Veltrix.Core.Models;

/// <summary>
/// Capability for managing system power policies.
/// </summary>
public interface IPowerPolicyCapability : ICapability
{
    /// <summary>Gets the currently active power policy.</summary>
    Task<PowerPolicy> GetActivePolicyAsync(CancellationToken cancellationToken = default);

    /// <summary>Sets the active power policy.</summary>
    Task<CapabilityResult> SetActivePolicyAsync(
        PowerPolicy policy,
        CancellationToken cancellationToken = default);

    /// <summary>Gets all available power policies on this system.</summary>
    Task<IReadOnlyList<PowerPolicy>> GetAvailablePoliciesAsync(CancellationToken cancellationToken = default);

    /// <summary>Checks if a specific power policy is supported.</summary>
    bool IsPolicySupported(PowerPolicy policy);
}

/// <summary>
/// Information about a power policy.
/// </summary>
public sealed record PowerPolicyInfo(
    PowerPolicy Policy,
    string Name,
    string Description,
    bool IsAvailable,
    string? Guid = null
);