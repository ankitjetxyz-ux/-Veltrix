namespace Veltrix.UI.Views;

using System.Globalization;
using Veltrix.Core.Models;
using Veltrix.UI.Services;
using Veltrix.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

public sealed class PowerControlsPage : Page
{
    private readonly IIpcClient _ipc = App.Current.Services.GetRequiredService<IIpcClient>();
    private readonly MainViewModel _main = App.Current.Services.GetRequiredService<MainViewModel>();
    private readonly StackPanel _content = new() { Padding = new Thickness(16), Spacing = 12 };
    private int _request;
    private readonly string _section;

    public PowerControlsPage(string section = "power-controls")
    {
        _section = section;
        Content = new ScrollViewer { Content = _content, HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        Loaded += async (_, _) =>
        {
            _main.PropertyChanged += AgentChanged;
            await LoadAsync();
        };
        Unloaded += (_, _) => { _main.PropertyChanged -= AgentChanged; _request++; };
    }

    private async void AgentChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(MainViewModel.CanChangeUtility) or nameof(MainViewModel.Utility)) await LoadAsync();
    }

    private async Task LoadAsync()
    {
        var request = ++_request;
        _content.Children.Clear();
        var (title, icon) = _section switch
        {
            "display" => ("Display", "Display"),
            "audio" => ("Audio", "Audio"),
            _ => ("Windows power controls", "Power")
        };
        _content.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 9,
            Children = { new DeviceIcon { Kind = icon, Width = 34, Height = 34 },
                new TextBlock { Text = title, Style = (Style)App.Current.Resources["PageHeadingStyle"] } }
        });
        var refresh = new Button { Content = "Refresh", IsEnabled = false };
        refresh.Click += async (_, _) => await LoadAsync();
        _content.Children.Add(refresh);
        if (!_main.IsConnected)
        {
            refresh.IsEnabled = true;
            _content.Children.Add(Label("Connect the agent to see Windows readings."));
            return;
        }
        var loading = Label("Reading Windows settings…");
        _content.Children.Add(loading);
        var appId = _main.Application?.Application.Id;
        var (controls, error) = await _ipc.GetApplicationControlsAsync("windows:desktop", includeCurrent: true);
        ApplicationCatalog? catalog = null;
        IReadOnlyList<SystemControl>? appAudio = null;
        if (_section is "display" or "audio") (catalog, _) = await _ipc.GetApplicationsAsync();
        if (_section == "audio" && appId is not null && appId != "windows:desktop")
            (appAudio, _) = await _ipc.GetApplicationControlsAsync(appId, includeCurrent: true);
        if (request != _request || !IsLoaded) return;
        _content.Children.Remove(loading);
        refresh.IsEnabled = true;
        if (_section == "display")
        {
            var screens = System.Windows.Forms.Screen.AllScreens;
            for (var index = 0; index < screens.Length; index++)
            {
                var screen = screens[index];
                AddReadout($"Display {index + 1}{(screen.Primary ? " · Primary" : "")}",
                    $"{screen.Bounds.Width} × {screen.Bounds.Height} desktop pixels");
            }
        }
        foreach (var device in catalog?.Hardware?.Devices ?? [])
            if (_section == "display" && device.Category == "Graphics" || _section == "audio" &&
                device.Category.StartsWith("Audio", StringComparison.Ordinal))
                AddReadout(device.Name, device.Detail);
        var supported = controls?.Where(control => control.Current is not null && (_section switch
        {
            "display" => control.Id == SystemControlIds.Brightness,
            "audio" => control.Id is SystemControlIds.SpeakerVolume or SystemControlIds.SpeakerMute,
            _ => control.Id is SystemControlIds.PowerMode or SystemControlIds.DisplayTimeout or SystemControlIds.SleepTimeout
        })).ToArray() ?? [];
        if (supported.Length == 0 && _section == "power-controls")
            _content.Children.Add(Label(error ?? "No supported power controls are available."));
        foreach (var control in supported) AddControl(control);
        if (_section == "audio" && appId == _main.Application?.Application.Id)
            foreach (var control in appAudio ?? [])
                if (control.Current is not null && control.Id is SystemControlIds.AppVolume or SystemControlIds.AppMute)
                    AddReadout($"{_main.Application?.Application.Name} · {control.Name}", Display(control, control.Current));
    }

    private void AddReadout(string title, string? reading)
    {
        var panel = new StackPanel { Spacing = 3, Children = { Label(title) } };
        if (!string.IsNullOrWhiteSpace(reading)) panel.Children.Add(Label(reading));
        _content.Children.Add(new Border { Style = (Style)App.Current.Resources["CardStyle"], Child = panel });
    }

    private void AddControl(SystemControl control)
    {
        var panel = new StackPanel { Spacing = 7 };
        panel.Children.Add(Label(control.Name));
        var result = Label(control.Current is { } value ? $"Windows reports {Display(control, value)}" : "Reading unavailable");
        panel.Children.Add(result);
        if (_main.CanChangeUtility && _main.Utility.Mode != UtilityMode.Disabled &&
            control.CanConfigure && control.Current is { } current &&
            (control.Kind != ControlKind.Range || int.TryParse(current, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
        {
            Control input;
            Func<string> read;
            if (control.Kind == ControlKind.Toggle)
            {
                var toggle = new CheckBox { Content = control.Name, IsChecked = bool.TryParse(current, out var state) && state };
                input = toggle;
                read = () => toggle.IsChecked == true ? "true" : "false";
            }
            else if (control.Kind == ControlKind.Choice)
            {
                var choice = new ComboBox { ItemsSource = control.Options, SelectedItem = control.Options?.FirstOrDefault(option => option.Value == current) };
                input = choice;
                read = () => (choice.SelectedItem as ControlOption)?.Value ?? "";
            }
            else
            {
                var number = new NumberBox { Minimum = control.Minimum ?? 0, Maximum = control.Maximum ?? 100,
                    Value = Math.Clamp(double.Parse(current, CultureInfo.InvariantCulture), control.Minimum ?? 0, control.Maximum ?? 100),
                    Header = control.Unit, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
                input = number;
                read = () => double.IsFinite(number.Value) && number.Value == Math.Truncate(number.Value)
                    ? number.Value.ToString("0", CultureInfo.InvariantCulture) : "";
            }
            var apply = new Button { Content = "Apply" };
            apply.Click += async (_, _) =>
            {
                if (!_main.CanChangeUtility || _main.Utility.Mode == UtilityMode.Disabled) return;
                var selected = read();
                if (!control.Accepts(selected)) { result.Text = "Choose a supported value."; return; }
                apply.IsEnabled = false;
                result.Text = "Applying…";
                try
                {
                    var (execution, error) = await _ipc.SetSystemControlAsync(new(control.Id, selected));
                    result.Text = execution is null ? error ?? "The agent did not confirm this change." : DescribeResult(control, execution);
                }
                finally { apply.IsEnabled = true; }
            };
            panel.Children.Add(input);
            panel.Children.Add(apply);
        }
        _content.Children.Add(new Border { Style = (Style)App.Current.Resources["CardStyle"], Child = panel });
    }

    private static string DescribeResult(SystemControl control, ControlExecution execution)
    {
        var actual = Display(control, execution.Actual);
        return execution.Outcome switch
        {
            ControlOutcome.Verified => $"Applied · {actual}",
            ControlOutcome.AlreadyApplied => $"Already set to {actual}.",
            ControlOutcome.PermissionRequired => "Windows denied permission to change this setting.",
            ControlOutcome.Unsupported => execution.Detail ?? "This setting is unavailable.",
            ControlOutcome.Cancelled => "The change was cancelled.",
            ControlOutcome.Waiting or ControlOutcome.Pending => "Waiting for Windows to confirm the change.",
            _ => execution.Actual is not null ? $"Change unconfirmed. Windows reports {actual}."
                : "Windows could not confirm the change."
        };
    }

    private static string Display(SystemControl control, string? value) => value switch
    {
        null => "Not available",
        "true" or "True" => "On",
        "false" or "False" => "Off",
        _ => control.Options?.FirstOrDefault(option => option.Value == value)?.Label ?? value + control.Unit
    };

    private static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
}
