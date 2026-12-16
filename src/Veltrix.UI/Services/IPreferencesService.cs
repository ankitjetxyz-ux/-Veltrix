namespace Veltrix.UI.Services;

using Veltrix.Core.Models;

/// <summary>
/// Service for managing user preferences in the UI.
/// </summary>
public interface IPreferencesService
{
    UserPreferences CurrentPreferences { get; }
    event EventHandler<UserPreferences> PreferencesChanged;

    Task<bool> LoadAsync();
    Task<string?> UpdateSettingsAsync(UtilitySettingsUpdate settings);
    Task<bool> SaveAsync(UserPreferences preferences);
    Task<bool> UpdateActivityPreferencesAsync(ActivityType type, ActivityPreferences preferences);
    Task<bool> UpdateAutomationEnabledAsync(bool enabled);
    Task<bool> UpdateSafetySettingsAsync(int minBattery, ThermalState maxThermal);
    Task<bool> UpdatePrivacySettingsAsync(bool collectTitles, bool collectCommands, TimeSpan auditRetention);
    Task<bool> UpdateAdvancedSettingsAsync(TimeSpan minInterval, TimeSpan telemetryInterval, bool debugLogging);
}
