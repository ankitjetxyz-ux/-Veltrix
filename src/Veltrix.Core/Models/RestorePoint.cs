namespace Veltrix.Core.Models;

/// <summary>
/// Restore point for rolling back settings changed by the utility.
/// </summary>
public sealed record RestorePoint
{
    /// <summary>Unique identifier.</summary>
    public long Id { get; init; }

    /// <summary>Associated audit log entry ID.</summary>
    public long AuditLogId { get; init; }

    /// <summary>Category of setting that was changed.</summary>
    public required SettingCategory Category { get; init; }

    /// <summary>Previous value (JSON serialized).</summary>
    public required string PreviousValueJson { get; init; }

    /// <summary>When the restore point was created.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>Whether this restore point has been used.</summary>
    public bool IsUsed { get; init; }

    /// <summary>When the restore point was used (if applicable).</summary>
    public DateTimeOffset? UsedAt { get; init; }

    /// <summary>
    /// Setting categories that can be restored.
    /// </summary>
    public enum SettingCategory
    {
        PowerPolicy = 1,
        DisplayProfile = 2,
        BackgroundPolicy = 3,
        ProcessThrottling = 4,
        PanelBrightness = 5,
        EnergySaverThreshold = 6,
    }
}

/// <summary>
/// Data for restoring a power policy.
/// </summary>
public sealed record PowerPolicyRestoreData
{
    public required PowerPolicy PreviousPolicy { get; init; }
    public required DateTimeOffset ChangedAt { get; init; }
}

/// <summary>
/// Data for restoring display settings.
/// </summary>
public sealed record DisplayRestoreData
{
    public required DisplayProfile PreviousProfile { get; init; }
    public int? PreviousBrightness { get; init; }
    public required DateTimeOffset ChangedAt { get; init; }
}

/// <summary>
/// Data for restoring background policy.
/// </summary>
public sealed record BackgroundPolicyRestoreData
{
    public required BackgroundPolicy PreviousPolicy { get; init; }
    public required IReadOnlyList<int> ThrottledProcessIds { get; init; }
    public required DateTimeOffset ChangedAt { get; init; }
}

/// <summary>
/// Data for restoring process power throttling.
/// </summary>
public sealed record ProcessThrottlingRestoreData
{
    public required IReadOnlyDictionary<int, bool> PreviousThrottlingStates { get; init; }
    public required DateTimeOffset ChangedAt { get; init; }
}
