using Veltrix.UI.Services;
using Veltrix.UI.ViewModels;
using Veltrix.UI.Views;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Windows.AppLifecycle;
using Microsoft.UI.Xaml;
using System;
using System.Runtime.InteropServices;
using Veltrix.Core.Models;
using Microsoft.UI.Xaml.Controls;

namespace Veltrix.UI;

/// <summary>
/// Provides application-specific behavior to supplement the default Application class.
/// </summary>
public partial class App : Application
{
    private AppInstance? _instance;
    private MainWindow? _mainWindow;
    private Window? _recoveryWindow;
    private readonly Exception? _initializationError;
    public IHost Host { get; private set; } = null!;

    public static new App Current => (App)Application.Current;

    public IServiceProvider Services => Host.Services;

    public App()
    {
        UnhandledException += (_, e) => LocalDiagnosticLog.Write("ui-startup-error.log", "Dashboard exception", e.Exception);
        try { InitializeComponent(); }
        catch (Exception ex) { _initializationError = ex; }
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            if (_initializationError is not null) throw new InvalidOperationException("The dashboard resources could not load.", _initializationError);
            await OpenDashboardAsync();
        }
        catch (Exception ex)
        {
            LocalDiagnosticLog.Write("ui-startup-error.log", "Dashboard startup", ex);
            ShowRecoveryWindow();
        }
    }

    private async Task OpenDashboardAsync()
    {
        var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        _instance = AppInstance.FindOrRegisterForKey("AdaptiveComputing.Desktop");
        if (!_instance.IsCurrent)
        {
            try
            {
                AllowSetForegroundWindow(_instance.ProcessId);
                await _instance.RedirectActivationToAsync(activation);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
            finally
            {
                Exit();
            }
            return;
        }

        var dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        _instance.Activated += (_, _) => dispatcher.TryEnqueue(() =>
        {
            if (_mainWindow is { } dashboard) dashboard.RestorePresentation();
            else _recoveryWindow?.Activate();
        });

        Host = CreateHostBuilder().Build();
        await Host.StartAsync();

        var window = Services.GetRequiredService<MainWindow>();
        _mainWindow = window;
        window.Closed += (_, _) =>
        {
            _mainWindow = null;
            _instance.UnregisterKey();
        };
        var arguments = Environment.GetCommandLineArgs();
        if (arguments.Contains("--sidebar", StringComparer.OrdinalIgnoreCase))
            window.StartupPresentationOverride = 1;
        else if (arguments.Contains("--tray", StringComparer.OrdinalIgnoreCase))
            window.StartupPresentationOverride = 2;
        else if (arguments.Contains("--minimized", StringComparer.OrdinalIgnoreCase))
            window.StartupPresentationOverride = 3;
        window.Activate();
    }

    private void ShowRecoveryWindow()
    {
        _recoveryWindow = new Window
        {
            Title = "Veltrix Recovery",
            Content = new StackPanel
            {
                Padding = new Thickness(24),
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = "The dashboard could not start.", FontSize = 20 },
                    new TextBlock
                    {
                        Text = "Run the Doctor command from the recovery script. The startup error is saved in the local Veltrix diagnostic log.",
                        TextWrapping = TextWrapping.Wrap
                    }
                }
            }
        };
        _recoveryWindow.Closed += (_, _) => _instance?.UnregisterKey();
        _recoveryWindow.Activate();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);

    private IHostBuilder CreateHostBuilder()
    {
        return Microsoft.Extensions.Hosting.Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration(config =>
            {
                config.SetBasePath(AppContext.BaseDirectory)
                    .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true)
                    .AddEnvironmentVariables("ADAPTIVE_")
                    .AddEnvironmentVariables("VELTRIX_");
            })
            .ConfigureServices((context, services) =>
            {
                // ViewModels
                services.AddSingleton<MainViewModel>();
                services.AddSingleton<SettingsViewModel>();
                services.AddSingleton<ActivityViewModel>();
                services.AddSingleton<TelemetryViewModel>();

                // Views
                services.AddSingleton<MainWindow>();
                services.AddSingleton<SettingsPage>();
                services.AddSingleton<ActivityPage>();
                services.AddSingleton<TelemetryPage>();

                // Services
                services.AddSingleton<IIpcClient, IpcClient>();
                services.AddSingleton<IPreferencesService, PreferencesService>();
                services.AddSingleton<NotificationService>();
                services.AddSingleton<INotificationService>(sp => sp.GetRequiredService<NotificationService>());
            });
    }
}
