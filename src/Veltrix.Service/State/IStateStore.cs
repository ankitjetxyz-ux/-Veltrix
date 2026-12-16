namespace Veltrix.Service.State;

using Veltrix.Core.Models;

/// <summary>
/// Interface for persistent state storage.
/// </summary>
public interface IStateStore
{
    /// <summary>Loads user preferences.</summary>
    Task<UserPreferences?> LoadPreferencesAsync(CancellationToken cancellationToken = default);

    /// <summary>Saves user preferences.</summary>
    Task SavePreferencesAsync(UserPreferences preferences, CancellationToken cancellationToken = default);

    /// <summary>Stores a telemetry snapshot.</summary>
    Task StoreTelemetryAsync(TelemetrySnapshot snapshot, CancellationToken cancellationToken = default);

    /// <summary>Retrieves telemetry history.</summary>
    Task<IReadOnlyList<TelemetrySnapshot>> GetTelemetryHistoryAsync(
        DateTimeOffset? since = null,
        int limit = 1000,
        CancellationToken cancellationToken = default,
        bool sampleAcrossRange = false);

    /// <summary>Saves a restore point.</summary>
    Task SaveRestorePointAsync(RestorePoint restorePoint, CancellationToken cancellationToken = default);

    /// <summary>Gets unused restore points for a category.</summary>
    Task<IReadOnlyList<RestorePoint>> GetRestorePointsAsync(
        RestorePoint.SettingCategory category,
        CancellationToken cancellationToken = default);

    /// <summary>Marks a restore point as used.</summary>
    Task MarkRestorePointUsedAsync(long restorePointId, CancellationToken cancellationToken = default);

    /// <summary>Cleans up old data based on retention policies.</summary>
    Task CleanupAsync(TimeSpan auditRetention, TimeSpan telemetryRetention, CancellationToken cancellationToken = default);

    /// <summary>Gets database statistics.</summary>
    Task<DatabaseStats> GetStatsAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Database statistics.
/// </summary>
public sealed record DatabaseStats(
    long AuditEntriesCount,
    long TelemetrySnapshotsCount,
    long RestorePointsCount,
    long DatabaseSizeBytes,
    DateTimeOffset? OldestEntry,
    DateTimeOffset? NewestEntry
);
