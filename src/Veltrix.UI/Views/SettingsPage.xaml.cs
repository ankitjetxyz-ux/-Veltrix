using Veltrix.UI.ViewModels;
using Veltrix.UI.Services;
using Veltrix.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;

namespace Veltrix.UI.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsViewModel ViewModel { get; }
    private bool _appearanceReady;
    private readonly IIpcClient _ipc = App.Current.Services.GetRequiredService<IIpcClient>();
    private readonly MainViewModel _main = App.Current.Services.GetRequiredService<MainViewModel>();
    private bool _loadingAgentSettings;

    public SettingsPage()
    {
        ViewModel = App.Current.Services.GetRequiredService<SettingsViewModel>();
        InitializeComponent();
        Loaded += SettingsPage_Loaded;
        Unloaded += (_, _) => _main.PropertyChanged -= AgentChanged;
    }

    private async void SettingsPage_Loaded(object sender, RoutedEventArgs e)
    {
        _appearanceReady = false;
        var window = App.Current.Services.GetRequiredService<MainWindow>();
        var saved = window.Appearance;
        ThemePicker.SelectedIndex = Math.Clamp(saved.Theme, 0, 2);
        AccentPicker.SelectedIndex = Math.Clamp(saved.Accent, 0, 2);
        GlassPicker.SelectedIndex = Math.Clamp(saved.GlassTint, 0, 2);
        StartupPicker.SelectedIndex = Math.Clamp(saved.Startup, 0, 2);
        SolidAppearance.IsChecked = saved.Solid;
        SnapAppearance.IsChecked = saved.Snap;
        RememberAppearance.IsChecked = saved.RememberPosition;
        MotionAppearance.IsChecked = saved.ReduceMotion;
        KeepInTray.IsChecked = saved.KeepInTray;
        EnergySaverNotifications.IsChecked = saved.EnergySaverNotifications;
        var hotkeys = saved.Hotkeys ?? new WindowHotkeySettings();
        HotkeysEnabled.IsChecked = hotkeys.Enabled;
        ToggleShortcut.Text = hotkeys.Toggle;
        DashboardShortcut.Text = hotkeys.Dashboard;
        SidebarShortcut.Text = hotkeys.Sidebar;
        HotkeyResult.Text = window.HotkeyStatus;
        _appearanceReady = true;
        _main.PropertyChanged -= AgentChanged;
        _main.PropertyChanged += AgentChanged;
        await LoadAgentSettingsAsync();
    }

    private async void AgentChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(MainViewModel.CanChangeUtility)) return;
        await LoadAgentSettingsAsync(reloadPreferences: !ViewModel.SettingsLoaded);
    }

    private async Task LoadAgentSettingsAsync(bool reloadPreferences = true)
    {
        ViewModel.CanEditAgentSettings = _main.CanChangeUtility;
        if (!_main.IsConnected)
        {
            AgentStartup.IsEnabled = UtilityModePicker.IsEnabled = RestorationPicker.IsEnabled = ApplyUtilityButton.IsEnabled = false;
            UtilityResult.Text = "Connect the agent to change utility settings.";
            return;
        }
        if (_loadingAgentSettings) return;
        _loadingAgentSettings = true;
        AgentStartup.IsEnabled = ApplyUtilityButton.IsEnabled = false;
        try
        {
            var startup = _ipc.GetAgentStartupAsync();
            if (reloadPreferences) await ViewModel.InitializeAsync();
            var starts = await startup;
            if (!IsLoaded || !_main.IsConnected) return;
            AgentStartup.IsChecked = starts == true;
            AgentStartup.IsEnabled = starts.HasValue && _main.CanChangeUtility;
            UtilityModePicker.SelectedIndex = (int)_main.Utility.Mode;
            RestorationPicker.SelectedIndex = (int)_main.Utility.Restoration;
            UtilityModePicker.IsEnabled = RestorationPicker.IsEnabled = ApplyUtilityButton.IsEnabled = _main.CanChangeUtility;
            UtilityResult.Text = _main.AgentSafeMode ? "Start normal operation to change the utility state." : "";
        }
        finally { _loadingAgentSettings = false; }
    }

    private void Appearance_Click(object sender, RoutedEventArgs e) => SaveAppearance();
    private void Appearance_SelectionChanged(object sender, SelectionChangedEventArgs e) => SaveAppearance();

    private void SaveAppearance()
    {
        if (!_appearanceReady) return;
        var window = App.Current.Services.GetRequiredService<MainWindow>();
        window.ApplyAppearance(window.Appearance with
        {
            Theme = ThemePicker.SelectedIndex,
            Accent = AccentPicker.SelectedIndex,
            GlassTint = GlassPicker.SelectedIndex,
            Startup = StartupPicker.SelectedIndex,
            Solid = SolidAppearance.IsChecked == true,
            Snap = SnapAppearance.IsChecked == true,
            RememberPosition = RememberAppearance.IsChecked == true,
            ReduceMotion = MotionAppearance.IsChecked == true,
            KeepInTray = KeepInTray.IsChecked == true,
            EnergySaverNotifications = EnergySaverNotifications.IsChecked == true
        });
    }

    private void SaveHotkeys_Click(object sender, RoutedEventArgs e)
    {
        var window = App.Current.Services.GetRequiredService<MainWindow>();
        window.ConfigureHotkeys(new WindowHotkeySettings
        {
            Enabled = HotkeysEnabled.IsChecked == true,
            Toggle = ToggleShortcut.Text.Trim(),
            Dashboard = DashboardShortcut.Text.Trim(),
            Sidebar = SidebarShortcut.Text.Trim()
        });
        HotkeyResult.Text = window.HotkeyStatus;
    }

    private async void AgentStartup_Click(object sender, RoutedEventArgs e)
    {
        AgentStartup.IsEnabled = false;
        var enabled = AgentStartup.IsChecked == true;
        try
        {
            var error = await _ipc.SetAgentStartupAsync(enabled);
            AgentStartupResult.Text = error ?? "";
            if (error is not null) AgentStartup.IsChecked = !enabled;
        }
        finally { AgentStartup.IsEnabled = IsLoaded && _main.CanChangeUtility; }
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!_main.IsConnected) { ViewModel.SaveStatus = "Connect the agent before saving settings."; return; }
        await ViewModel.SaveAsync();
    }

    private async void ApplyUtility_Click(object sender, RoutedEventArgs e)
    {
        if (!_main.CanChangeUtility || sender is not Button button || UtilityModePicker.SelectedIndex < 0 || RestorationPicker.SelectedIndex < 0) return;
        button.IsEnabled = false;
        try
        {
            var saved = await _main.SetUtilityAsync(new((UtilityMode)UtilityModePicker.SelectedIndex,
                (UtilityRestoration)RestorationPicker.SelectedIndex));
            UtilityResult.Text = saved ? _main.UtilityLabel : "The agent could not change the utility state.";
        }
        finally { button.IsEnabled = IsLoaded && _main.CanChangeUtility; }
    }

    private void ResetWindowPosition_Click(object sender, RoutedEventArgs e) =>
        App.Current.Services.GetRequiredService<MainWindow>().ResetWindowPosition();

    private async void Baseline_Click(object sender, RoutedEventArgs e)
    {
        var (catalog, loadError) = await _ipc.GetApplicationsAsync();
        if (catalog is null) { BaselineResult.Text = loadError ?? "Could not load the saved baseline."; return; }
        var current = catalog.Capabilities;
        var baseline = catalog.Baseline;
        var enabled = new CheckBox { Content = "Restore baseline for unconfigured apps", IsChecked = baseline.Enabled };
        var capture = new CheckBox { Content = "Save current supported settings as the baseline",
            IsChecked = baseline is { Brightness: null, Power: null, EnergySaver: null } };
        var details = new TextBlock
        {
            Text = $"Saved brightness · {FormatBrightness(baseline.Brightness)}\nSaved power · {PowerName(baseline.Power)}\nSaved Energy Saver · {FormatSaver(baseline.EnergySaver)}",
            TextWrapping = TextWrapping.Wrap
        };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = "Baseline settings", PrimaryButtonText = "Save", CloseButtonText = "Cancel",
            Content = new StackPanel { Spacing = 8, Children = { enabled, capture, details } }
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var value = capture.IsChecked == true ? new ApplicationBaseline(enabled.IsChecked == true,
            current.Brightness is >= 10 and <= 100 ? current.Brightness : null, current.Power, current.EnergySaver)
            : baseline with { Enabled = enabled.IsChecked == true };
        var error = await _ipc.SaveApplicationBaselineAsync(value);
        BaselineResult.Text = error ?? "Baseline saved.";
    }

    private static string FormatBrightness(int? value) => value is int level ? $"{level}%" : "Unchanged";
    private static string FormatSaver(bool? value) => value is bool enabled ? enabled ? "On" : "Off" : "Unchanged";

    private static string PowerName(PowerPolicy? policy) => policy switch
    {
        PowerPolicy.PowerSaver => "Best power efficiency / Power Saver",
        PowerPolicy.HighPerformance => "Best performance / High Performance",
        PowerPolicy.UltimatePerformance => "Ultimate Performance",
        PowerPolicy.Balanced => "Balanced",
        _ => "Unchanged"
    };

}
