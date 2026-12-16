namespace Veltrix.Service.State;

using Veltrix.Core.Models;

/// <summary>
/// Interface for audit logging.
/// </summary>
public interface IAuditLogger
{
    /// <summary>Logs a new audit entry.</summary>
    Task<long> LogAsync(AuditEntry entry, CancellationToken cancellationToken = default);

    /// <summary>Updates an existing audit entry (e.g., after action application).</summary>
    Task UpdateAsync(AuditEntry entry, CancellationToken cancellationToken = default);

    /// <summary>Queries audit entries.</summary>
    Task<IReadOnlyList<AuditEntry>> QueryAsync(
        DateTimeOffset? since = null,
        ActivityType? activityType = null,
        bool? applied = null,
        int limit = 1000,
        CancellationToken cancellationToken = default);

    /// <summary>Gets audit statistics.</summary>
    Task<AuditStats> GetStatsAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Audit statistics.
/// </summary>
public sealed record AuditStats(
    long TotalEntries,
    long AppliedCount,
    long SkippedCount,
    long FailedCount,
    Dictionary<ActivityType, long> ByActivityType,
    Dictionary<CapabilityResult, long> ByResult
);