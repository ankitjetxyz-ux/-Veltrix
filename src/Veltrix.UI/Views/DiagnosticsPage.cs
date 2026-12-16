namespace Veltrix.UI.Views;

using Veltrix.Core.Models;
using Veltrix.UI.Services;
using Veltrix.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;
using Windows.Storage.Pickers;

public sealed class DiagnosticsPage : Page
{
    private readonly MainViewModel _model = App.Current.Services.GetRequiredService<MainViewModel>();
    private readonly IIpcClient _ipc = App.Current.Services.GetRequiredService<IIpcClient>();
    private readonly TextBlock _report = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _result = new() { TextWrapping = TextWrapping.Wrap };
    private int _refreshVersion;
    private bool _reportLoaded;

    public DiagnosticsPage()
    {
        var commands = new StackPanel { Spacing = 6 };
        AddButton("Refresh Report", () => RefreshAsync());
        AddButton("Reconnect Agent", async () => { await _model.ReconnectAgentCommand.ExecuteAsync(null); ShowStatus(); });
        AddButton("Restart Agent", RestartAsync);
        var disable = AddButton("Keep automation disabled", async () =>
        {
            if (await _model.SetUtilityAsync(new(UtilityMode.Disabled)))
                _result.Text = "Automation will stay disabled after restarting the agent.";
        });
        void UpdateSafeMode() => disable.Visibility = _model.AgentSafeMode && _model.IsConnected ? Visibility.Visible : Visibility.Collapsed;
        void StatusChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(MainViewModel.AgentSafeMode) or nameof(MainViewModel.IsConnected)) UpdateSafeMode();
            if (e.PropertyName == nameof(MainViewModel.CanChangeUtility)) UpdateHardwareAction();
            if (e.PropertyName == nameof(MainViewModel.IsConnected))
            {
                _refreshVersion++;
                _reportLoaded = false;
            }
            if (!_reportLoaded && e.PropertyName is nameof(MainViewModel.IsConnected) or nameof(MainViewModel.ConnectionPhase))
                ShowStatus();
        }
        var refreshHardware = AddButton("Refresh Hardware Capabilities", async () =>
        {
            var error = await _ipc.RefreshHardwareAsync();
            await RefreshAsync();
            _result.Text = error ?? "Hardware discovery refreshed.";
        });
        void UpdateHardwareAction() => refreshHardware.Visibility = _model.CanChangeUtility ? Visibility.Visible : Visibility.Collapsed;
        AddButton("Export Diagnostic Report", ExportAsync);
        var stack = new StackPanel { Padding = new Thickness(16), Spacing = 10, Children =
        {
            new TextBlock { Text = "Diagnostics", Style = (Style)App.Current.Resources["PageHeadingStyle"] },
            commands, _result, new Border { Style = (Style)App.Current.Resources["CardStyle"], Child = _report }
        } };
        Content = new ScrollViewer { Content = stack, HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        Loaded += (_, _) =>
        {
            _model.PropertyChanged += StatusChanged;
            UpdateSafeMode();
            UpdateHardwareAction();
            ShowStatus();
        };
        Unloaded += (_, _) =>
        {
            _model.PropertyChanged -= StatusChanged;
            _refreshVersion++;
        };

        Button AddButton(string label, Func<Task> action)
        {
            var button = new Button { Content = label };
            button.Click += async (_, _) =>
            {
                foreach (var command in commands.Children.OfType<Button>()) command.IsEnabled = false;
                try { await action(); }
                catch (Exception ex)
                {
                    LocalDiagnosticLog.Write("ui-startup-error.log", "Diagnostics action", ex);
                    _result.Text = ex.Message;
                }
                finally { foreach (var command in commands.Children.OfType<Button>()) command.IsEnabled = true; }
            };
            commands.Children.Add(button);
            return button;
        }
    }

    private async Task RestartAsync()
    {
        await _model.RestartAgentCommand.ExecuteAsync(null);
        if (_model.CanReplaceAgent)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Replace the running agent?",
                Content = "The verified Veltrix agent could not shut down normally. Stopping it can leave temporary Windows settings in effect.",
                PrimaryButtonText = "Stop and reconnect",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                await _model.ReplaceConfirmedAgentAsync();
        }
        ShowStatus();
    }

    private List<string> CurrentStatus()
    {
        var lines = new List<string> { _model.ConnectionStatus, _model.AgentDetails, _model.UtilityLabel };
        try { lines.Add(AgentLauncher.IsRunning() ? "Agent session lock is held" : "Agent session lock is available"); }
        catch (Exception ex)
        {
            LocalDiagnosticLog.Write("ui-startup-error.log", "Diagnostics session lock", ex);
            lines.Add("Windows could not read the agent session lock.");
        }
        return lines;
    }

    private void ShowStatus()
    {
        _reportLoaded = false;
        _report.Text = string.Join(Environment.NewLine, CurrentStatus());
    }

    private async Task RefreshAsync()
    {
        var version = ++_refreshVersion;
        ShowStatus();
        if (!_model.IsConnected)
        {
            _result.Text = "Connect the agent to refresh the report.";
            return;
        }
        _result.Text = "Refreshing diagnostic report…";
        var (catalog, error) = await _ipc.GetApplicationsAsync();
        if (version != _refreshVersion) return;
        var lines = CurrentStatus();
        if (catalog is not null)
        {
            lines.Add($"Applications discovered {catalog.Applications.Count} · Configured {catalog.Applications.Count(app => app.Profile is not null)}");
            if (catalog.Discovery is { IsRefreshing: true }) lines.Add("Application discovery in progress");
            if (catalog.Discovery?.Error is { } discoveryError) lines.Add(discoveryError);
        }
        else if (error is not null) lines.Add(error);
        if (_model.IsConnected && _model.Application is { } app)
        {
            lines.Add($"Foreground monitoring · {app.Status}");
            lines.AddRange((app.ControlResults ?? []).Select(result => $"{result.Name} · {result.Outcome} · {result.DurationMs} ms"));
        }
        if (_model.IsConnected && _model.EnergySaverDetail is { } saverDetail) lines.Add(saverDetail);
        if (catalog?.Hardware is { } hardware)
        {
            lines.AddRange(hardware.Devices.Select(device => $"{device.Category} · {device.Name} {device.Detail}"));
            lines.AddRange(hardware.Controls.Select(control => $"{control.Name} · {control.Availability} · {control.Provider}"));
        }
        if (_model.IsConnected)
        {
            try
            {
                var audit = await _ipc.GetAuditAsync(DateTimeOffset.UtcNow.AddDays(-1), 12);
                var failures = audit.Where(entry => !string.IsNullOrWhiteSpace(entry.ErrorMessage)).OrderByDescending(entry => entry.Timestamp).Take(6);
                lines.AddRange(failures.Select(entry => $"{entry.Timestamp.ToLocalTime():g} · {entry.ApplyResult} · {entry.ApplyDurationMs} ms"));
            }
            catch (InvalidOperationException) { lines.Add("Recent activity could not be read from the agent."); }
        }
        if (version == _refreshVersion)
        {
            _reportLoaded = true;
            _report.Text = string.Join(Environment.NewLine, lines);
            _result.Text = error ?? "Report refreshed.";
        }
    }

    private async Task ExportAsync()
    {
        var picker = new FileSavePicker { SuggestedFileName = "Veltrix diagnostics" };
        picker.FileTypeChoices.Add("Text report", [".txt"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.Current.Services.GetRequiredService<MainWindow>()));
        if (await picker.PickSaveFileAsync() is { } file)
            await FileIO.WriteTextAsync(file, _report.Text);
    }
}
