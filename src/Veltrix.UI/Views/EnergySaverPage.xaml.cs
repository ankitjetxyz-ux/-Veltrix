namespace Veltrix.UI.Views;

using Veltrix.Core.Models;
using Veltrix.UI.Services;
using Veltrix.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

public sealed partial class EnergySaverPage : Page
{
    private readonly IIpcClient _ipc = App.Current.Services.GetRequiredService<IIpcClient>();
    public MainViewModel Main { get; } = App.Current.Services.GetRequiredService<MainViewModel>();
    private bool _ready;
    private bool _saving;
    private bool _loading;
    private EnergySaverRules _rules = new();

    public EnergySaverPage()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            Main.PropertyChanged += AgentChanged;
            BatteryDetails.Text = BatteryReadout.Read();
            BatteryDetails.Visibility = BatteryDetails.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            await LoadSettingsAsync();
        };
        Unloaded += (_, _) => Main.PropertyChanged -= AgentChanged;
    }

    private async void AgentChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(MainViewModel.CanChangeUtility)) return;
        if (Main.IsConnected && !_ready) await LoadSettingsAsync();
        else SetEditorAvailability();
    }

    private async Task LoadSettingsAsync()
    {
        if (_loading || _saving) return;
        _loading = true;
        SetEditorAvailability();
        try
        {
            var preferences = await _ipc.GetPreferencesAsync();
            if (!IsLoaded) return;
            if (preferences is null)
            {
                SaveResult.Text = "Connect the agent to load the Energy Saver policy.";
                return;
            }
            _rules = preferences.EnergySaverRules ?? new();
            Mode.SelectedIndex = (int)preferences.EnergySaver;
            Breakpoints.IsChecked = _rules.UseBatteryBreakpoints;
            EnableAt.Value = _rules.EnableAtPercent;
            DisableAt.Value = _rules.DisableAtPercent;
            Unplugged.IsChecked = _rules.EnableWhenUnplugged;
            _ready = true;
            SaveResult.Text = "";
        }
        finally { _loading = false; SetEditorAvailability(); }
    }

    private void SetEditorAvailability()
    {
        Mode.IsEnabled = SaveRules.IsEnabled = _ready && Main.CanChangeUtility && !_loading && !_saving;
        Breakpoints.IsEnabled = Mode.IsEnabled && Mode.SelectedIndex == (int)EnergySaverPreference.Automatic;
        EnableAt.IsEnabled = DisableAt.IsEnabled = Breakpoints.IsEnabled && Breakpoints.IsChecked == true;
        Unplugged.IsEnabled = Breakpoints.IsEnabled && Breakpoints.IsChecked != true;
    }

    private void Mode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) SetEditorAvailability();
    }
    private void Breakpoints_Click(object sender, RoutedEventArgs e) => SetEditorAvailability();
    private void PowerControls_Click(object sender, RoutedEventArgs e) =>
        App.Current.Services.GetRequiredService<MainWindow>().NavigateToPage("power-controls");
    private async void Reload_Click(object sender, RoutedEventArgs e) => await LoadSettingsAsync();
    private async void Save_Click(object sender, RoutedEventArgs e) => await SaveAsync();

    private async Task SaveAsync()
    {
        if (!_ready || _loading || _saving || !Main.CanChangeUtility) return;
        var rules = _rules with
        {
            UseBatteryBreakpoints = Breakpoints.IsChecked == true,
            EnableAtPercent = Whole(EnableAt.Value), DisableAtPercent = Whole(DisableAt.Value),
            EnableWhenUnplugged = Unplugged.IsChecked == true
        };
        if (!rules.IsValid || Mode.SelectedIndex < 0)
        {
            SaveResult.Text = "Enter whole-number thresholds with On below Off.";
            return;
        }
        _saving = true;
        SetEditorAvailability();
        try
        {
            var saved = await _ipc.SetEnergySaverAsync(new((EnergySaverPreference)Mode.SelectedIndex, rules));
            if (saved) _rules = rules;
            SaveResult.Text = saved ? "Policy saved." : "The agent could not save the policy. Your edits are still here.";
        }
        finally { _saving = false; SetEditorAvailability(); }
    }

    private static int Whole(double value) => value is >= 1 and <= 100 && value == Math.Truncate(value) ? (int)value : 0;
}
