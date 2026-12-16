using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Graphics;
using Windows.UI.ViewManagement;
using Veltrix.UI.Services;
using Veltrix.UI.ViewModels;
using Veltrix.Core.Models;
using System.IO;
using Stopwatch = System.Diagnostics.Stopwatch;
using Tray = System.Windows.Forms;

namespace Veltrix.UI.Views;

public sealed partial class MainWindow : Window
{
    private const int SidebarWidth = 48;
    private const int SidebarHeight = 560;
    private const int DashboardWidth = 960;
    private const int DashboardHeight = 504;
    private const int MinimumDashboardWidth = 490;
    private const int MinimumDashboardHeight = 350;
    private const int ExpandMilliseconds = 210;
    private const int CollapseMilliseconds = 180;
    private const int SidebarRadius = 10;
    private const int DashboardRadius = 16;
    private readonly UISettings _uiSettings = new();
    private readonly DispatcherTimer _placementTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _popupTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly Storyboard _popupFade = new();
    private readonly DispatcherTimer _transitionTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly AccessibilitySettings _accessibility = new();
    private readonly NotificationService _notifications;
    private Tray.NotifyIcon? _tray;
    private System.Drawing.Icon? _trayIcon;
    private Tray.ToolStripMenuItem? _trayStatus;
    private Tray.ToolStripMenuItem? _trayAdaptive;
    private readonly DisplayAreaWatcher _displays;
    private readonly CompactWindowChrome _compactChrome;
    private readonly WindowHotkeys _hotkeys;
    private IDisposable? _powerSubscription;
    private readonly CancellationTokenSource _liveStatusLifetime = new();
    private DiscoveredApplication? _railIconApplication;
    private bool _compact;
    private bool _hidden;
    private bool _loaded;
    private bool _glassActive;
    private bool _exiting;
    private bool _exitPending;
    private bool _workspaceLabels = true;
    private WindowPosition? _dashboardPlacement;
    private MediaCompanionWindow? _mediaCompanion;
    private (string App, long Session)? _dismissedCompanion;
    private (string App, long Session)? _shownCompanion;
    private WindowPosition? _sidebarAnchor;
    private PresentationTransition? _transition;
    private WindowDrag? _windowDrag;
    private NavigationLocation? _destination;
    private ApplicationsPage? _applicationsPage;
    private readonly List<NavigationLocation> _tabHistory = new();
    private WindowAppearance _appearance = WindowAppearance.Load();
    internal WindowAppearance Appearance => _appearance;
    internal int? StartupPresentationOverride { get; set; }
    internal string HotkeyStatus { get; private set; } = "";
    public MainViewModel ViewModel { get; }
    internal bool IsDashboardVisible => !_hidden && !_compact &&
        AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized };

    public MainWindow(MainViewModel viewModel, NotificationService notifications)
    {
        ViewModel = viewModel;
        _notifications = notifications;
        InitializeComponent();
        InitializeWorkspaceNavigation();
        var fade = new DoubleAnimation { From = 0, To = 1, Duration = new Duration(TimeSpan.FromMilliseconds(145)) };
        Storyboard.SetTarget(fade, NotificationPopup);
        Storyboard.SetTargetProperty(fade, "Opacity");
        _popupFade.Children.Add(fade);
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _compactChrome = new CompactWindowChrome(handle);
        _hotkeys = new WindowHotkeys(handle);
        _compactChrome.HotkeyPressed += OnHotkeyPressed;

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMaximizable = false;
            presenter.IsResizable = true;
        }

        ApplyAppearance(_appearance, save: false);
        WindowRoot.ActualThemeChanged += (_, _) => { ApplyAccent(); ApplyCaptionColors(); };
        Activated += (_, args) =>
        {
            if (_loaded && args.WindowActivationState != WindowActivationState.Deactivated)
                ApplyBackdrop();
        };
        _notifications.NotificationRaised += ShowNotification;
        _displays = DisplayArea.CreateWatcher();
        _displays.Updated += OnDisplaysUpdated;
        _displays.Start();

        _placementTimer.Tick += (_, _) =>
        {
            if (_windowDrag is not null || _compactChrome.IsMovingOrSizing) return;
            _placementTimer.Stop();
            FitToCurrentDisplay(snap: _appearance.Snap);
            RememberPosition(save: true);
        };
        _popupTimer.Tick += (_, _) => { _popupTimer.Stop(); NotificationPopup.IsOpen = false; };
        _refreshTimer.Tick += async (_, _) => await RefreshStatusAsync();
        ViewModel.PropertyChanged += OnApplicationStatusChanged;
        _transitionTimer.Tick += (_, _) => UpdateTransition();
        AppWindow.Changed += OnAppWindowChanged;
        AppWindow.Closing += OnAppWindowClosing;
        Closed += (_, _) =>
        {
            RememberPosition(save: true);
            _loaded = false;
            _placementTimer.Stop();
            _transitionTimer.Stop();
            _refreshTimer.Stop();
            _popupTimer.Stop();
            _popupFade.Stop();
            _liveStatusLifetime.Cancel();
            _liveStatusLifetime.Dispose();
            ViewModel.PropertyChanged -= OnApplicationStatusChanged;
            CloseCompanion();
            _displays.Updated -= OnDisplaysUpdated;
            _displays.Stop();
            _notifications.NotificationRaised -= ShowNotification;
            _powerSubscription?.Dispose();
            AppWindow.Changed -= OnAppWindowChanged;
            AppWindow.Closing -= OnAppWindowClosing;
            _hotkeys.Dispose();
            _compactChrome.HotkeyPressed -= OnHotkeyPressed;
            _compactChrome.Dispose();
            if (_tray is { } tray)
            {
                tray.Visible = false;
                tray.ContextMenuStrip?.Dispose();
                tray.Dispose();
            }
            _trayIcon?.Dispose();
        };
        WindowRoot.Loaded += SetInitialWindowSize;
        WindowRoot.SizeChanged += (_, _) => UpdateWorkspaceNavigation();
    }

    private void SetInitialWindowSize(object sender, RoutedEventArgs e)
    {
        WindowRoot.Loaded -= SetInitialWindowSize;
        _notifications.SetXamlRoot(WindowRoot.XamlRoot);
        var startup = StartupPresentationOverride ?? _appearance.Startup;
        SetCompact(startup == 1, animate: false);
        FitToCurrentDisplay(restore: true);
        _loaded = true;
        _powerSubscription = Veltrix.Core.Capabilities.Windows.WindowsEnergySaverStatus.Observe(() =>
            DispatcherQueue.TryEnqueue(async () =>
            {
                if (!_loaded) return;
                await ViewModel.RefreshWindowsEnergySaverAsync();
                UpdateTray();
            }));
        ApplyHotkeys();
        if (startup == 2) HideToTray();
        else if (startup != 1)
        {
            NavigateToPage("dashboard");
            if (startup == 3 && AppWindow.Presenter is OverlappedPresenter presenter) presenter.Minimize();
        }
        UpdateRefreshInterval();
        _ = ViewModel.WatchLiveStatusAsync(_liveStatusLifetime.Token);
        _ = RefreshStatusAsync();
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_exiting) return;
        args.Cancel = true;
        if (_appearance.KeepInTray && EnsureTray()) HideToTray();
        else _ = ExitUtilityAsync();
    }

    internal async Task ExitUtilityAsync()
    {
        if (_exiting || _exitPending) return;
        _exitPending = true;
        try
        {
            if (!await ViewModel.SetUtilityAsync(new(Exit: true)) && AgentExistsInSession()) return;
            _exiting = true;
            Close();
        }
        finally { _exitPending = false; }
    }

    internal static bool AgentExistsInSession()
    {
        using var own = System.Diagnostics.Process.GetCurrentProcess();
        var session = own.SessionId;
        var agents = System.Diagnostics.Process.GetProcessesByName("Veltrix.Service");
        try
        {
            foreach (var agent in agents)
            {
                try { if (!agent.HasExited && agent.SessionId == session) return true; }
                catch (InvalidOperationException) { }
            }
            return false;
        }
        finally { foreach (var agent in agents) agent.Dispose(); }
    }

    private void OnApplicationStatusChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(MainViewModel.IsConnected) or nameof(MainViewModel.AgentOutdated) or
            nameof(MainViewModel.AgentSafeMode) or nameof(MainViewModel.ModeSwitchStatus)) UpdateConnectionNotice();
        if (args.PropertyName is nameof(MainViewModel.Utility) or nameof(MainViewModel.ActualEnergySaver) or nameof(MainViewModel.CanChangeUtility))
        {
            UpdateTray();
            return;
        }
        if (args.PropertyName != nameof(MainViewModel.Application)) return;
        _ = RefreshRailIconAsync();
        var application = ViewModel.Application;
        if (application is not { CompanionPanel: true, Media: not null })
        {
            CloseCompanion();
            return;
        }
        var key = (application.Application.Id, application.SessionId);
        if (_dismissedCompanion == key) return;
        if (_mediaCompanion is { } existing && _shownCompanion == key)
        {
            existing.Update(application);
            return;
        }
        CloseCompanion();
        var companion = new MediaCompanionWindow(ViewModel);
        _mediaCompanion = companion;
        _shownCompanion = key;
        companion.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_mediaCompanion, companion)) return;
            _dismissedCompanion = key;
            _mediaCompanion = null;
        };
        companion.ShowFor(application, AppWindow.Id);
    }

    private async Task RefreshRailIconAsync()
    {
        var application = ViewModel.Application?.Application;
        if (application == _railIconApplication) return;
        _railIconApplication = application;
        RailAppIcon.Source = null;
        RailFallbackIcon.Glyph = application?.Kind == "desktop" ? "\uE7F4" : "\uE737";
        RailFallbackIcon.Visibility = Visibility.Visible;
        if (application is null) return;
        var image = await ApplicationIcons.LoadAsync(application);
        if (!_loaded || _railIconApplication != application) return;
        RailAppIcon.Source = image;
        RailFallbackIcon.Visibility = image is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CloseCompanion()
    {
        var window = _mediaCompanion;
        _mediaCompanion = null;
        _shownCompanion = null;
        window?.Close();
    }

    private void OnHotkeyPressed(int id)
    {
        if (!_hotkeys.IsRegistered(id)) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            switch (id)
            {
                case WindowHotkeys.ToggleId when !_hidden &&
                    AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized }:
                    HideToTray();
                    break;
                case WindowHotkeys.ToggleId:
                    RestorePresentation();
                    break;
                case WindowHotkeys.DashboardId:
                    OpenDashboard();
                    break;
                case WindowHotkeys.SidebarId:
                    ShowWindow(true);
                    break;
            }
        });
    }

    internal string ApplyHotkeys(bool retry = false) => HotkeyStatus = _compactChrome.IsAttached
        ? _hotkeys.Apply(_appearance.Hotkeys ?? new(), retry)
        : "Windows did not attach the keyboard shortcut handler.";

    internal void ConfigureHotkeys(WindowHotkeySettings settings)
    {
        _appearance = _appearance with { Hotkeys = settings };
        ApplyHotkeys(retry: true);
        _appearance.Save();
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPresenterChange || args.DidVisibilityChange || args.DidSizeChange) UpdateRefreshInterval();
        if (!_loaded || _transition is not null || _windowDrag is not null ||
            (!args.DidPositionChange && !args.DidSizeChange)) return;
        _placementTimer.Stop();
        _placementTimer.Start();
    }

    private void DragHandle_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_loaded || _hidden || _transition is not null || _windowDrag is not null) return;
        var pointer = e.GetCurrentPoint(WindowRoot);
        if (pointer.PointerDeviceType == PointerDeviceType.Mouse ? !pointer.Properties.IsLeftButtonPressed : !pointer.IsInContact)
            return;
        if (!TryGetDragPosition(pointer, out var position) || !DragHandle.CapturePointer(e.Pointer)) return;

        _placementTimer.Stop();
        _windowDrag = new WindowDrag(e.Pointer, position, AppWindow.Position);
        e.Handled = true;
    }

    private void DragHandle_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_windowDrag is not { } drag || drag.Pointer.PointerId != e.Pointer.PointerId ||
            !TryGetDragPosition(e.GetCurrentPoint(WindowRoot), out var position)) return;

        var target = new PointInt32(drag.WindowStart.X + position.X - drag.PointerStart.X,
            drag.WindowStart.Y + position.Y - drag.PointerStart.Y);
        if (!AppWindow.Position.Equals(target)) AppWindow.Move(target);
        e.Handled = true;
    }

    private bool TryGetDragPosition(PointerPoint pointer, out PointInt32 position)
    {
        if (pointer.PointerDeviceType == PointerDeviceType.Mouse && CompactWindowChrome.TryGetCursorPosition(out position))
            return true;
        var scale = WindowRoot.XamlRoot?.RasterizationScale ?? 1;
        return _compactChrome.TryClientToScreen((int)Math.Round(pointer.Position.X * scale),
            (int)Math.Round(pointer.Position.Y * scale), out position);
    }

    private void DragHandle_PointerEnded(object sender, PointerRoutedEventArgs e)
    {
        if (_windowDrag?.Pointer.PointerId != e.Pointer.PointerId) return;
        EndWindowDrag();
        e.Handled = true;
    }

    private void EndWindowDrag()
    {
        if (_windowDrag is not { } drag) return;
        _windowDrag = null;
        DragHandle.ReleasePointerCapture(drag.Pointer);
        if (AppWindow.Position.Equals(drag.WindowStart)) return;
        FitToCurrentDisplay(snap: _appearance.Snap);
        _placementTimer.Stop();
        RememberPosition(save: true);
    }

    private sealed record WindowDrag(Pointer Pointer, PointInt32 PointerStart, PointInt32 WindowStart);

    private void FitToCurrentDisplay(bool restore = false, bool snap = false, bool useSavedSize = false)
    {
        if (WindowRoot.XamlRoot is null || AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized }) return;
        var saved = _compact ? _appearance.Sidebar : _appearance.Dashboard;
        if (restore && _appearance.RememberPosition && saved is not null)
            AppWindow.Move(new PointInt32(saved.X, saved.Y));
        var scale = WindowRoot.XamlRoot.RasterizationScale;
        var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest);
        if (display is null) return;

        var workArea = display.WorkArea;
        var position = AppWindow.Position;
        var size = !_compact && !restore && !useSavedSize ? AppWindow.Size : GetPresentationSize(_compact, scale);
        SetBounds(FitBounds(position, workArea, size, scale, snap));
    }

    private SizeInt32 GetPresentationSize(bool compact, double scale)
    {
        var dashboard = _dashboardPlacement ?? (_appearance.RememberPosition ? _appearance.Dashboard : null);
        var width = compact ? SidebarWidth : Math.Max(MinimumDashboardWidth, dashboard?.Width ?? DashboardWidth);
        var height = compact ? SidebarHeight : Math.Max(MinimumDashboardHeight, dashboard?.Height ?? DashboardHeight);
        return new((int)Math.Round(width * scale), (int)Math.Round(height * scale));
    }

    internal static RectInt32 FitBounds(PointInt32 position, RectInt32 workArea, SizeInt32 size, double scale, bool snap = false)
    {
        var workWidth = Math.Max(1, workArea.Width);
        var workHeight = Math.Max(1, workArea.Height);
        var width = Math.Clamp(size.Width, 1, workWidth);
        var height = Math.Clamp(size.Height, 1, workHeight);
        var x = Math.Clamp(position.X, workArea.X, workArea.X + workWidth - width);
        var y = Math.Clamp(position.Y, workArea.Y, workArea.Y + workHeight - height);
        if (snap)
        {
            var right = workArea.X + workWidth - width;
            var distance = 20 * scale;
            if (x - workArea.X <= distance) x = workArea.X;
            else if (right - x <= distance) x = right;
            var bottom = workArea.Y + workHeight - height;
            if (y - workArea.Y <= distance) y = workArea.Y;
            else if (bottom - y <= distance) y = bottom;
        }
        return new RectInt32(x, y, width, height);
    }

    internal void ResetWindowPosition()
    {
        FinishTransition();
        var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest);
        if (display is null || WindowRoot.XamlRoot is null) return;
        _sidebarAnchor = _dashboardPlacement = null;
        _appearance = _appearance with { Sidebar = null, Dashboard = null };
        var work = display.WorkArea;
        var scale = WindowRoot.XamlRoot.RasterizationScale;
        var size = GetPresentationSize(_compact, scale);
        SetBounds(FitBounds(new PointInt32(work.X + Math.Max(0, (work.Width - size.Width) / 2),
            work.Y + Math.Max(0, (work.Height - size.Height) / 2)), work, size, scale));
        RememberPosition(save: true);
        _appearance.Save();
    }

    private void SetBounds(RectInt32 bounds, bool native = false)
    {
        var size = AppWindow.Size;
        var position = AppWindow.Position;
        if (size.Width != bounds.Width || size.Height != bounds.Height || position.X != bounds.X || position.Y != bounds.Y)
        {
            if ((!native && !_compact) || !_compactChrome.MoveAndResize(bounds.X, bounds.Y, bounds.Width, bounds.Height))
                AppWindow.MoveAndResize(bounds);
        }
    }

    internal void ApplyAppearance(WindowAppearance appearance, bool save = true)
    {
        _appearance = appearance;
        PageHost.ContentTransitions = !appearance.ReduceMotion && _uiSettings.AnimationsEnabled
            ? new TransitionCollection { new EntranceThemeTransition { FromHorizontalOffset = 8, FromVerticalOffset = 0 } }
            : new TransitionCollection();
        WindowRoot.RequestedTheme = appearance.Theme switch { 1 => ElementTheme.Dark, 2 => ElementTheme.Light, _ => ElementTheme.Default };
        ApplyBackdrop();
        ApplyAccent();
        SetPin(appearance.Pinned, save: false);
        ApplyCaptionColors();
        if (!appearance.EnergySaverNotifications && NotificationPopup.Title == "Energy Saver")
        {
            _popupTimer.Stop();
            NotificationPopup.IsOpen = false;
        }
        if (save) _appearance.Save();
    }

    private void ApplyBackdrop()
    {
        var glass = !_appearance.Solid && !_accessibility.HighContrast && DesktopAcrylicController.IsSupported();
        if (_glassActive != glass)
        {
            SystemBackdrop = glass ? new DesktopAcrylicBackdrop() : null;
            _glassActive = glass;
        }
        SolidFallback.Visibility = glass ? Visibility.Collapsed : Visibility.Visible;
        GlassTint.Visibility = glass ? Visibility.Visible : Visibility.Collapsed;
        GlassTint.Opacity = WindowRoot.ActualTheme == ElementTheme.Light
            ? _appearance.GlassTint switch { 0 => 0.12, 2 => 0.40, _ => 0.24 }
            : _appearance.GlassTint switch { 0 => 0.78, 2 => 0.96, _ => 0.89 };
    }

    private void ApplyAccent()
    {
        var accent = (SolidColorBrush)WindowRoot.Resources["AccentPrimary"];
        var light = WindowRoot.ActualTheme == ElementTheme.Light;
        accent.Color = _accessibility.HighContrast
            ? _uiSettings.UIElementColor(UIElementType.Highlight)
            : (_appearance.Accent, light) switch
            {
                (1, true) => Windows.UI.Color.FromArgb(255, 95, 65, 145),
                (1, false) => Windows.UI.Color.FromArgb(255, 221, 200, 254),
                (2, true) => Windows.UI.Color.FromArgb(255, 28, 98, 87),
                (2, false) => Windows.UI.Color.FromArgb(255, 160, 218, 202),
                (_, true) => Windows.UI.Color.FromArgb(255, 108, 54, 147),
                _ => Windows.UI.Color.FromArgb(255, 196, 167, 231)
            };
    }

    private void ApplyCaptionColors()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported() || _accessibility.HighContrast) return;
        var titleBar = AppWindow.TitleBar;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = WindowRoot.ActualTheme == ElementTheme.Light ? Colors.Black : Colors.WhiteSmoke;
        titleBar.ButtonInactiveForegroundColor = WindowRoot.ActualTheme == ElementTheme.Light ? Colors.DimGray : Colors.LightGray;
    }

    private void ApplyTitleBar(bool borderlessDuringTransition = false)
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter) return;
        var custom = _compactChrome.IsAttached;
        _compactChrome.Enabled = custom;
        _compactChrome.MinimumWidth = _compact ? SidebarWidth : MinimumDashboardWidth;
        _compactChrome.MinimumHeight = _compact ? 240 : MinimumDashboardHeight;
        var showControls = !_compact && !borderlessDuringTransition;
        Grid.SetRow(PrimaryNavigation, custom ? 0 : 1);
        PrimaryNavigation.Margin = custom ? new Thickness(0, 0, 94, 0) : new Thickness(0, 4, 12, 4);
        presenter.IsResizable = !_compact && !borderlessDuringTransition;
        presenter.SetBorderAndTitleBar(!custom || !_compact && !borderlessDuringTransition, !custom);
        TitleBarRegion.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        WindowControls.Visibility = showControls ? Visibility.Visible : Visibility.Collapsed;
        DashboardTitle.Visibility = showControls ? Visibility.Visible : Visibility.Collapsed;
        SidebarGrip.Visibility = _compact && !borderlessDuringTransition ? Visibility.Visible : Visibility.Collapsed;
        _compactChrome.SetRoundedCorners(_compact);
        ApplyCaptionColors();
    }

    private void OnDisplaysUpdated(DisplayAreaWatcher sender, object args) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_loaded || _windowDrag is not null) return;
            FinishTransition();
            FitToCurrentDisplay();
        });

    private void RememberPosition(bool save)
    {
        if (!_loaded || _hidden || _transition is not null ||
            AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized }) return;
        var scale = WindowRoot.XamlRoot?.RasterizationScale ?? 1;
        var position = new WindowPosition(AppWindow.Position.X, AppWindow.Position.Y,
            _compact ? null : (int)Math.Round(AppWindow.Size.Width / scale),
            _compact ? null : (int)Math.Round(AppWindow.Size.Height / scale));
        if (_compact) _sidebarAnchor = position;
        else _dashboardPlacement = position;
        if (!_appearance.RememberPosition) return;
        _appearance = _compact ? _appearance with { Sidebar = position } : _appearance with { Dashboard = position };
        if (save) _appearance.Save();
    }

    public void SetCompact(bool compact, bool animate = true)
    {
        EndWindowDrag();
        FinishTransition();
        var changed = _compact != compact;
        if (changed) RememberPosition(save: false);
        _compact = compact;
        NotificationPopup.IsOpen = false;
        if (changed && _loaded && !compact && PageHost.Content is null)
            NavigateToPage("dashboard");
        if (!changed || !_loaded || WindowRoot.XamlRoot is null)
        {
            CommitPresentation();
            return;
        }

        var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest);
        if (display is null)
        {
            CommitPresentation();
            return;
        }
        var scale = WindowRoot.XamlRoot.RasterizationScale;
        var size = AppWindow.Size;
        var position = AppWindow.Position;
        var work = display.WorkArea;
        var alignRight = position.X + size.Width / 2 > work.X + work.Width / 2;
        var preferred = compact ? _sidebarAnchor ?? (_appearance.RememberPosition ? _appearance.Sidebar : null) : null;
        var targetDisplay = preferred is not null
            ? DisplayArea.GetFromPoint(new PointInt32(preferred.X, preferred.Y), DisplayAreaFallback.Nearest) ?? display
            : display;
        if (targetDisplay.DisplayId != display.DisplayId)
        {
            CommitPresentation();
            AppWindow.Move(new PointInt32(preferred!.X, preferred.Y));
            FitToCurrentDisplay(useSavedSize: true);
            return;
        }
        var desiredSize = GetPresentationSize(compact, scale);
        var width = Math.Min(desiredSize.Width, work.Width);
        var targetPosition = preferred is not null ? new PointInt32(preferred.X, preferred.Y)
            : new PointInt32(alignRight ? position.X + size.Width - width : position.X, position.Y);
        var target = FitBounds(targetPosition, work, desiredSize, scale);
        if (!animate || _hidden || !_uiSettings.AnimationsEnabled || _appearance.ReduceMotion)
        {
            CommitPresentation();
            SetBounds(target);
            return;
        }

        _placementTimer.Stop();
        _transition = new PresentationTransition(
            new RectInt32(position.X, position.Y, size.Width, size.Height), target, Stopwatch.GetTimestamp());
        ApplyTitleBar(borderlessDuringTransition: true);
        Sidebar.Visibility = PageHost.Visibility = Visibility.Visible;
        Sidebar.IsHitTestVisible = PageHost.IsHitTestVisible = false;
        Sidebar.HorizontalAlignment = alignRight ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        Sidebar.Width = SidebarWidth;
        PrimaryNavigation.Visibility = Visibility.Collapsed;
        WorkspaceNavigation.Visibility = Visibility.Collapsed;
        TabConnectionNotice.Visibility = Visibility.Collapsed;
        UpdateTransition();
        _transitionTimer.Start();
    }

    private void UpdateTransition()
    {
        if (_transition is not { } transition) return;
        var duration = _compact ? CollapseMilliseconds : ExpandMilliseconds;
        var elapsed = Stopwatch.GetElapsedTime(transition.Started).TotalMilliseconds / duration;
        if (elapsed >= 1)
        {
            FinishTransition();
            return;
        }
        var ease = elapsed * elapsed * (3 - 2 * elapsed);
        int Blend(int from, int to) => (int)Math.Round(from + (to - from) * ease);
        SetBounds(new RectInt32(
            Blend(transition.From.X, transition.To.X), Blend(transition.From.Y, transition.To.Y),
            Blend(transition.From.Width, transition.To.Width), Blend(transition.From.Height, transition.To.Height)), native: true);
        var opacity = Math.Clamp((elapsed - 0.18) / 0.64, 0, 1);
        Sidebar.Opacity = _compact ? opacity : 1 - opacity;
        PageHost.Opacity = _compact ? 1 - opacity : opacity;
        SetCornerRadius(_compact ? Blend(DashboardRadius, SidebarRadius) : Blend(SidebarRadius, DashboardRadius));
    }

    private void FinishTransition()
    {
        if (_transition is not { } transition) return;
        _transitionTimer.Stop();
        CommitPresentation();
        SetBounds(transition.To);
        _transition = null;
        UpdateConnectionNotice();
        RememberPosition(save: true);
    }

    private void CommitPresentation()
    {
        ApplyTitleBar();
        Sidebar.Width = double.NaN;
        Sidebar.HorizontalAlignment = HorizontalAlignment.Stretch;
        Sidebar.IsHitTestVisible = PageHost.IsHitTestVisible = true;
        Sidebar.Opacity = PageHost.Opacity = 1;
        Sidebar.Visibility = _compact ? Visibility.Visible : Visibility.Collapsed;
        PageHost.Visibility = _compact ? Visibility.Collapsed : Visibility.Visible;
        PrimaryNavigation.Visibility = _compact ? Visibility.Collapsed : Visibility.Visible;
        WorkspaceNavigation.Visibility = _compact ? Visibility.Collapsed : Visibility.Visible;
        UpdateNavigation();
        SetCornerRadius(_compact ? SidebarRadius : DashboardRadius);
    }

    private void SetCornerRadius(double radius) =>
        GlassTint.CornerRadius = SolidFallback.CornerRadius = new CornerRadius(radius);

    private sealed record PresentationTransition(RectInt32 From, RectInt32 To, long Started);

    public void SetPin(bool pinned, bool save = true)
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = pinned;
        RailPin.IsChecked = pinned;
        _appearance = _appearance with { Pinned = pinned };
        if (save) _appearance.Save();
    }

    private void ShowNotification(InfoBarSeverity severity, string title, string message)
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => ShowNotification(severity, title, message));
            return;
        }
        if (title == "Energy Saver" && !_appearance.EnergySaverNotifications) return;
        if (_compact || _hidden || AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized })
        {
            if (!EnsureTray()) return;
            _tray?.ShowBalloonTip(4500, title, message,
                severity is InfoBarSeverity.Warning or InfoBarSeverity.Error ? Tray.ToolTipIcon.Warning : Tray.ToolTipIcon.Info);
            return;
        }
        NotificationPopup.Severity = severity;
        NotificationPopup.Title = title;
        NotificationPopup.Message = message;
        NotificationPopup.IsOpen = true;
        _popupFade.Stop();
        if (!_accessibility.HighContrast && !_appearance.ReduceMotion && _uiSettings.AnimationsEnabled)
            _popupFade.Begin();
        _popupTimer.Stop();
        _popupTimer.Start();
    }

    private bool EnsureTray()
    {
        if (_tray is not null) return true;
        try
        {
            Tray.WindowsFormsSynchronizationContext.AutoInstall = false;
            var menu = new Tray.ContextMenuStrip();
            menu.Items.Add("Open dashboard", null, (_, _) => OpenDashboard());
            menu.Items.Add("Open compact sidebar", null, (_, _) => ShowWindow(true));
            _trayAdaptive = (Tray.ToolStripMenuItem)menu.Items.Add("Utility", null);
            foreach (var mode in Enum.GetValues<UtilityMode>())
            {
                _trayAdaptive.DropDownItems.Add(mode.ToString(), null, async (_, _) => await ViewModel.SetUtilityAsync(new(mode)));
            }
            _trayStatus = (Tray.ToolStripMenuItem)menu.Items.Add(ViewModel.EnergySaverStatus);
            _trayStatus.Enabled = false;
            menu.Items.Add("Edit Apps", null, (_, _) => { ShowWindow(false); NavigateToPage("applications"); });
            menu.Items.Add("Settings", null, (_, _) => { ShowWindow(false); NavigateToPage("settings"); });
            menu.Items.Add("Exit utility", null, async (_, _) => await ExitUtilityAsync());
            menu.Opening += (_, _) => UpdateTray();
            _tray = new Tray.NotifyIcon
            {
                Icon = LoadTrayIcon(),
                Text = "Veltrix",
                ContextMenuStrip = menu,
                Visible = true
            };
            _tray.DoubleClick += (_, _) => RestorePresentation();
            _tray.BalloonTipClicked += (_, _) => RestorePresentation();
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return false;
        }
    }

    private System.Drawing.Icon LoadTrayIcon()
    {
        try
        {
            return _trayIcon ??= new System.Drawing.Icon(Path.Combine(
                AppContext.BaseDirectory, "Assets", "Veltrix.ico"), 32, 32);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            return System.Drawing.SystemIcons.Application;
        }
    }

    public void RestorePresentation() => ShowWindow(_compact);

    private void OpenDashboard()
    {
        ShowWindow(false);
        NavigateToPage("dashboard");
    }

    public void HideToTray()
    {
        if (!EnsureTray()) return;
        EndWindowDrag();
        FinishTransition();
        RememberPosition(save: true);
        _hidden = true;
        AppWindow.Hide();
        UpdateRefreshInterval();
    }

    private void ShowWindow(bool compact)
    {
        var wasHidden = _hidden || AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        _hidden = false;
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        SetCompact(compact, animate: !wasHidden);
        if (_transition is null) FitToCurrentDisplay();
        if (!compact && PageHost.Content is null) NavigateToPage("dashboard");
        Activate();
        UpdateRefreshInterval();
        _ = RefreshStatusAsync();
    }

    private void UpdateRefreshInterval()
    {
        if (!_loaded) return;
        var interval = _hidden || AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized }
            ? TimeSpan.FromSeconds(8) : TimeSpan.FromSeconds(1);
        if (_refreshTimer.IsEnabled && _refreshTimer.Interval == interval) return;
        _refreshTimer.Stop();
        _refreshTimer.Interval = interval;
        _refreshTimer.Start();
    }

    private async Task RefreshStatusAsync()
    {
        if (ViewModel.RefreshCommand.IsRunning) return;
        await ViewModel.RefreshCommand.ExecuteAsync(null);
        UpdateTray();
    }

    private void UpdateTray()
    {
        if (_tray is null || _trayAdaptive is null || _trayStatus is null) return;
        _trayStatus.Text = ViewModel.EnergySaverStatus;
        _trayAdaptive.Text = ViewModel.UtilityLabel;
        _trayAdaptive.Enabled = ViewModel.CanChangeUtility;
    }

    private void Expand_Click(object sender, RoutedEventArgs e)
    {
        SetCompact(false);
    }
    private void Compact_Click(object sender, RoutedEventArgs e) => SetCompact(true);
    private void Tray_Click(object sender, RoutedEventArgs e) => HideToTray();
    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.Minimize();
    }

    private void CloseWindow_Click(object sender, RoutedEventArgs e)
    {
        if (_appearance.KeepInTray && EnsureTray()) HideToTray();
        else Close();
    }
    private void RailPin_Click(object sender, RoutedEventArgs e) => SetPin(RailPin.IsChecked == true);
    private void ExpandedOptions_Opening(object sender, object e) => ExpandedPin.IsChecked = _appearance.Pinned;
    private void ExpandedPin_Click(object sender, RoutedEventArgs e) => SetPin(ExpandedPin.IsChecked == true);
    private async void RailAdaptive_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.SetAutomationEnabledAsync(RailAdaptive.IsChecked == true);
        RailAdaptive.IsChecked = ViewModel.AutomationEnabled;
        await RefreshStatusAsync();
    }
    private void RailPage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string page }) return;
        NavigateToPage(page);
    }

    private void Sidebar_SizeChanged(object sender, SizeChangedEventArgs e) =>
        RailLayout.MinHeight = Math.Max(0, e.NewSize.Height);

    private void RailFlyout_Opening(object sender, object e)
    {
        if (sender is not Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase flyout) return;
        var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest);
        if (display is null) return;
        var center = AppWindow.Position.X + AppWindow.Size.Width / 2;
        flyout.Placement = center < display.WorkArea.X + display.WorkArea.Width / 2
            ? Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Right
            : Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Left;
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_tabHistory.Count == 0) return;
        var previous = _tabHistory[^1];
        if (NavigateToLocation(previous, recordHistory: false))
        {
            _tabHistory.RemoveAt(_tabHistory.Count - 1);
            UpdateNavigation();
        }
    }

    public void NavigateToPage(string destination, string? parameter = null) =>
        NavigateToLocation(new(destination, parameter), recordHistory: true);

    private bool NavigateToLocation(NavigationLocation location, bool recordHistory)
    {
        if (_destination != location)
        {
            try
            {
                var mode = location.Parameter ?? location.Route;
                Page? page = location.Route switch
                {
                    "activity" => new ActivityPage(),
                    "telemetry" or "cpu" or "gpu" or "battery" or "cooling" => new TelemetryPage(mode),
                    "settings" => new SettingsPage(),
                    "applications" => _applicationsPage ??= new ApplicationsPage(),
                    "energy-saver" => new EnergySaverPage(),
                    "diagnostics" => new DiagnosticsPage(),
                    "display" or "audio" or "power-controls" => new PowerControlsPage(location.Route),
                    "dashboard" => new DashboardPage(),
                    _ => null
                };
                if (page is null) return false;
                FinishTransition();
                PageHost.Content = page;
            }
            catch (Exception ex)
            {
                LocalDiagnosticLog.Write("ui-startup-error.log", "Open tab", ex);
                _notifications.ShowError("Could not open this tab", ex.Message);
                return false;
            }
            if (recordHistory && _destination is { } previous)
            {
                if (_tabHistory.Count == 12) _tabHistory.RemoveAt(0);
                _tabHistory.Add(previous);
            }
            _destination = location;
        }
        if (_compact) SetCompact(false, animate: false);
        UpdateNavigation();
        return true;
    }

    private void UpdateNavigation()
    {
        var destination = _destination?.Route switch
        {
            "cpu" or "gpu" or "battery" => "telemetry",
            "power-controls" => "energy-saver",
            { } route => route,
            _ => "dashboard"
        };
        BackButton.Visibility = _tabHistory.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        var selected = (Style)WindowRoot.Resources["SelectedNavButtonStyle"];
        var normal = (Style)WindowRoot.Resources["NavButtonStyle"];
        foreach (var button in WorkspaceLinks.Children.Concat(WorkspaceFooter.Children).OfType<Button>().Where(button => button.Tag is string))
            button.Style = (string)button.Tag == destination ? selected : normal;
        UpdateConnectionNotice();
    }

    private void UpdateConnectionNotice()
    {
        var safeMode = ViewModel.IsConnected && ViewModel.AgentSafeMode;
        TabConnectionNotice.Visibility = !_compact && _transition is null && (safeMode ||
            _destination?.Route is not (null or "dashboard" or "diagnostics") && !ViewModel.IsConnected)
            ? Visibility.Visible : Visibility.Collapsed;
        SafeModeDetails.Visibility = StartNormalOperation.Visibility = safeMode ? Visibility.Visible : Visibility.Collapsed;
        ConnectionDiagnostics.Visibility = safeMode ? Visibility.Collapsed : Visibility.Visible;
        ModeSwitchDetails.Visibility = safeMode && !string.IsNullOrWhiteSpace(ViewModel.ModeSwitchStatus)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void WorkspaceToggle_Click(object sender, RoutedEventArgs e)
    {
        _workspaceLabels = !_workspaceLabels;
        UpdateWorkspaceNavigation();
    }

    private void InitializeWorkspaceNavigation()
    {
        foreach (var (name, route, glyph, footer) in new[]
        {
            ("Home", "dashboard", "\uE80F", false), ("Edit Apps", "applications", "\uECAA", false),
            ("Performance", "telemetry", "\uE9D9", false), ("Power", "energy-saver", "\uE8BE", false),
            ("Display", "display", "\uE7F4", false), ("Audio", "audio", "\uE767", false), ("Cooling", "cooling", "\uE9CA", false),
            ("Settings", "settings", "\uE713", true), ("Diagnostics", "diagnostics", "\uE946", true)
        })
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children =
            {
                new FontIcon { Glyph = glyph, FontSize = 15 }, new TextBlock { Text = name }
            } };
            var button = new Button { Tag = route, Content = content, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(7) };
            ToolTipService.SetToolTip(button, name);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
            button.Click += RailPage_Click;
            if (route == "cooling")
                button.SetBinding(UIElement.VisibilityProperty, new Microsoft.UI.Xaml.Data.Binding
                { Source = ViewModel, Path = new PropertyPath(nameof(MainViewModel.CoolingVisibility)) });
            (footer ? WorkspaceFooter : WorkspaceLinks).Children.Add(button);
        }
    }

    private void UpdateWorkspaceNavigation()
    {
        var expand = _workspaceLabels && WindowRoot.ActualWidth >= 670;
        WorkspaceNavigation.Width = expand ? 167 : 54;
        WorkspaceTitle.Visibility = WorkspaceStatus.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        foreach (var button in WorkspaceLinks.Children.Concat(WorkspaceFooter.Children).OfType<Button>())
            if (button.Content is StackPanel panel)
                panel.Children[1].Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
    }

    private sealed record NavigationLocation(string Route, string? Parameter);
}
