namespace Veltrix.Core.Models;

public enum EnergySaverPreference
{
    WindowsManaged,
    Automatic,
    AlwaysOn,
    AlwaysOff
}

/// <summary>
/// Represents the type of user activity detected.
/// </summary>
public enum ActivityType
{
    /// <summary>Unknown or unclassified activity.</summary>
    Unknown = 0,

    /// <summary>Reading documents, PDFs, e-books, static web pages.</summary>
    Reading = 1,

    /// <summary>Video playback, streaming, media consumption.</summary>
    Video = 2,

    /// <summary>Social media, short-form video, feed scrolling.</summary>
    Social = 3,

    /// <summary>Software development, editing, IDE usage (idle/typing).</summary>
    Coding = 4,

    /// <summary>Compilation, builds, sustained high CPU workloads.</summary>
    Compilation = 5,

    /// <summary>AI/ML training or local inference workloads.</summary>
    AiInference = 6,

    /// <summary>Gaming workloads.</summary>
    Gaming = 7,

    /// <summary>Idle or very light browsing.</summary>
    Idle = 8,

    /// <summary>Lightweight use of built-in desktop applications.</summary>
    Desktop = 9,
    Browsing = 10,
    Media = 11,
    Communication = 12,
    Creative = 13,
}

/// <summary>
/// Power policy options that can be applied.
/// </summary>
public enum PowerPolicy
{
    /// <summary>Maximum performance, higher power consumption.</summary>
    HighPerformance = 1,

    /// <summary>Balanced performance and power efficiency.</summary>
    Balanced = 2,

    /// <summary>Maximum power savings, reduced performance.</summary>
    PowerSaver = 3,

    /// <summary>Ultimate performance (workstation only, plugged in).</summary>
    UltimatePerformance = 4,
}

/// <summary>
/// Display profile preferences.
/// </summary>
public enum DisplayProfile
{
    /// <summary>Cool/blue-tinted display (daylight, coding).</summary>
    Cool = 1,

    /// <summary>Neutral/standard display.</summary>
    Neutral = 2,

    /// <summary>Warm/amber-tinted display (reading, evening).</summary>
    Warm = 3,

    /// <summary>Custom user-defined profile.</summary>
    Custom = 4,
}

/// <summary>
/// Background activity management policy.
/// </summary>
public enum BackgroundPolicy
{
    /// <summary>Normal background activity.</summary>
    Normal = 1,

    /// <summary>Reduce non-essential background work.</summary>
    Reduce = 2,

    /// <summary>Minimal background activity (only critical).</summary>
    Minimal = 3,
}

/// <summary>
/// System thermal state.
/// </summary>
public enum ThermalState
{
    Unknown = 0,
    /// <summary>Cool - well within thermal limits.</summary>
    Cool = 1,

    /// <summary>Warm - approaching thermal limits.</summary>
    Warm = 2,

    /// <summary>Hot - at thermal limits, throttling likely.</summary>
    Hot = 3,

    /// <summary>Critical - immediate action required.</summary>
    Critical = 4,
}

/// <summary>
/// Power source type.
/// </summary>
public enum PowerSource
{
    /// <summary>Running on battery.</summary>
    Battery = 1,

    /// <summary>Plugged in (AC power).</summary>
    AC = 2,

    /// <summary>Unknown power source.</summary>
    Unknown = 0,
}

/// <summary>
/// Capability availability status.
/// </summary>
public enum CapabilityAvailability
{
    /// <summary>Capability not checked yet.</summary>
    Unknown = 0,

    /// <summary>Capability is supported and available.</summary>
    Supported = 1,

    /// <summary>Capability exists but currently unavailable (e.g., driver issue).</summary>
    Unavailable = 2,

    /// <summary>Capability not supported on this hardware/OS.</summary>
    NotSupported = 3,

    /// <summary>Capability requires elevated permissions not granted.</summary>
    RequiresElevation = 4,
}

/// <summary>
/// Result of a capability operation.
/// </summary>
public enum CapabilityResult
{
    Success = 0,
    NotSupported = 1,
    Unavailable = 2,
    AccessDenied = 3,
    InvalidParameter = 4,
    Timeout = 5,
    UnknownError = 6,
}

/// <summary>
/// Decision engine safety check categories.
/// </summary>
public enum SafetyCheckCategory
{
    BatteryLevel = 1,
    ThermalState = 2,
    PowerSource = 3,
    UserOverride = 4,
    BlockedProcess = 5,
    CapabilitySupport = 6,
    RateLimiting = 7,
}
