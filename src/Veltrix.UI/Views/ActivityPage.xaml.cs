using Veltrix.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;

namespace Veltrix.UI.Views;

public sealed partial class ActivityPage : Page
{
    public ActivityViewModel ViewModel { get; }

    public ActivityPage()
    {
        ViewModel = App.Current.Services.GetRequiredService<ActivityViewModel>();
        InitializeComponent();
        Loaded += ActivityPage_Loaded;
        Unloaded += (_, _) => ViewModel.Leave();
    }

    private async void ActivityPage_Loaded(object sender, RoutedEventArgs e)
    {
        await ViewModel.InitializeAsync();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        _ = ViewModel.RefreshAsync();
    }
}
