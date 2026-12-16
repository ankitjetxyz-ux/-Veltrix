using Veltrix.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using System;

namespace Veltrix.UI.Views;

public sealed partial class TelemetryPage : Page
{
    public TelemetryViewModel ViewModel { get; }

    public TelemetryPage() : this("telemetry") { }

    public TelemetryPage(string mode)
    {
        ViewModel = App.Current.Services.GetRequiredService<TelemetryViewModel>();
        InitializeComponent();
        Loaded += TelemetryPage_Loaded;
        Unloaded += (_, _) => ViewModel.Leave();
        var (title, value, detail, metric) = mode switch
        {
            "cpu" => ("Processor", nameof(MainViewModel.CpuLabel), null, 0),
            "gpu" => ("Graphics", nameof(MainViewModel.GpuLabel), nameof(MainViewModel.GpuDetail), 1),
            "battery" => ("Battery", nameof(MainViewModel.BatteryLabel), nameof(MainViewModel.EnergySaverStatus), 3),
            "cooling" => ("Cooling", nameof(MainViewModel.ThermalReading), null, 4),
            _ => ("Performance", null, null, ViewModel.MetricIndex)
        };
        var main = App.Current.Services.GetRequiredService<MainViewModel>();
        TelemetryTitle.Text = title;
        var canReadThermal = mode == "cooling" || main.CoolingVisibility == Visibility.Visible;
        ThermalMetric.Visibility = canReadThermal ? Visibility.Visible : Visibility.Collapsed;
        ViewModel.MetricIndex = metric == 4 && !canReadThermal ? 0 : metric;
        BindReading(LiveReading, value);
        BindReading(LiveDetail, detail);

        void BindReading(TextBlock block, string? property)
        {
            block.Visibility = property is null ? Visibility.Collapsed : Visibility.Visible;
            if (property is not null)
                block.SetBinding(TextBlock.TextProperty, new Binding { Source = main, Path = new PropertyPath(property) });
        }
    }

    private async void TelemetryPage_Loaded(object sender, RoutedEventArgs e)
    {
        await ViewModel.EnterAsync();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        _ = ViewModel.RefreshAsync();
    }
}
