using Veltrix.UI.ViewModels;
using Veltrix.UI.Services;
using Veltrix.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Veltrix.UI.Views;

public sealed partial class DashboardPage : Page
{
    public MainViewModel ViewModel { get; }
    private DiscoveredApplication? _iconApplication;
    private IReadOnlyList<DiscoveredApplication> _tiledWindows = [];
    private readonly Queue<SystemState> _trend = new();
    private readonly MainWindow _window = App.Current.Services.GetRequiredService<MainWindow>();
    private int _metricColumns;
    private readonly IIpcClient _ipc = App.Current.Services.GetRequiredService<IIpcClient>();
    private bool _inventoryLoaded;
    private long _batteryReadAfter;

    public DashboardPage()
    {
        ViewModel = App.Current.Services.GetRequiredService<MainViewModel>();
        InitializeComponent();
        Loaded += DashboardPage_Loaded;
        Unloaded += (_, _) =>
        {
            ViewModel.PropertyChanged -= AppChanged;
            _iconApplication = null;
            _tiledWindows = [];
            ForegroundIcon.Source = null;
            FallbackIcon.Visibility = Visibility.Visible;
        };
    }

    private async void DashboardPage_Loaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= AppChanged;
        ViewModel.PropertyChanged += AppChanged;
        CaptureTrend();
        await RefreshAppIconAsync();
        await LoadHardwareNamesAsync();
    }

    private async void AppChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.Application)) await RefreshAppIconAsync();
        if (e.PropertyName == nameof(MainViewModel.IsConnected)) await LoadHardwareNamesAsync();
        if (e.PropertyName is nameof(MainViewModel.Sample) or nameof(MainViewModel.IsConnected)) CaptureTrend();
    }

    private void CaptureTrend()
    {
        if (!_window.IsDashboardVisible) return;
        if (ViewModel.Sample is { } sample && ViewModel.IsConnected &&
            (_trend.Count == 0 || _trend.Last().Timestamp < sample.Timestamp))
        {
            _trend.Enqueue(sample);
            while (_trend.Count > 320 || _trend.Peek().Timestamp < sample.Timestamp.AddMinutes(-5)) _trend.Dequeue();
        }
        var current = ViewModel.IsConnected ? ViewModel.Sample : null;
        CpuDetail.Text = current is { ProcessorCount: > 0 } ? $"{current.ProcessorCount} logical processors" : "";
        MemoryPercent.Text = current is { TotalMemoryBytes: > 0 } memory ? $"{memory.MemoryPressurePercent:0}%" : "—";
        MemoryAvailable.Text = current is { TotalMemoryBytes: > 0 } reading ? $"{reading.AvailableMemoryBytes / 1073741824d:F1} GiB available" : "";
        MemoryAvailable.Visibility = MemoryAvailable.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (Environment.TickCount64 >= _batteryReadAfter)
        {
            _batteryReadAfter = Environment.TickCount64 + 15_000;
            BatteryDetails.Text = BatteryReadout.Read();
            BatteryDetails.Visibility = BatteryDetails.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        var window = current is null ? [] : _trend.TakeLast(40).ToArray();
        UpdateSpark(CpuSpark, window, value => value.CpuUsagePercent >= 0 ? value.CpuUsagePercent : null);
        UpdateSpark(GpuSpark, window, value => value.GpuUsagePercent);
        RenderTrend();
    }

    private static void UpdateSpark(TrendChart chart, SystemState[] samples, Func<SystemState, double?> select)
    {
        var values = samples.Select(select).ToArray();
        var hasData = values.Any(value => value.HasValue);
        chart.Visibility = hasData ? Visibility.Visible : Visibility.Collapsed;
        chart.Data = hasData ? new(samples.Select(sample => sample.Timestamp).ToArray(), values, 0, 100, "", "", "HH:mm:ss", Unit: "%") : null;
    }

    private async Task LoadHardwareNamesAsync()
    {
        if (_inventoryLoaded || !ViewModel.IsConnected) return;
        var (catalog, _) = await _ipc.GetApplicationsAsync();
        if (!IsLoaded || catalog?.Hardware is not { } hardware) return;
        var processor = hardware.Devices.FirstOrDefault(device => device.Category == "Processor");
        if (processor is not null) ToolTipService.SetToolTip(CpuCard, $"{processor.Name}\n{processor.Detail}".Trim());
        var names = hardware.Devices.Where(device => device.Category == "Graphics").Select(device => device.Name).Distinct().ToArray();
        GpuName.Text = names.Length switch { 0 => "", 1 => names[0], _ => $"{names.Length} adapters" };
        if (names.Length > 0) ToolTipService.SetToolTip(GpuName, string.Join(Environment.NewLine, names));
        _inventoryLoaded = true;
    }

    private void TrendChanged(object sender, SelectionChangedEventArgs e) => RenderTrend();

    private void Viewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // The frame can be narrower than the window, especially with the navigation labels open.
        OverviewContent.Width = Math.Max(0, e.NewSize.Width);
    }

    private void Metrics_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var columns = e.NewSize.Width switch { >= 620 => 4, >= 300 => 2, _ => 1 };
        if (_metricColumns == columns) return;
        _metricColumns = columns;

        Metrics.ColumnDefinitions.Clear();
        for (int column = 0; column < columns; column++)
            Metrics.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var cards = new[] { CpuCard, GpuCard, MemoryCard, BatteryCard };
        Metrics.RowDefinitions.Clear();
        for (int row = 0; row < cards.Length / columns; row++)
            Metrics.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int index = 0; index < cards.Length; index++)
        {
            Grid.SetRow(cards[index], index / columns);
            Grid.SetColumn(cards[index], index % columns);
        }
    }

    private void RenderTrend()
    {
        if (ActivityChart is null || TrendMetric is null || TrendRange is null || TrendStatus is null || !_window.IsDashboardVisible) return;
        var minutes = TrendRange.SelectedIndex == 1 ? 5 : 1;
        var isLive = ViewModel.IsConnected && !ViewModel.AgentSafeMode && ViewModel.Utility.Mode != UtilityMode.Disabled;
        var end = !isLive && _trend.Count > 0 ? _trend.Last().Timestamp : DateTimeOffset.UtcNow;
        var samples = _trend.Where(sample => sample.Timestamp >= end.AddMinutes(-minutes)).ToArray();
        var metric = TrendMetric.SelectedIndex;
        var throughput = metric >= 3;
        var values = samples.Select(sample => metric switch
        {
            1 => sample.GpuUsagePercent,
            2 => sample.TotalMemoryBytes > 0 ? sample.MemoryPressurePercent : null,
            3 => sample.DiskBytesPerSecond / 1024,
            4 => sample.NetworkBytesPerSecond / 1024,
            _ => sample.CpuUsagePercent >= 0 ? sample.CpuUsagePercent : (double?)null
        }).ToArray();
        var count = values.Count(value => value.HasValue);
        var unit = throughput ? " KiB/s" : "%";
        ActivityChart.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
        TrendStatus.Text = isLive
            ? count == 0 ? samples.Length == 0 ? "Waiting for telemetry" : metric == 1 ? ViewModel.GpuDetail : "This reading is unavailable"
                : values[^1] is double latest ? $"{latest:0.#}{unit}" : "Latest reading unavailable"
            : count == 0 ? ViewModel.IsConnected ? "Telemetry paused" : "Telemetry is unavailable until the agent connects."
                : $"Last recorded at {samples[^1].Timestamp.ToLocalTime():t} · {(ViewModel.IsConnected ? "Telemetry paused" : "Agent disconnected")}";
        var maximum = throughput ? Math.Max(1, values.Max() ?? 0) : 100;
        ActivityChart.Data = count == 0 ? null : new(samples.Select(sample => sample.Timestamp).ToArray(),
            values, 0, maximum, $"0{unit}", $"{maximum:0.#}{unit}", "HH:mm:ss", Unit: unit);
    }

    private async Task RefreshAppIconAsync()
    {
        var authentication = ViewModel.Application?.Authentication;
        LockStatus.Text = authentication ?? "";
        LockStatus.Visibility = string.IsNullOrWhiteSpace(authentication) ? Visibility.Collapsed : Visibility.Visible;
        var participants = ViewModel.Application?.TiledWindows ?? [];
        if (!participants.SequenceEqual(_tiledWindows))
        {
            _tiledWindows = participants;
            TiledIcons.Children.Clear();
            TiledSummary.Visibility = participants.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            TiledCount.Text = $"{participants.Count} tiled windows";
            foreach (var participant in participants)
            {
                var participantIcon = await ApplicationIcons.LoadAsync(participant);
                if (!ReferenceEquals(_tiledWindows, participants) || !IsLoaded) return;
                if (participantIcon is null) continue;
                var image = new Image { Source = participantIcon, Width = 18, Height = 18 };
                AutomationProperties.SetName(image, participant.Name);
                ToolTipService.SetToolTip(image, participant.Name);
                TiledIcons.Children.Add(image);
            }
        }
        var app = ViewModel.Application?.Application;
        if (app == _iconApplication) return;
        _iconApplication = app;
        ForegroundIcon.Source = null;
        FallbackIcon.Glyph = app?.Kind is "desktop" or "sharing" ? "\uE7F4" : "\uE737";
        FallbackIcon.Visibility = Visibility.Visible;
        if (app is null) return;
        var icon = await ApplicationIcons.LoadAsync(app);
        if (IsLoaded && _iconApplication == app)
        {
            ForegroundIcon.Source = icon;
            FallbackIcon.Visibility = icon is null ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
