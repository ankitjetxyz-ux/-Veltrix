namespace Veltrix.UI.Views;

using System.Globalization;
using Veltrix.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

public sealed partial class ApplicationsPage
{
    private readonly Dictionary<string, ControlEditor> _controlEditors = new(StringComparer.Ordinal);
    private readonly List<Expander> _controlGroups = new();
    private readonly Dictionary<string, CheckBox> _unavailableControls = new(StringComparer.Ordinal);

    private void BuildControls(IReadOnlyList<SystemControl> metadata, ApplicationProfile profile)
    {
        _controlGroups.Clear();
        _unavailableControls.Clear();
        var saved = profile.GetControls();
        var descriptors = metadata.GroupBy(control => control.Id).Select(group => group.First()).ToArray();
        var handled = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in descriptors.Where(control => control.CanConfigure).GroupBy(control => control.Category))
        {
            var stack = new StackPanel { Spacing = 10 };
            foreach (var descriptor in group)
            {
                var setting = saved.GetValueOrDefault(descriptor.Id);
                if (descriptor.Id == SystemControlIds.WindowsHello && setting is not null &&
                    Enum.TryParse<ApplicationLock>(setting.Value, out var mode) && Enum.IsDefined(mode))
                    setting = setting with { Value = nameof(ApplicationLock.OnLaunch), Enabled = setting.Enabled && mode != ApplicationLock.Disabled };
                if (setting is not null && !descriptor.Accepts(setting.Value))
                    continue;
                var editor = CreateEditor(descriptor, setting);
                _controlEditors.Add(descriptor.Id, editor);
                handled.Add(descriptor.Id);
                stack.Children.Add(editor.Panel);
            }
            if (stack.Children.Count == 0) continue;
            var (heading, icon) = group.Key switch
            {
                "Display and appearance" => ("Display", "Display"),
                "Power and battery" => ("Power", "Power"),
                "Authentication and privacy" => ("Protection", "Protection"),
                "Window and visibility" => ("Window", "Sharing"),
                "Thermal and cooling" => ("Cooling", "Cooling"),
                var name when name.StartsWith("Audio", StringComparison.Ordinal) => ("Audio", "Audio"),
                var name => (name, "Files")
            };
            var card = new Expander
            {
                Header = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 7,
                    Children = { new DeviceIcon { Kind = icon, Width = 22, Height = 22 },
                        new TextBlock { Text = heading, VerticalAlignment = VerticalAlignment.Center } }
                },
                Content = new Border { Style = (Style)App.Current.Resources["ControlBranchStyle"], Child = stack },
                IsExpanded = group.Any(control => saved.ContainsKey(control.Id)),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            _controlGroups.Add(card);
            ControlsPanel.Children.Add(card);
        }
        var unavailable = saved.Where(pair => !handled.Contains(pair.Key)).ToArray();
        if (unavailable.Length > 0)
        {
            var stack = new StackPanel { Spacing = 6 };
            stack.Children.Add(Secondary("Saved settings currently unavailable. Clear a setting to remove it from this app."));
            foreach (var (id, value) in unavailable)
            {
                var name = descriptors.FirstOrDefault(control => control.Id == id)?.Name ?? id;
                var checkbox = new CheckBox { IsChecked = true, Content = $"{name} · {value.Value}" };
                _unavailableControls.Add(id, checkbox);
                stack.Children.Add(checkbox);
            }
            ControlsPanel.Children.Add(new Border { Style = (Style)App.Current.Resources["CardStyle"], Child = stack });
        }
        if (_controlEditors.Count == 0)
            ControlsPanel.Children.Add(Secondary("No configurable capabilities were reported for this application."));
        else if (!_controlEditors.Values.Any(editor => editor.Metadata.Relevant || editor.Saved is not null))
            CapabilityFilter.SelectedIndex = 1;
        ApplyCapabilityFilter();
    }

    private ControlEditor CreateEditor(SystemControl metadata, ProfileControl? setting)
    {
        var panel = new StackPanel { Spacing = 4 };

        var scope = metadata.Scope switch { ControlScope.System => "System-wide", ControlScope.Window => "App window", _ => "Application only" };
        var actual = metadata.Options?.FirstOrDefault(option => option.Value == metadata.Current)?.Label ?? metadata.Current;
        var label = Secondary(actual is null ? scope : $"{scope} · Current {actual}{metadata.Unit}");
        var description = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        description.Children.Add(new TextBlock
        {
            Text = metadata.Id == SystemControlIds.WindowsHello ? "App Lock" : metadata.Name,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap
        });
        description.Children.Add(label);
        if (metadata.Detail is not null) ToolTipService.SetToolTip(description, metadata.Detail);

        var initial = setting?.Value ?? metadata.Current;
        var enabled = new CheckBox
        {
            Content = metadata.Id == SystemControlIds.WindowsHello ? "Require verification" : "Enable",
            MinWidth = 0,
            IsChecked = setting?.Enabled == true
        };
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(enabled, 1);
        row.Children.Add(description);
        row.Children.Add(enabled);
        panel.Children.Add(row);
        Func<string?> read;
        Action<string> select;
        Control input;
        if (metadata.Kind == ControlKind.Range)
        {
            var slider = new Slider
            {
                Minimum = metadata.Minimum ?? 0, Maximum = metadata.Maximum ?? 100, StepFrequency = 1,
                Width = 222, HorizontalAlignment = HorizontalAlignment.Left
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(slider, metadata.Name);
            var valueLabel = Secondary("");
            panel.Children.Add(valueLabel);
            slider.ValueChanged += (_, _) => valueLabel.Text = $"{(int)slider.Value}{metadata.Unit}";
            select = value =>
            {
                if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var result)) slider.Value = result;
                valueLabel.Text = $"{(int)slider.Value}{metadata.Unit}";
            };
            read = () => ((int)slider.Value).ToString(CultureInfo.InvariantCulture);
            input = slider;
        }
        else if (metadata.Kind == ControlKind.Toggle)
        {
            var toggle = new ToggleSwitch { OnContent = "On", OffContent = "Off", MinWidth = 0 };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, metadata.Name);
            select = value => toggle.IsOn = value == "true";
            read = () => toggle.IsOn ? "true" : "false";
            input = toggle;
        }
        else
        {
            var options = metadata.Options ?? [];
            var combo = new ComboBox { ItemsSource = options, SelectedIndex = options.Count > 0 ? 0 : -1 };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(combo, metadata.Name);
            select = value => combo.SelectedItem = options.FirstOrDefault(option => option.Value == value) ?? options.FirstOrDefault();
            read = () => (combo.SelectedItem as ControlOption)?.Value;
            input = combo;
        }

        if (initial is not null) select(initial);
        input.IsEnabled = enabled.IsChecked == true;
        enabled.Click += (_, _) =>
        {
            input.IsEnabled = enabled.IsChecked == true;
            if (input.IsEnabled && metadata.Id is SystemControlIds.PowerMode or SystemControlIds.PowerScheme)
            {
                var other = metadata.Id == SystemControlIds.PowerMode ? SystemControlIds.PowerScheme : SystemControlIds.PowerMode;
                if (_controlEditors.TryGetValue(other, out var conflicting)) conflicting.Disable();
            }
        };
        input.HorizontalAlignment = HorizontalAlignment.Right;
        panel.Children.Add(input);
        var source = new ComboBox
        {
            Header = "Power source", ItemsSource = new[] { "Any", "Plugged in", "On battery" },
            SelectedIndex = setting?.Source switch { PowerSource.AC => 1, PowerSource.Battery => 2, _ => 0 }
        };
        var deferred = new CheckBox { Content = "Wait for the capability to become available", IsChecked = setting?.Timing != ControlTiming.OnActivation };
        var respect = new CheckBox { Content = "Keep manual changes during this activation", IsChecked = setting?.RespectManualOverride != false };
        var restore = new CheckBox { Content = "Allow restoration when stopping", IsChecked = setting?.Restore != false };
        if (metadata.Id == SystemControlIds.WindowsHello)
            input.Visibility = Visibility.Collapsed;
        else if (metadata.Id != SystemControlIds.Companion)
        {
            panel.Children.Add(new Expander { Header = "Behavior", Content = new StackPanel
                { Spacing = 4, Children = { source, deferred, respect, restore } } });
        }
        return new(metadata, panel, setting, enabled, input, read, select, source, deferred, respect, restore);
    }

    private void CapabilityFilter_Changed(object sender, SelectionChangedEventArgs e) => ApplyCapabilityFilter();

    private void ApplyCapabilityFilter()
    {
        var all = CapabilityFilter?.SelectedIndex == 1;
        foreach (var editor in _controlEditors.Values)
            editor.Panel.Visibility = all || editor.Metadata.Relevant || editor.Saved is not null || editor.Enabled.IsChecked == true
                ? Visibility.Visible : Visibility.Collapsed;
        foreach (var group in _controlGroups)
        {
            if (group.Content is not Border { Child: StackPanel stack }) continue;
            group.Visibility = stack.Children.Any(child => child.Visibility == Visibility.Visible)
                ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private static TextBlock Secondary(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap,
        Style = (Style)App.Current.Resources["MetricLabelStyle"]
    };

    private sealed record ControlEditor(SystemControl Metadata, StackPanel Panel, ProfileControl? Saved, CheckBox Enabled, Control Input,
        Func<string?> ReadValue, Action<string> Select, ComboBox Source, CheckBox Deferred, CheckBox Respect, CheckBox Restore)
    {
        public ProfileControl? Read()
        {
            if (Enabled.IsChecked != true) return Saved is null ? null : Saved with { Enabled = false };
            if (ReadValue() is not { } value) return Saved;
            return new(value,
                Source: Source.SelectedIndex switch { 1 => PowerSource.AC, 2 => PowerSource.Battery, _ => null },
                Timing: Deferred.IsChecked == true ? ControlTiming.WhenAvailable : ControlTiming.OnActivation,
                RespectManualOverride: Respect.IsChecked == true, Restore: Restore.IsChecked == true);
        }

        public void Use(string value) { Select(value); Enabled.IsChecked = true; Input.IsEnabled = true; }
        public void Disable() { Enabled.IsChecked = false; Input.IsEnabled = false; }
    }
}

