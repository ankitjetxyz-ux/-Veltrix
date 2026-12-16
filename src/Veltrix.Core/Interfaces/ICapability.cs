namespace Veltrix.Core.Interfaces;

using Veltrix.Core.Models;

/// <summary>
/// Base interface for all capabilities.
/// </summary>
public interface ICapability
{
    /// <summary>Unique identifier for this capability.</summary>
    string Id { get; }

    /// <summary>Human-readable name.</summary>
    string Name { get; }

    /// <summary>Current availability status.</summary>
    CapabilityAvailability Availability { get; }

    /// <summary>Refreshes the availability status.</summary>
    Task RefreshAvailabilityAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets a detailed report of this capability's status.</summary>
    CapabilityReport GetReport() => new(Id, Name, Availability);
}

/// <summary>
/// Detailed capability status report.
/// </summary>
public sealed record CapabilityReport(
    string CapabilityId,
    string Name,
    CapabilityAvailability Availability,
    string? Details = null,
    IReadOnlyDictionary<string, object>? Metadata = null
);