namespace Veltrix.IntegrationTests;

using Veltrix.Core.DecisionEngine;
using Veltrix.Core.DecisionEngine.Strategies;
using Veltrix.Core.Capabilities;
using Veltrix.Core.Capabilities.Windows;
using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

public class DecisionEngineIntegrationTests : IAsyncLifetime
{
    private ServiceProvider _services = null!;
    private IDecisionEngine _engine = null!;
    private ICapabilityRegistry _registry = null!;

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

        // Decision engine with all strategies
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

        _services = serviceCollection.BuildServiceProvider();
        _engine = _services.GetRequiredService<IDecisionEngine>();
        _registry = _services.GetRequiredService<ICapabilityRegistry>();

        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
    }

    [Fact]
    public async Task DecisionEngine_CompilationOnAc_ReturnsHighPerformance()
    {
        // Arrange
        await _registry.RefreshAllAsync();
        var telemetry = _services.GetRequiredService<ITelemetryCapability>();
        var state = await telemetry.CollectAsync();
        state = state with { CpuUsagePercent = 85, PowerSource = PowerSource.AC, ThermalState = ThermalState.Cool };

        var context = ActivityContext.ForCompilation("msbuild", "C:\\msbuild.exe", 1234, TimeSpan.FromMinutes(5), 85);
        var prefs = UserPreferences.Default;

        // Act
        var result = await _engine.EvaluateAsync(context, state, prefs);

        // Assert
        var power = _services.GetRequiredService<IPowerPolicyCapability>();
        if (power.IsPolicySupported(PowerPolicy.HighPerformance))
        {
            result.ShouldAct.Should().BeTrue();
            result.Reason.PrimaryFactor.Should().Be("Compilation");
        }
        else
        {
            result.ShouldAct.Should().BeFalse();
            result.Action.Should().BeOfType<NoAction>();
            result.SafetyChecks.Should().Contain(c => !c.Passed && c.Category == SafetyCheckCategory.CapabilitySupport);
        }
    }

    [Fact]
    public async Task DecisionEngine_CompilationOnBatteryLow_ReturnsNoAction()
    {
        // Arrange
        await _registry.RefreshAllAsync();
        var telemetry = _services.GetRequiredService<ITelemetryCapability>();
        var state = await telemetry.CollectAsync();
        state = state with { CpuUsagePercent = 85, PowerSource = PowerSource.Battery, BatteryPercent = 10, ThermalState = ThermalState.Cool };

        var context = ActivityContext.ForCompilation("msbuild", "C:\\msbuild.exe", 1234, TimeSpan.FromMinutes(5), 85);
        var prefs = UserPreferences.Default;

        // Act
        var result = await _engine.EvaluateAsync(context, state, prefs);

        // Assert
        result.ShouldAct.Should().BeFalse();
    }

    [Fact]
    public async Task DecisionEngine_Reading_ReturnsWarmDisplayBalancedPower()
    {
        // Arrange
        await _registry.RefreshAllAsync();
        var telemetry = _services.GetRequiredService<ITelemetryCapability>();
        var state = await telemetry.CollectAsync();
        state = state with { PowerSource = PowerSource.AC, ThermalState = ThermalState.Cool };

        var context = ActivityContext.ForReading("AcroRd32", "C:\\AcroRd32.exe", 1234, TimeSpan.FromMinutes(10), "doc.pdf");
        var prefs = UserPreferences.Default;

        // Act
        var result = await _engine.EvaluateAsync(context, state, prefs);

        // Assert
        result.ShouldAct.Should().BeTrue();
        result.Reason.PrimaryFactor.Should().Be("Reading");
    }

    [Fact]
    public async Task DecisionEngine_Gaming_ReturnsHighPerformanceMinimalBackground()
    {
        // Arrange
        await _registry.RefreshAllAsync();
        var telemetry = _services.GetRequiredService<ITelemetryCapability>();
        var state = await telemetry.CollectAsync();
        state = state with { PowerSource = PowerSource.AC, ThermalState = ThermalState.Cool };

        var context = ActivityContext.ForGaming("game", "C:\\game.exe", 1234, TimeSpan.FromHours(1), "Game Title");
        var prefs = UserPreferences.Default;

        // Act
        var result = await _engine.EvaluateAsync(context, state, prefs);

        // Assert
        var power = _services.GetRequiredService<IPowerPolicyCapability>();
        if (power.IsPolicySupported(PowerPolicy.HighPerformance))
        {
            result.ShouldAct.Should().BeTrue();
            result.Reason.PrimaryFactor.Should().Be("Gaming");
        }
        else
        {
            result.ShouldAct.Should().BeFalse();
            result.Action.Should().BeOfType<NoAction>();
            result.SafetyChecks.Should().Contain(c => !c.Passed && c.Category == SafetyCheckCategory.CapabilitySupport);
        }
    }

    [Fact]
    public async Task DecisionEngine_Idle_ReturnsPowerSaver()
    {
        // Arrange
        await _registry.RefreshAllAsync();
        var telemetry = _services.GetRequiredService<ITelemetryCapability>();
        var state = await telemetry.CollectAsync();
        state = state with { CpuUsagePercent = 5, MemoryPressurePercent = 20, PowerSource = PowerSource.AC, ThermalState = ThermalState.Cool };

        var context = ActivityContext.ForIdle(TimeSpan.FromMinutes(10));
        var prefs = UserPreferences.Default;

        // Act
        var result = await _engine.EvaluateAsync(context, state, prefs);

        // Assert
        var power = _services.GetRequiredService<IPowerPolicyCapability>();
        if (power.IsPolicySupported(PowerPolicy.PowerSaver))
        {
            result.ShouldAct.Should().BeTrue();
            result.Reason.PrimaryFactor.Should().Be("Idle");
        }
        else
        {
            result.ShouldAct.Should().BeFalse();
            result.Action.Should().BeOfType<NoAction>();
            result.SafetyChecks.Should().Contain(c => !c.Passed && c.Category == SafetyCheckCategory.CapabilitySupport);
        }
    }

    [Fact]
    public async Task DecisionEngine_BlockedProcess_ReturnsNoAction()
    {
        // Arrange
        await _registry.RefreshAllAsync();
        var telemetry = _services.GetRequiredService<ITelemetryCapability>();
        var state = await telemetry.CollectAsync();
        state = state with { PowerSource = PowerSource.AC, ThermalState = ThermalState.Cool };

        var context = ActivityContext.ForCoding("explorer", "C:\\Windows\\explorer.exe", 1234, TimeSpan.FromMinutes(10));
        var prefs = UserPreferences.Default;

        // Act
        var result = await _engine.EvaluateAsync(context, state, prefs);

        // Assert
        result.ShouldAct.Should().BeFalse();
    }
}
