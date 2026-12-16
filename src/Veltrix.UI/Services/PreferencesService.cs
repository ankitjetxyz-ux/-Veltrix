namespace Veltrix.UI.Services;

using Veltrix.Core.Models;
using Microsoft.Extensions.Logging;
using System.ComponentModel;

/// <summary>
/// Implementation of preferences service with IPC sync.
/// </summary>
public sealed class PreferencesService : IPreferencesService, INotifyPropertyChanged
{
    private readonly IIpcClient _ipcClient;
    private readonly ILogger<PreferencesService> _logger;
    private UserPreferences _preferences = UserPreferences.FirstRun;

    public UserPreferences CurrentPreferences
    {
        get => _preferences;
        private set
        {
            if (_preferences != value)
            {
                _preferences = value;
                OnPropertyChanged(nameof(CurrentPreferences));
                PreferencesChanged?.Invoke(this, value);
            }
        }
    }

    public event EventHandler<UserPreferences>? PreferencesChanged;
    public event PropertyChangedEventHandler? PropertyChanged;

    public PreferencesService(IIpcClient ipcClient, ILogger<PreferencesService> logger)
    {
        _ipcClient = ipcClient;
        _logger = logger;
    }

    public async Task<bool> LoadAsync()
    {
        try
        {
            var prefs = await _ipcClient.GetPreferencesAsync();
            if (prefs is null) return false;
            CurrentPreferences = prefs;
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load preferences");
            return false;
        }
    }

    public async Task<string?> UpdateSettingsAsync(UtilitySettingsUpdate settings)
    {
        var (saved, error) = await _ipcClient.UpdateSettingsAsync(settings);
        if (saved is null) return error ?? "The agent could not save your settings.";
        CurrentPreferences = saved;
        return null;
    }

    public async Task<bool> SaveAsync(UserPreferences preferences)
    {
        try
        {
            if (!await _ipcClient.SetPreferencesAsync(preferences))
                return false;

            CurrentPreferences = preferences;
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save preferences");
            return false;
        }
    }

    public async Task<bool> UpdateActivityPreferencesAsync(ActivityType type, ActivityPreferences preferences)
    {
        var updated = CurrentPreferences with
        {
            ActivityPreferences = new Dictionary<ActivityType, ActivityPreferences>(CurrentPreferences.ActivityPreferences)
            {
                [type] = preferences
            }
        };

        return await SaveAsync(updated);
    }

    public async Task<bool> UpdateAutomationEnabledAsync(bool enabled)
    {
        if (!await _ipcClient.SetAutomationAsync(enabled))
            return false;

        CurrentPreferences = CurrentPreferences with { AutomationEnabled = enabled };
        return true;
    }

    public async Task<bool> UpdateSafetySettingsAsync(int minBattery, ThermalState maxThermal)
    {
        var updated = CurrentPreferences with
        {
            MinBatteryForPerformance = minBattery,
            MaxThermalForPerformance = maxThermal
        };
        return await SaveAsync(updated);
    }

    public async Task<bool> UpdatePrivacySettingsAsync(bool collectTitles, bool collectCommands, TimeSpan auditRetention)
    {
        var updated = CurrentPreferences with
        {
            Privacy = CurrentPreferences.Privacy with
            {
                CollectWindowTitles = collectTitles,
                CollectCommandLines = collectCommands,
                AuditRetention = auditRetention
            }
        };
        return await SaveAsync(updated);
    }

    public async Task<bool> UpdateAdvancedSettingsAsync(TimeSpan minInterval, TimeSpan telemetryInterval, bool debugLogging)
    {
        var updated = CurrentPreferences with
        {
            Advanced = CurrentPreferences.Advanced with
            {
                MinPolicyChangeInterval = minInterval,
                TelemetryInterval = telemetryInterval,
                DebugLogging = debugLogging
            }
        };
        return await SaveAsync(updated);
    }

    private void OnPropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
