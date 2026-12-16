namespace Veltrix.UI.ViewModels;

using Veltrix.Core.Models;
using Veltrix.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using Veltrix.UI.Views;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;

public sealed partial class TelemetryViewModel(IIpcClient ipc, ILogger<TelemetryViewModel> logger) : ObservableObject
{
    private IReadOnlyList<TelemetrySnapshot> _samples = [];
    private CancellationTokenSource? _load;
    private bool _visible;

    [ObservableProperty] private string _historyStatus = "";
    [ObservableProperty] private string _metricStatus = "";
    [ObservableProperty] private int _rangeIndex = 1;
    [ObservableProperty] private int _metricIndex;
    [ObservableProperty] private Visibility _chartVisibility = Visibility.Collapsed;
    [ObservableProperty] private TrendChartData? _chartData;

    public Task EnterAsync()
    {
        _visible = true;
        return RefreshAsync();
    }

    public void Leave()
    {
        _visible = false;
        _load?.Cancel();
    }

    public async Task RefreshAsync()
    {
        if (!_visible) return;
        _load?.Cancel();
        using var load = new CancellationTokenSource();
        _load = load;
        HistoryStatus = "Loading telemetry…";
        var range = RangeIndex switch { 0 => TimeSpan.FromHours(1), 2 => TimeSpan.FromDays(7), _ => TimeSpan.FromDays(1) };
        try
        {
            var samples = await ipc.GetTelemetryAsync(DateTimeOffset.UtcNow - range, 500, load.Token);
            if (load.IsCancellationRequested) return;
            _samples = samples.OrderBy(item => item.Timestamp).ToArray();
            HistoryStatus = _samples.Count == 0 ? "No telemetry has been recorded for this range." :
                $"{_samples[0].Timestamp.ToLocalTime():g} to {_samples[^1].Timestamp.ToLocalTime():g}";
            Render();
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (load.IsCancellationRequested) return;
            logger.LogWarning(ex, "Could not load telemetry history");
            HistoryStatus = _samples.Count == 0 ? ex.Message : $"Showing the last loaded readings. {ex.Message}";
        }
        finally { if (ReferenceEquals(_load, load)) _load = null; }
    }

    partial void OnRangeIndexChanged(int value) { if (_visible && value >= 0) _ = RefreshAsync(); }
    partial void OnMetricIndexChanged(int value) => Render();

    private void Render()
    {
        ChartVisibility = Visibility.Collapsed;
        ChartData = null;
        MetricStatus = "";
        if (_samples.Count == 0) return;
        bool thermal = MetricIndex == 4;
        bool throughput = MetricIndex is 5 or 6;
        var values = _samples.Select(Value).ToArray();
        if (!values.Any(value => value.HasValue))
        {
            MetricStatus = "No readings are available for this metric in the selected history.";
            return;
        }
        var unit = thermal ? "" : throughput ? " KiB/s" : "%";
        double minimum = thermal ? (int)ThermalState.Cool : 0;
        double maximum = thermal ? (int)ThermalState.Critical : throughput ? Math.Max(1, values.Max() ?? 0) : 100;
        ChartData = new(_samples.Select(sample => sample.Timestamp).ToArray(), values, minimum, maximum,
            thermal ? "Cool" : $"0{unit}", thermal ? "Critical" : $"{maximum:0.#}{unit}",
            RangeIndex == 0 ? "HH:mm" : "ddd HH:mm", thermal, unit);
        ChartVisibility = Visibility.Visible;
    }

    private double? Value(TelemetrySnapshot sample) => MetricIndex switch
    {
        1 => Percent(sample.GpuUsagePercent),
        2 => Percent(sample.MemoryPressurePercent),
        3 => Percent(sample.BatteryPercent),
        4 => sample.ThermalState is ThermalState.Cool or ThermalState.Warm or ThermalState.Hot or ThermalState.Critical
            ? (int)sample.ThermalState : null,
        5 => sample.ReadMetric(nameof(SystemState.DiskBytesPerSecond)) / 1024,
        6 => sample.ReadMetric(nameof(SystemState.NetworkBytesPerSecond)) / 1024,
        _ => Percent(sample.CpuUsagePercent)
    };

    private static double? Percent(double? value) => value is >= 0 and <= 100 ? value : null;
}
