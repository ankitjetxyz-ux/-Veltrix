namespace Veltrix.UI.Views;

using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using Veltrix.Core.Models;
using Veltrix.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

public sealed partial class ApplicationsPage : Page
{
    private static readonly TimeSpan CatalogInterval = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan DiscoveryInterval = TimeSpan.FromMilliseconds(750);
    private readonly IIpcClient _ipc = App.Current.Services.GetRequiredService<IIpcClient>();
    private readonly MainWindow _window = App.Current.Services.GetRequiredService<MainWindow>();
    private readonly ILogger<ApplicationsPage> _logger = App.Current.Services.GetRequiredService<ILogger<ApplicationsPage>>();
    private readonly DispatcherTimer _timer = new() { Interval = CatalogInterval };
    private readonly SemaphoreSlim _catalogRequests = new(1, 1);
    private readonly ObservableCollection<ApplicationListRow> _visibleRows = new();
    private ApplicationCatalog? _catalog;
    private ProfileEditorSession? _editor;
    private long _catalogRevision;
    private bool _saving;
    private ApplicationProfile? _draftSeed;

    private sealed class ProfileEditorSession(DiscoveredApplication application, ApplicationProfile? saved, bool useCurrent)
    {
        public DiscoveredApplication Application { get; } = application;
        public ApplicationProfile? Saved { get; } = saved;
        public bool UseCurrent { get; } = useCurrent;
        public IReadOnlyList<SystemControl>? Metadata { get; set; }
    }

    public ApplicationsPage()
    {
        InitializeComponent();
        AppList.ItemsSource = _visibleRows;
        Loaded += async (_, _) =>
        {
            _window.ViewModel.PropertyChanged += AgentChanged;
            _timer.Start();
            if (_editor is null) await RefreshAsync(false);
        };
        Unloaded += (_, _) => { _timer.Stop(); _window.ViewModel.PropertyChanged -= AgentChanged; };
        _timer.Tick += async (_, _) =>
        {
            if (_editor is null && !_saving && _window.IsDashboardVisible)
                await RefreshAsync(false, skipWhenBusy: true);
        };
    }

    private async void AgentChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(ViewModels.MainViewModel.IsConnected) || !_window.ViewModel.IsConnected || _saving) return;
        if (_editor is null) await RefreshAsync(false, skipWhenBusy: true);
        else if (_editor.Metadata is null && RetryControls.Visibility == Visibility.Visible) await LoadEditorControlsAsync(_editor);
    }

    private async Task RefreshAsync(bool force, bool skipWhenBusy = false)
    {
        if (skipWhenBusy)
        {
            if (!_catalogRequests.Wait(0)) return;
        }
        else await _catalogRequests.WaitAsync();
        RefreshApps.IsEnabled = false;
        try
        {
            var requestRevision = _catalogRevision;
            if (force || _catalog is null) ShowDiscoveryStatus(null, refreshing: true);
            var (catalog, error) = await _ipc.GetApplicationsAsync(force);
            if (requestRevision != _catalogRevision) return;
            if (catalog is null)
            {
                ShowDiscoveryStatus(error ?? "The background agent returned no application catalog.", refreshing: false);
                return;
            }
            _catalog = catalog;
            ApplyFilter();
            ShowDiscoveryStatus(error ?? catalog.Discovery?.Error, catalog.Discovery?.IsRefreshing == true);
        }
        finally
        {
            RefreshApps.IsEnabled = true;
            _catalogRequests.Release();
        }
    }

    private static IEnumerable<ApplicationListRow> Rows(ApplicationCatalog catalog) => catalog.Applications.Select(a =>
        new ApplicationListRow(a.Application, a.Available, a.Running, a.Profile is not null, a.Profile?.Enabled == true));

    private void ShowDiscoveryStatus(string? error, bool refreshing)
    {
        DiscoveryProgress.IsActive = refreshing;
        DiscoveryProgress.Visibility = refreshing ? Visibility.Visible : Visibility.Collapsed;
        var interval = refreshing ? DiscoveryInterval : CatalogInterval;
        if (_timer.Interval != interval) _timer.Interval = interval;
        var count = _catalog?.Applications.Count ?? 0;
        var result = count == 1 ? "1 application loaded" : $"{count} applications loaded";
        if (refreshing)
            DiscoveryNotice.Text = count == 0 ? "Discovering applications…" : $"{result}. Discovering more applications…";
        else if (error is not null)
            DiscoveryNotice.Text = count == 0 ? $"Application discovery failed. {error}" : $"{result}. {error}";
        else
            DiscoveryNotice.Text = count == 0 ? "No applications found. Select Refresh to try again." : $"{result}.";
    }

    private void FilterChanged(object sender, RoutedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        if (_catalog is null || Filter is null || Search is null || AppList is null) return;
        var rows = Rows(_catalog).ToArray();
        var configured = rows.Count(row => row.Configured);
        AllAppsFilter.Content = $"All Apps ({rows.Length})";
        ConfiguredFilter.Content = $"Configured ({configured})";
        UnconfiguredFilter.Content = $"Unconfigured ({rows.Length - configured})";
        var query = Search.Text.Trim();
        var filtered = rows.Where(row =>
            (Filter.SelectedIndex switch { 1 => row.Configured, 2 => !row.Configured, _ => true }) &&
            (query.Length == 0 || row.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                row.Identity.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        var organized = filtered.GroupBy(row => row.Application.Kind is "desktop" or "sharing" ? 0 : row.Configured ? 1 : 2)
            .OrderBy(group => group.Key)
            .SelectMany(group => group.Select((row, index) => row with
            {
                SectionHeading = index == 0 ? group.Key switch
                {
                    0 => "System entry points",
                    1 => "Configured apps",
                    _ => "Other apps"
                } : null
            }))
            .ToArray();
        UpdateVisibleRows(organized);
        EmptyList.Visibility = rows.Length > 0 && filtered.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateVisibleRows(IReadOnlyList<ApplicationListRow> rows)
    {
        var selectedId = (AppList.SelectedItem as ApplicationListRow)?.Application.Id;
        var incoming = rows.Select(row => row.Application.Id).ToHashSet(StringComparer.Ordinal);
        for (var index = _visibleRows.Count - 1; index >= 0; index--)
            if (!incoming.Contains(_visibleRows[index].Application.Id)) _visibleRows.RemoveAt(index);

        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            if (index >= _visibleRows.Count || _visibleRows[index].Application.Id != row.Application.Id)
            {
                var position = index + 1;
                while (position < _visibleRows.Count && _visibleRows[position].Application.Id != row.Application.Id)
                    position++;
                if (position < _visibleRows.Count) _visibleRows.Move(position, index);
                else _visibleRows.Insert(index, row);
            }
            if (_visibleRows[index] != row) _visibleRows[index] = row;
        }

        if (selectedId is not null && (AppList.SelectedItem as ApplicationListRow)?.Application.Id != selectedId)
            AppList.SelectedItem = _visibleRows.FirstOrDefault(row => row.Application.Id == selectedId);
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        Notice.Text = "";
        await RefreshAsync(true);
    }

    private async void Add_Click(object sender, RoutedEventArgs e)
    {
        if (_saving) return;
        if (!_window.ViewModel.IsConnected) { Notice.Text = "Connect the agent before adding an app."; return; }
        try
        {
            var picker = new FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(_window));
            picker.FileTypeFilter.Add(".exe");
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            var error = await _ipc.AddApplicationAsync(file.Path);
            Notice.Text = error ?? "Application added.";
            await RefreshAsync(false);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or IOException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Could not add an application executable");
            Notice.Text = "Could not add the application. " + ex.Message;
        }
    }

    private void Configure_Click(object sender, RoutedEventArgs e) => Edit((sender as Button)?.Tag as string);
    private void UseCurrent_Click(object sender, RoutedEventArgs e) => Edit((sender as MenuFlyoutItem)?.Tag as string, useCurrent: true);

    private void Edit(string? id, bool useCurrent = false)
    {
        if (FindListing(id) is { } item) OpenProfile(item, useCurrent);
    }

    private ApplicationListing? FindListing(string? id) => id is null ? null :
        _catalog?.Applications.FirstOrDefault(app => app.Application.Id == id);

    private async void OpenProfile(ApplicationListing listing, bool useCurrent)
    {
        if (_editor is not null || _saving) return;
        var editor = new ProfileEditorSession(listing.Application, listing.Profile, useCurrent);
        _editor = editor;
        AppName.Text = listing.Application.Name;
        Notice.Text = "";
        Browse.Visibility = Visibility.Collapsed;
        Editor.Visibility = Visibility.Visible;
        EditorScroll.ChangeView(null, 0, null, true);
        SaveProfileButton.IsEnabled = false;
        ResetProfileButton.IsEnabled = false;
        ProfileEnabled.IsEnabled = false;
        ProfileEnabled.IsChecked = listing.Profile?.Enabled ?? true;
        ControlsPanel.Children.Clear();
        _controlEditors.Clear();

        await LoadEditorControlsAsync(editor);
    }

    private async void RetryControls_Click(object sender, RoutedEventArgs e)
    {
        if (_editor is { } editor) await LoadEditorControlsAsync(editor);
    }

    private async Task LoadEditorControlsAsync(ProfileEditorSession editor)
    {
        ControlsStatus.Text = "Loading device controls…";
        ControlsStatus.Visibility = Visibility.Visible;
        RetryControls.Visibility = Visibility.Collapsed;
        var (controls, error) = await _ipc.GetApplicationControlsAsync(editor.Application.Id, includeCurrent: editor.UseCurrent);
        if (!ReferenceEquals(_editor, editor)) return;
        if (controls is null)
        {
            ControlsStatus.Text = error ?? "Could not load the device controls.";
            RetryControls.Visibility = Visibility.Visible;
            return;
        }
        ControlsStatus.Visibility = Visibility.Collapsed;
        editor.Metadata = controls;
        LoadDraft(editor.Saved ?? new ApplicationProfile(editor.Application));
        if (editor.UseCurrent) CopyCurrentValues();
    }

    private void LoadDraft(ApplicationProfile draft)
    {
        if (_editor?.Metadata is not { } metadata) return;
        ProfileEnabled.IsChecked = draft.Enabled;
        ControlsPanel.Children.Clear();
        _controlEditors.Clear();
        _draftSeed = draft;
        BuildControls(metadata, draft);
        SaveProfileButton.IsEnabled = ResetProfileButton.IsEnabled = ProfileEnabled.IsEnabled = true;
    }

    private void Back_Click(object sender, RoutedEventArgs e) => CloseEditor();

    private void CloseEditor(string? message = null)
    {
        _editor = null;
        _draftSeed = null;
        Notice.Text = message ?? "";
        Editor.Visibility = Visibility.Collapsed;
        Browse.Visibility = Visibility.Visible;
    }

    private void CopyCurrentValues()
    {
        foreach (var control in _controlEditors.Values)
        {
            if (control.Metadata.Id is SystemControlIds.PowerScheme or SystemControlIds.WindowsHello or SystemControlIds.Companion)
                continue;
            if (control.Metadata.Current is { } actual && control.Metadata.Accepts(actual))
            {
                control.Use(actual);
                if (control.Metadata.Id == SystemControlIds.PowerMode &&
                    _controlEditors.TryGetValue(SystemControlIds.PowerScheme, out var scheme)) scheme.Disable();
            }
        }
        ApplyCapabilityFilter();
        Notice.Text = "Current values copied into the draft.";
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_editor is not { Metadata: not null } editor || _draftSeed is not { } profile) return;
        var controls = new Dictionary<string, ProfileControl>(profile.GetControls());
        foreach (var (id, input) in _controlEditors)
        {
            var setting = input.Read();
            if (setting is null) controls.Remove(id);
            else controls[id] = setting;
        }
        foreach (var (id, checkbox) in _unavailableControls)
            if (checkbox.IsChecked != true) controls.Remove(id);
        var updated = profile with
        {
            Enabled = ProfileEnabled.IsChecked == true,
            Brightness = null, Power = null, Saver = ApplicationSaver.Unchanged,
            Lock = ApplicationLock.Disabled, CompanionPanel = false,
            Controls = controls
        };
        if (!await SaveAsync(editor.Application, editor.Saved, updated)) return;
        CloseEditor("Configuration saved.");
        if (_visibleRows.FirstOrDefault(row => row.Application.Id == editor.Application.Id) is { } savedRow)
        {
            AppList.SelectedItem = savedRow;
            AppList.ScrollIntoView(savedRow);
        }
    }

    private async void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (_editor is not { Metadata: not null } editor) return;
        var dialog = new ContentDialog
        {
            Title = "Reset Configuration",
            Content = $"Clear the settings in this draft for {editor.Application.Name}? Save Changes to apply the reset.",
            PrimaryButtonText = "Reset Draft", CloseButtonText = "Cancel", XamlRoot = XamlRoot
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || !ReferenceEquals(_editor, editor)) return;
        LoadDraft(new(editor.Application) { Enabled = ProfileEnabled.IsChecked == true });
        Notice.Text = "Draft reset. Save Changes to apply it.";
    }

    private async void ToggleProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_saving || FindListing((sender as FrameworkElement)?.Tag as string) is not { Profile: { } saved } listing) return;
        var updated = saved with { Enabled = !saved.Enabled };
        if (await SaveAsync(listing.Application, saved, updated))
            Notice.Text = updated.Enabled ? "Configuration enabled." : "Configuration disabled.";
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_saving || FindListing((sender as MenuFlyoutItem)?.Tag as string) is not { Profile: { } saved } listing) return;
        var dialog = new ContentDialog
        {
            Title = "Remove Configuration", Content = $"Remove the saved configuration for {listing.Application.Name}?",
            PrimaryButtonText = "Remove", CloseButtonText = "Cancel", XamlRoot = XamlRoot
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary &&
            await SaveAsync(listing.Application, saved, null))
            Notice.Text = "Configuration removed.";
    }

    private async Task<bool> SaveAsync(DiscoveredApplication app, ApplicationProfile? original, ApplicationProfile? profile)
    {
        if (_saving) return false;
        if (!_window.ViewModel.IsConnected || _window.ViewModel.AgentOutdated)
        {
            Notice.Text = "Connect the matching background agent before changing this configuration.";
            return false;
        }
        _saving = true;
        EditorScroll.IsEnabled = AppList.IsEnabled = false;
        SaveProfileButton.IsEnabled = ResetProfileButton.IsEnabled = CancelProfileButton.IsEnabled = false;
        try
        {
            var response = await _ipc.SaveApplicationAsync(new(app.Id, profile,
                original?.Version ?? 0, original?.ModifiedAt));
            if (response.Saved is not { } saved || (saved.Profile is null) != (profile is null))
            {
                Notice.Text = response.Error ?? "The agent did not confirm the change.";
                await RefreshAsync(false);
                return false;
            }
            UpdateCatalogProfile(app.Id, saved.Profile);
            return true;
        }
        finally
        {
            _saving = false;
            EditorScroll.IsEnabled = AppList.IsEnabled = CancelProfileButton.IsEnabled = true;
            SaveProfileButton.IsEnabled = ResetProfileButton.IsEnabled = _editor?.Metadata is not null;
        }
    }

    private void UpdateCatalogProfile(string id, ApplicationProfile? profile)
    {
        _catalogRevision++;
        if (_catalog is { } catalog)
        {
            _catalog = catalog with { Applications = catalog.Applications.Select(item =>
                item.Application.Id == id ? item with { Profile = profile } : item).ToArray() };
            if (profile is not null && Filter.SelectedIndex == 2) Filter.SelectedIndex = 0;
            ApplyFilter();
        }
    }

    private async void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        if (_saving || _catalog is null || FindListing((sender as MenuFlyoutItem)?.Tag as string) is not { Profile: { } saved }) return;
        if (_window.ViewModel.AgentOutdated)
        {
            Notice.Text = "Connect the matching background agent before copying a configuration.";
            return;
        }
        var candidates = _catalog.Applications.Where(a => a.Application.Id != saved.Application.Id && a.Available)
            .Select(a => new ApplicationListRow(a.Application, a.Available, a.Running, a.Profile is not null, a.Profile?.Enabled == true)).ToArray();
        var target = new ComboBox { ItemsSource = candidates, PlaceholderText = "Choose application" };
        var dialog = new ContentDialog
        {
            Title = "Copy saved settings", Content = target, PrimaryButtonText = "Copy", CloseButtonText = "Cancel",
            XamlRoot = XamlRoot, IsPrimaryButtonEnabled = false
        };
        target.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = target.SelectedItem is ApplicationListRow;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || target.SelectedItem is not ApplicationListRow row) return;
        if (_catalog?.Applications.FirstOrDefault(a => a.Application.Id == row.Application.Id) is not { } destination) return;
        var (metadata, error) = await _ipc.GetApplicationControlsAsync(row.Application.Id);
        if (metadata is null)
        {
            Notice.Text = error ?? "Could not load the destination controls.";
            return;
        }
        var available = metadata.ToDictionary(control => control.Id, StringComparer.Ordinal);
        var compatible = new Dictionary<string, ProfileControl>((destination.Profile ?? new(destination.Application)).GetControls());
        var copiedPower = false;
        foreach (var (id, value) in saved.GetControls())
        {
            if (id is SystemControlIds.WindowsHello or SystemControlIds.Companion) continue;
            if (available.TryGetValue(id, out var descriptor) && descriptor.CanConfigure && descriptor.Accepts(value.Value))
            {
                compatible[id] = value;
                if (value.Enabled && id is SystemControlIds.PowerMode or SystemControlIds.PowerScheme)
                {
                    compatible.Remove(id == SystemControlIds.PowerMode ? SystemControlIds.PowerScheme : SystemControlIds.PowerMode);
                    copiedPower = true;
                }
            }
        }
        var copied = (destination.Profile ?? new(destination.Application)) with
        {
            Brightness = null, Power = copiedPower ? null : destination.Profile?.Power,
            Saver = ApplicationSaver.Unchanged, Controls = compatible
        };
        if (await SaveAsync(row.Application, destination.Profile, copied))
            Notice.Text = $"Settings copied to {row.Name}.";
    }

    private async void AppIcon_Loaded(object sender, RoutedEventArgs e) => await SetIconAsync((Image)sender);

    private async void AppIcon_Changed(FrameworkElement sender, DataContextChangedEventArgs e) =>
        await SetIconAsync((Image)sender);

    private static async Task SetIconAsync(Image image)
    {
        var row = image.DataContext as ApplicationListRow;
        image.Source = null;
        var fallback = (image.Parent as Grid)?.Children.OfType<FontIcon>().FirstOrDefault();
        if (fallback is not null) fallback.Visibility = Visibility.Visible;
        if (row is null) return;
        var icon = await ApplicationIcons.LoadAsync(row.Application);
        if (!ReferenceEquals(image.DataContext, row)) return;
        image.Source = icon;
        if (fallback is not null && icon is not null) fallback.Visibility = Visibility.Collapsed;
    }
}

public sealed record ApplicationListRow(DiscoveredApplication Application, bool Available, bool Running, bool Configured, bool Enabled)
{
    public string Name => Application.Name;
    public string Identity => Application.Path ?? Application.AppUserModelId ?? Name;
    public string Status => (Configured ? Enabled ? "Configured" : "Disabled" : "Unconfigured") +
        (Running ? " · Running" : !Available ? " · Unavailable" : "");
    public string Action => Configured ? "Edit" : "Configure";
    public string? SectionHeading { get; init; }
    public Visibility SectionVisibility => SectionHeading is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ManagementVisibility => Configured ? Visibility.Visible : Visibility.Collapsed;
    public Visibility EnableVisibility => Configured && !Enabled ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DisableVisibility => Configured && Enabled ? Visibility.Visible : Visibility.Collapsed;
    public string FallbackGlyph => Application.Kind == "desktop" ? "\uE977" : "\uECAA";
    public override string ToString() => Name;
}
