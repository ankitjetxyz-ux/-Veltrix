namespace Veltrix.UI.ViewModels;

using Veltrix.Core.Models;
using Veltrix.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly IPreferencesService _preferences;

    [ObservableProperty]
    private bool _allowHighPerformanceOnBattery;

    [ObservableProperty]
    private double _minBatteryForPerformance = 20;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThermalIndex))]
    private ThermalState _maxThermalForPerformance = ThermalState.Warm;

    [ObservableProperty]
    private double _auditRetentionDays = 30;

    [ObservableProperty]
    private double _telemetryRetentionDays = 30;

    [ObservableProperty]
    private double _telemetryIntervalSeconds = 30;

    [ObservableProperty]
    private string _saveStatus = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private bool _settingsLoaded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private bool _busy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    private bool _canEditAgentSettings;

    public bool CanSave => SettingsLoaded && !Busy && CanEditAgentSettings;

    public ThermalState[] ThermalOptions { get; } = [ThermalState.Cool, ThermalState.Warm, ThermalState.Hot, ThermalState.Critical];

    public int ThermalIndex
    {
        get => Array.IndexOf(ThermalOptions, MaxThermalForPerformance);
        set { if (value >= 0 && value < ThermalOptions.Length) MaxThermalForPerformance = ThermalOptions[value]; }
    }

    public SettingsViewModel(IPreferencesService preferences)
    {
        _preferences = preferences;
        _preferences.PreferencesChanged += (_, settings) => Load(settings);
    }

    public async Task InitializeAsync()
    {
        if (Busy) return;
        Busy = true;
        try
        {
            SettingsLoaded = await _preferences.LoadAsync();
            if (SettingsLoaded) Load(_preferences.CurrentPreferences);
            SaveStatus = SettingsLoaded ? "" : "Settings could not be loaded. Connect the agent and retry.";
        }
        finally { Busy = false; }
    }

    private void Load(UserPreferences settings)
    {
        AllowHighPerformanceOnBattery = settings.AllowHighPerformanceOnBattery;
        MinBatteryForPerformance = settings.MinBatteryForPerformance;
        MaxThermalForPerformance = settings.MaxThermalForPerformance;
        AuditRetentionDays = (int)settings.Privacy.AuditRetention.TotalDays;
        TelemetryRetentionDays = (int)settings.Privacy.TelemetryRetention.TotalDays;
        TelemetryIntervalSeconds = (int)settings.Advanced.TelemetryInterval.TotalSeconds;
    }

    public async Task SaveAsync()
    {
        if (!CanSave) return;
        if (!ValidWholeNumber(MinBatteryForPerformance, 5, 100) || !ValidWholeNumber(AuditRetentionDays, 1, 365) ||
            !ValidWholeNumber(TelemetryRetentionDays, 1, 365) || !ValidWholeNumber(TelemetryIntervalSeconds, 5, 300))
        {
            SaveStatus = "Enter whole numbers within the ranges shown in Settings.";
            return;
        }
        Busy = true;
        try
        {
            var settings = new UtilitySettingsUpdate(AllowHighPerformanceOnBattery, (int)MinBatteryForPerformance,
                MaxThermalForPerformance, (int)AuditRetentionDays, (int)TelemetryRetentionDays, (int)TelemetryIntervalSeconds);
            SaveStatus = await _preferences.UpdateSettingsAsync(settings) ?? "Settings saved.";
        }
        finally { Busy = false; }
    }

    private static bool ValidWholeNumber(double value, int minimum, int maximum) =>
        value >= minimum && value <= maximum && value == Math.Truncate(value);

}
