namespace Veltrix.Core.Models;

public sealed record UtilitySettingsUpdate(bool AllowHighPerformanceOnBattery, int MinBatteryForPerformance,
    ThermalState MaxThermalForPerformance, int AuditRetentionDays, int TelemetryRetentionDays,
    int TelemetryIntervalSeconds);

/// <summary>
/// User preferences for activity-specific optimizations.
/// </summary>
public sealed record UserPreferences
{
    /// <summary>Master toggle for all automation.</summary>
    public bool AutomationEnabled { get; init; } = true;

    /// <summary>Require user confirmation before applying changes.</summary>
    public bool RequireConfirmation { get; init; } = false;

    public PowerPolicy? ManualPowerPolicy { get; init; }
    public EnergySaverPreference EnergySaver { get; init; } = EnergySaverPreference.WindowsManaged;
    public EnergySaverRules EnergySaverRules { get; init; } = new();
    public int EnergySaverHysteresisSeconds { get; init; } = 5;

    public bool ProtectBackgroundWorkloads { get; init; } = true;
    public bool AllowHighPerformanceOnBattery { get; init; }
    public bool AllowPanelBrightness { get; init; }

    public Dictionary<string, ActivityType> ActivityOverrides { get; init; } =
        new(StringComparer.OrdinalIgnoreCase);

    public ActivityType? GetActivityOverride(string processName)
    {
        foreach (var (name, type) in ActivityOverrides)
            if (name.Equals(processName, StringComparison.OrdinalIgnoreCase)) return type;
        return null;
    }

    /// <summary>Minimum battery percentage for performance policies.</summary>
    public int MinBatteryForPerformance { get; init; } = 20;

    /// <summary>Maximum thermal state allowed for performance policies.</summary>
    public ThermalState MaxThermalForPerformance { get; init; } = ThermalState.Warm;

    /// <summary>Process names that should never be optimized (blocked list).</summary>
    public HashSet<string> BlockedProcesses { get; init; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "msmpeng",           // Windows Defender
            "sihost",            // Shell infrastructure
            "explorer",          // File Explorer
            "dwm",               // Desktop Window Manager
            "csrss",             // Client Server Runtime
            "winlogon",          // Windows Logon
            "services",          // Services host
            "lsass",             // Local Security Authority
            "svchost",           // Service host
            "windowsupdate",     // Windows Update
            "wuauclt",           // Windows Update client
        };

    /// <summary>Per-activity optimization preferences.</summary>
    public IReadOnlyDictionary<ActivityType, ActivityPreferences> ActivityPreferences { get; init; } =
        new Dictionary<ActivityType, ActivityPreferences>
        {
            [ActivityType.Reading] = new ActivityPreferences
            {
                DisplayProfile = DisplayProfile.Warm,
                PowerPolicy = PowerPolicy.PowerSaver,
                BackgroundPolicy = BackgroundPolicy.Reduce,
                Enabled = true
            },
            [ActivityType.Video] = new ActivityPreferences
            {
                DisplayProfile = DisplayProfile.Neutral,
                PowerPolicy = PowerPolicy.Balanced,
                BackgroundPolicy = BackgroundPolicy.Normal,
                Enabled = true
            },
            [ActivityType.Social] = new ActivityPreferences
            {
                DisplayProfile = DisplayProfile.Neutral,
                PowerPolicy = PowerPolicy.Balanced,
                BackgroundPolicy = BackgroundPolicy.Normal,
                Enabled = true
            },
            [ActivityType.Coding] = new ActivityPreferences
            {
                DisplayProfile = DisplayProfile.Cool,
                PowerPolicy = PowerPolicy.Balanced,
                BackgroundPolicy = BackgroundPolicy.Normal,
                Enabled = true
            },
            [ActivityType.Compilation] = new ActivityPreferences
            {
                DisplayProfile = DisplayProfile.Cool,
                PowerPolicy = PowerPolicy.HighPerformance,
                BackgroundPolicy = BackgroundPolicy.Reduce,
                Enabled = true
            },
            [ActivityType.AiInference] = new ActivityPreferences
            {
                DisplayProfile = DisplayProfile.Cool,
                PowerPolicy = PowerPolicy.HighPerformance,
                BackgroundPolicy = BackgroundPolicy.Reduce,
                Enabled = true
            },
            [ActivityType.Gaming] = new ActivityPreferences
            {
                DisplayProfile = DisplayProfile.Neutral,
                PowerPolicy = PowerPolicy.HighPerformance,
                BackgroundPolicy = BackgroundPolicy.Minimal,
                Enabled = true
            },
            [ActivityType.Idle] = new ActivityPreferences
            {
                DisplayProfile = DisplayProfile.Warm,
                PowerPolicy = PowerPolicy.PowerSaver,
                BackgroundPolicy = BackgroundPolicy.Minimal,
                Enabled = true
            },
        };

    /// <summary>Privacy settings for data collection.</summary>
    public PrivacyPreferences Privacy { get; init; } = new();

    /// <summary>Advanced settings.</summary>
    public AdvancedPreferences Advanced { get; init; } = new();

    /// <summary>
    /// Gets preferences for a specific activity type, or defaults if not configured.
    /// </summary>
    public ActivityPreferences GetForActivity(ActivityType type) =>
        ActivityPreferences.TryGetValue(type, out var prefs) ? prefs : global::Veltrix.Core.Models.ActivityPreferences.Default;

    /// <summary>
    /// Default preferences instance.
    /// </summary>
    public static UserPreferences Default => new();
    public static UserPreferences FirstRun => new() { AutomationEnabled = false };
}

/// <summary>
/// Optimization preferences for a specific activity type.
/// </summary>
public sealed record ActivityPreferences
{
    /// <summary>Whether this activity type should trigger optimizations.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Preferred display profile for this activity.</summary>
    public DisplayProfile DisplayProfile { get; init; } = DisplayProfile.Neutral;
    public int? BrightnessPercent { get; init; }

    /// <summary>Preferred power policy for this activity.</summary>
    public PowerPolicy PowerPolicy { get; init; } = PowerPolicy.Balanced;

    /// <summary>Preferred background policy for this activity.</summary>
    public BackgroundPolicy BackgroundPolicy { get; init; } = BackgroundPolicy.Normal;

    /// <summary>
    /// Default preferences.
    /// </summary>
    public static ActivityPreferences Default => new();
}

/// <summary>
/// Privacy-related preferences.
/// </summary>
public sealed record PrivacyPreferences
{
    /// <summary>Collect window titles for classification.</summary>
    public bool CollectWindowTitles { get; init; }

    /// <summary>Collect command lines for classification.</summary>
    public bool CollectCommandLines { get; init; } = false;

    /// <summary>How long to retain audit log entries.</summary>
    public TimeSpan AuditRetention { get; init; } = TimeSpan.FromDays(30);

    /// <summary>How long to retain telemetry snapshots.</summary>
    public TimeSpan TelemetryRetention { get; init; } = TimeSpan.FromDays(30);
}

/// <summary>
/// Advanced/technical preferences.
/// </summary>
public sealed record AdvancedPreferences
{
    /// <summary>Minimum time between policy changes (debounce).</summary>
    public TimeSpan MinPolicyChangeInterval { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>How often to collect telemetry snapshots.</summary>
    public TimeSpan TelemetryInterval { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Enable debug logging.</summary>
    public bool DebugLogging { get; init; } = false;

    /// <summary>Use experimental features.</summary>
    public bool ExperimentalFeatures { get; init; } = false;
}
