namespace Veltrix.Core.Interfaces;

using Veltrix.Core.Models;

/// <summary>
/// Registry for all system capabilities.
/// </summary>
public interface ICapabilityRegistry
{
    /// <summary>Gets a capability by type.</summary>
    T? GetCapability<T>() where T : class, ICapability;

    /// <summary>Gets a capability by ID.</summary>
    ICapability? GetCapability(string id);

    /// <summary>Gets all registered capabilities.</summary>
    IReadOnlyList<ICapability> GetAllCapabilities();

    /// <summary>Gets all capabilities of a specific type.</summary>
    IReadOnlyList<T> GetCapabilities<T>() where T : class, ICapability;

    /// <summary>Registers a capability.</summary>
    void Register(ICapability capability);

    /// <summary>Unregisters a capability.</summary>
    bool Unregister(string id);

    /// <summary>Refreshes availability for all capabilities.</summary>
    Task RefreshAllAsync(CancellationToken cancellationToken = default);

    /// <summary>Generates a comprehensive capability report.</summary>
    CapabilityRegistryReport GenerateReport();
}

/// <summary>
/// Comprehensive capability report.
/// </summary>
public sealed record CapabilityRegistryReport(
    DateTimeOffset GeneratedAt,
    IReadOnlyList<CapabilityReportEntry> Capabilities,
    string Summary
);

/// <summary>
/// Individual capability report entry.
/// </summary>
public sealed record CapabilityReportEntry(
    string Id,
    string Name,
    CapabilityAvailability Availability,
    string? Details,
    IReadOnlyDictionary<string, object>? Metadata
);