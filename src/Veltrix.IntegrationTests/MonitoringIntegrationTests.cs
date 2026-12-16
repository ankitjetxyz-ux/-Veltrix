namespace Veltrix.IntegrationTests;

using Veltrix.Core.Capabilities;
using Veltrix.Core.Capabilities.Windows;
using Veltrix.Core.DecisionEngine;
using Veltrix.Core.DecisionEngine.Strategies;
using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Veltrix.Service.Monitoring;
using Veltrix.Service.State;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

public class MonitoringIntegrationTests : IAsyncLifetime
{
    private ServiceProvider _services = null!;
    private readonly string _databaseDirectory = Path.Combine(Path.GetTempPath(), "acu-" + Guid.NewGuid().ToString("N"));

    public Task InitializeAsync()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging(b => b.AddConsole().SetMinimumLevel(LogLevel.Debug));

        serviceCollection.AddSingleton<ITelemetryCapability, WindowsTelemetryCapability>();
        serviceCollection.AddSingleton<IPowerPolicyCapability, WindowsPowerPolicyCapability>();
        serviceCollection.AddSingleton<IDisplayCapability, WindowsDisplayCapability>();
        serviceCollection.AddSingleton<IBackgroundCapability, WindowsBackgroundCapability>();

        serviceCollection.AddSingleton<ICapabilityRegistry>(sp =>
        {
            var registry = new CapabilityRegistry(sp.GetRequiredService<ILogger<CapabilityRegistry>>());
            registry.Register(sp.GetRequiredService<ITelemetryCapability>());
            registry.Register(sp.GetRequiredService<IPowerPolicyCapability>());
            registry.Register(sp.GetRequiredService<IDisplayCapability>());
            registry.Register(sp.GetRequiredService<IBackgroundCapability>());
            return registry;
        });

        serviceCollection.AddSingleton<IPolicyValidator, PolicyValidator>();
        serviceCollection.AddSingleton<IActivityStrategy, ReadingStrategy>();
        serviceCollection.AddSingleton<IActivityStrategy, VideoStrategy>();
        serviceCollection.AddSingleton<IActivityStrategy, SocialStrategy>();
        serviceCollection.AddSingleton<IActivityStrategy, CodingStrategy>();
        serviceCollection.AddSingleton<IActivityStrategy, CompilationStrategy>();
        serviceCollection.AddSingleton<IActivityStrategy, AiInferenceStrategy>();
        serviceCollection.AddSingleton<IActivityStrategy, GamingStrategy>();
        serviceCollection.AddSingleton<IActivityStrategy, IdleStrategy>();
        serviceCollection.AddSingleton<IDecisionEngine, DecisionEngine>();

        serviceCollection.AddSingleton(Options.Create(new StateStoreOptions { DatabasePath = _databaseDirectory }));
        serviceCollection.AddSingleton<SqliteStateStore>();
        serviceCollection.AddSingleton<IStateStore>(sp => sp.GetRequiredService<SqliteStateStore>());
        serviceCollection.AddSingleton<IAuditLogger>(sp => sp.GetRequiredService<SqliteStateStore>());
        serviceCollection.AddSingleton<ActivityDetector>();

        serviceCollection.AddSingleton(Options.Create(new MonitoringOptions
        {
            MonitoringInterval = TimeSpan.FromSeconds(1),
            TelemetryInterval = TimeSpan.FromSeconds(5)
        }));

        serviceCollection.AddSingleton<MonitoringService>();

        _services = serviceCollection.BuildServiceProvider();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
    }

    [Fact]
    public async Task MonitoringService_CompletesCycle()
    {
        // Arrange
        var service = _services.GetRequiredService<MonitoringService>();
        var registry = _services.GetRequiredService<ICapabilityRegistry>();
        await registry.RefreshAllAsync();

        await service.StartAsync(CancellationToken.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            while (service.Latest is null)
                await Task.Delay(50, timeout.Token);

            service.Latest.Decision.Applied.Should().BeFalse();
            service.Latest.State.Timestamp.Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromSeconds(5));
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task StateStore_PersistsAcrossServiceLifetime()
    {
        // Arrange
        var stateStore = _services.GetRequiredService<IStateStore>();
        var prefs = UserPreferences.Default with { AutomationEnabled = false, MinBatteryForPerformance = 25 };

        // Act
        await stateStore.SavePreferencesAsync(prefs);

        // Simulate service restart by creating new store instance
        var options = Options.Create(new StateStoreOptions { DatabasePath = _databaseDirectory });
        var logger = Microsoft.Extensions.Logging.Abstractions.NullLogger<SqliteStateStore>.Instance;
        using var newStore = new SqliteStateStore(logger, options);

        // Act
        var loaded = await newStore.LoadPreferencesAsync();

        // Assert
        loaded.Should().NotBeNull();
        loaded!.AutomationEnabled.Should().BeFalse();
        loaded.MinBatteryForPerformance.Should().Be(25);
    }

    [Fact]
    public async Task AuditLogger_RecordsDecisions()
    {
        // Arrange
        var auditLogger = _services.GetRequiredService<IAuditLogger>();
        var entry = AuditEntry.ForSkipped(
            ActivityContext.ForCoding("code", "C:\\code.exe", 1234, TimeSpan.FromMinutes(10)),
            SystemState.Create(),
            new DecisionResult
            {
                ShouldAct = true,
                Action = new SetPowerPolicyAction { Policy = PowerPolicy.HighPerformance },
                Reason = DecisionReason.Create("Coding", new Dictionary<string, object>(), "Optimizing for coding"),
                SafetyChecks = new List<SafetyCheck> { SafetyCheck.Pass(SafetyCheckCategory.BatteryLevel, "OK") },
                Timestamp = DateTimeOffset.UtcNow
            });

        // Act
        var id = await auditLogger.LogAsync(entry);
        var entries = await auditLogger.QueryAsync(limit: 10);

        // Assert
        entries.Should().HaveCount(1);
        entries[0].Id.Should().Be(id);
        entries[0].ActivityType.Should().Be(ActivityType.Coding);
        entries[0].ProposedAction.ActionType.Should().Be("SetPowerPolicy");
    }
}
