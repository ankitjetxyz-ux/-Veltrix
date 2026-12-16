using Veltrix.Core;
using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Veltrix.Core.Capabilities;
using Veltrix.Core.Capabilities.Adapters;
using Veltrix.Core.Capabilities.Windows;
using Veltrix.Service.Hosting;
using Veltrix.Service.Ipc;
using Veltrix.Service.Monitoring;
using Veltrix.Service.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using System.Diagnostics;

if (args is ["system-control", .. var command])
{
    Environment.ExitCode = await PowerDiagnostics.RunAsync(command);
    return;
}

if (args is ["deployment-info" or "agent-status" or "agent-stop" or "update-startup-path" or "agent-report"])
{
    Environment.ExitCode = await AgentCommands.RunAsync(args[0]);
    return;
}

if (args.Contains("--background")) AgentStartup.FreeConsole();
try
{
    using var process = Process.GetCurrentProcess();
    if (process.SessionId == 0 || !Environment.UserInteractive)
        throw new InvalidOperationException("Start the agent from the signed-in Windows desktop. It cannot run as a Session 0 service.");
    using var instance = new Mutex(false, AgentProtocol.InstanceMutexName, out var firstInstance);
    if (!firstInstance)
    {
        Console.Error.WriteLine("An Veltrix agent is already running in this Windows session.");
        Environment.ExitCode = 2;
        return;
    }

    await RunAgentAsync(args, args.Contains("--safe-mode", StringComparer.OrdinalIgnoreCase));
}
catch (Exception ex)
{
    AgentStartup.WriteStartupError(ex);
    Console.Error.WriteLine(ex);
    Environment.ExitCode = 1;
}

static async Task RunAgentAsync(string[] args, bool safeMode)
{

    var builder = Host.CreateApplicationBuilder(args);

    // Configuration
    builder.Configuration
        .SetBasePath(AppContext.BaseDirectory)
        .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true)
        .AddJsonFile($"appsettings.{builder.Environment.EnvironmentName}.json", optional: true)
        .AddEnvironmentVariables("ADAPTIVE_")
        .AddEnvironmentVariables("VELTRIX_")
        .AddCommandLine(args);

    // Logging
    builder.Logging.ClearProviders();

    builder.Logging.AddConsole();
    builder.Logging.AddProvider(new AgentLogger());
    builder.Logging.AddFilter("Microsoft", LogLevel.Warning);
    builder.Logging.AddFilter("System", LogLevel.Warning);

    // Services

    builder.Services.AddSingleton<OemAdapterRegistry>();
    builder.Services.AddSingleton<ITelemetryCapability, WindowsTelemetryCapability>();
    builder.Services.AddSingleton<WindowsPowerPolicyCapability>();
    builder.Services.AddSingleton<IPowerPolicyCapability>(sp => sp.GetRequiredService<WindowsPowerPolicyCapability>());
    builder.Services.AddSingleton<EnergySaverSession>();
    builder.Services.AddSingleton<IPanelBrightnessProvider, WindowsPanelBrightnessProvider>();
    builder.Services.AddSingleton<WindowsDisplayCapability>();
    builder.Services.AddSingleton<IDisplayCapability>(sp => sp.GetRequiredService<WindowsDisplayCapability>());
    builder.Services.AddSingleton<IBackgroundCapability, WindowsBackgroundCapability>();

    // Register capabilities with registry
    builder.Services.AddSingleton<ICapabilityRegistry>(sp =>
    {
        var registry = new CapabilityRegistry(sp.GetRequiredService<ILogger<CapabilityRegistry>>());
        registry.Register(sp.GetRequiredService<ITelemetryCapability>());
        registry.Register(sp.GetRequiredService<IPowerPolicyCapability>());
        registry.Register(sp.GetRequiredService<IDisplayCapability>());
        registry.Register(sp.GetRequiredService<IBackgroundCapability>());
        return registry;
    });

    // State management
    builder.Services.AddSingleton<SqliteStateStore>();
    builder.Services.AddSingleton<IStateStore>(sp => sp.GetRequiredService<SqliteStateStore>());
    builder.Services.AddSingleton<IAuditLogger>(sp => sp.GetRequiredService<SqliteStateStore>());

    // Monitoring and coordination
    builder.Services.AddOptions<MonitoringOptions>()
        .BindConfiguration(nameof(MonitoringOptions))
        .Validate(o => o.MonitoringInterval > TimeSpan.Zero && o.TelemetryInterval > TimeSpan.Zero)
        .ValidateOnStart();
    builder.Services.Configure<IpcOptions>(builder.Configuration.GetSection(nameof(IpcOptions)));
    builder.Services.Configure<StateStoreOptions>(builder.Configuration.GetSection(nameof(StateStoreOptions)));
    var runtime = new AgentRuntime(safeMode);
    builder.Services.AddSingleton(runtime);
    if (!safeMode) builder.Services.AddHostedService<CapabilityInitializationService>();
    builder.Services.AddSingleton<ApplicationProfileStore>();
    builder.Services.AddSingleton<WindowsApplications>();
    builder.Services.AddSingleton<ApplicationAuthentication>();
    builder.Services.AddSingleton<ApplicationExecutionBridge>();
    builder.Services.AddSingleton<ApplicationAutomation>();
    if (!safeMode) builder.Services.AddHostedService(sp => sp.GetRequiredService<ApplicationAutomation>());
    builder.Services.AddSingleton<MonitoringService>();
    if (!safeMode) builder.Services.AddHostedService(sp => sp.GetRequiredService<MonitoringService>());
    builder.Services.AddHostedService<IpcServerService>();

    using var host = builder.Build();
    try
    {
        _ = host.Services.GetRequiredService<ApplicationProfileStore>().Current;
        _ = await host.Services.GetRequiredService<IStateStore>().LoadPreferencesAsync();
    }
    catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
    {
        var error = new InvalidOperationException("Saved configuration is unreadable. Preserve state.db and use safe mode to diagnose it.", ex);
        if (!safeMode) throw error;
        runtime.ConfigurationError = error.Message;
        AgentStartup.WriteStartupError(error);
    }
    await host.StartAsync();
    await host.WaitForShutdownAsync();
    if (!safeMode && host.Services.GetRequiredService<ApplicationAutomation>().ExecuteTask?.Exception is { } failure)
        throw failure.GetBaseException();
}
