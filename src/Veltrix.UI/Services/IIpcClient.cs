namespace Veltrix.UI.Services;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;

/// <summary>
/// Interface for IPC communication with the background service.
/// </summary>
public interface IIpcClient
{
    AgentProcessIdentity? CommandAgent { get; }
    /// <summary>Connects to the background service.</summary>
    Task ConnectAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets current system status from the service.</summary>
    Task<ServiceStatus?> GetStatusAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets current user preferences.</summary>
    Task<UserPreferences?> GetPreferencesAsync(CancellationToken cancellationToken = default);

    /// <summary>Updates user preferences.</summary>
    Task<bool> SetPreferencesAsync(UserPreferences preferences, CancellationToken cancellationToken = default);
    Task<(UserPreferences? Saved, string? Error)> UpdateSettingsAsync(UtilitySettingsUpdate settings);

    /// <summary>Applies a manual optimization action.</summary>
    Task<CapabilityResult> ApplyActionAsync(OptimizationAction action, CancellationToken cancellationToken = default);

    /// <summary>Restores a setting category to its previous state.</summary>
    Task<CapabilityResult> RestoreAsync(RestorePoint.SettingCategory category, CancellationToken cancellationToken = default);

    /// <summary>Gets recent audit log entries.</summary>
    Task<IReadOnlyList<AuditEntry>> GetAuditAsync(DateTimeOffset? since = null, int limit = 100,
        CancellationToken cancellationToken = default, ActivityType? activityType = null);

    /// <summary>Gets telemetry history.</summary>
    Task<IReadOnlyList<TelemetrySnapshot>> GetTelemetryAsync(DateTimeOffset? since = null, int limit = 500, CancellationToken cancellationToken = default);

    /// <summary>Gets capability report.</summary>
    Task<CapabilityReport?> GetCapabilitiesAsync(CancellationToken cancellationToken = default);

    /// <summary>Sets automation enabled state.</summary>
    Task<bool> SetAutomationAsync(bool enabled, CancellationToken cancellationToken = default);
    Task<bool> SetEnergySaverAsync(EnergySaverPreferenceUpdate update, CancellationToken cancellationToken = default);
    Task<(EnergySaverOverrideResult? Result, string? Error)> ChangeEnergySaverOverrideAsync(bool? enabled);
    Task<(ApplicationCatalog? Catalog, string? Error)> GetApplicationsAsync(bool refresh = false);
    Task<(ApplicationProfileSave? Saved, string? Error)> SaveApplicationAsync(ApplicationProfileUpdate update);
    Task<string?> AddApplicationAsync(string path);
    Task<string?> SaveApplicationBaselineAsync(ApplicationBaseline baseline);
    Task<bool?> GetAgentStartupAsync();
    Task<string?> SetAgentStartupAsync(bool enabled);
    Task<(IReadOnlyList<SystemControl>? Controls, string? Error)> GetApplicationControlsAsync(string applicationId,
        bool includeCurrent = false);
    IAsyncEnumerable<ApplicationLiveStatus> WatchApplicationAsync(CancellationToken cancellationToken = default);
    Task<string?> UpdateUtilityAsync(UtilityUpdate update);
    Task<string?> SendCompanionActionAsync(CompanionAction action);
    Task<(ControlExecution? Result, string? Error)> SetSystemControlAsync(ManualSystemControl change);
    Task<string?> RefreshHardwareAsync();

    /// <summary>Event raised when service status changes.</summary>
    event EventHandler<ServiceStatus>? StatusChanged;

    /// <summary>Event raised when connection state changes.</summary>
    event EventHandler<bool>? ConnectionChanged;
}

/// <summary>
/// Status information from the service.
/// </summary>
public sealed record ServiceStatus(
    Veltrix.Core.Models.SystemState? SystemState,
    CapabilityReport Capabilities,
    DatabaseStats? Database,
    bool AutomationEnabled,
    AuditEntry? LatestDecision = null,
    string? RequestedPower = null,
    string? ActivePower = null,
    int ProtocolVersion = 0,
    string? BrightnessStatus = null,
    EnergySaverPreference EnergySaverPreference = EnergySaverPreference.WindowsManaged,
    string? EnergySaverResult = null,
    string? EnergySaverRule = null,
    ApplicationExecution? Application = null,
    UtilityState? Utility = null,
    ApplicationLiveStatus? Live = null
);

/// <summary>
/// Database statistics from the service.
/// </summary>
public sealed record DatabaseStats(
    long AuditEntriesCount,
    long TelemetrySnapshotsCount,
    long RestorePointsCount,
    long DatabaseSizeBytes,
    DateTimeOffset? OldestEntry,
    DateTimeOffset? NewestEntry
);
