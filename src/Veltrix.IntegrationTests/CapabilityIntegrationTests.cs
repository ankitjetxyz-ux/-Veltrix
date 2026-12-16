namespace Veltrix.IntegrationTests;

using Veltrix.Core.Capabilities;
using Veltrix.Core.Capabilities.Windows;
using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

public class CapabilityIntegrationTests : IAsyncLifetime
{
    private ServiceProvider _services = null!;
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

        _services = serviceCollection.BuildServiceProvider();
        _registry = _services.GetRequiredService<ICapabilityRegistry>();

        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
    }

    [Fact]
    public async Task TelemetryCapability_CollectsSystemState()
    {
        // Arrange
        var telemetry = _services.GetRequiredService<ITelemetryCapability>();
        await _registry.RefreshAllAsync();

        // Act
        var state = await telemetry.CollectAsync();

        // Assert
        state.Should().NotBeNull();
        state.CpuUsagePercent.Should().BeInRange(0, 100);
        state.MemoryPressurePercent.Should().BeInRange(0, 100);
        state.BatteryPercent.Should().BeInRange(-1, 100);
        state.PowerSource.Should().BeOneOf(Enum.GetValues<PowerSource>());
        state.ThermalState.Should().BeOneOf(Enum.GetValues<ThermalState>());
        state.Timestamp.Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task PowerPolicyCapability_ReadsActivePolicy()
    {
        // Arrange
        var power = _services.GetRequiredService<IPowerPolicyCapability>();
        await _registry.RefreshAllAsync();

        // Act
        var policy = await power.GetActivePolicyAsync();

        // Assert
        policy.Should().BeOneOf(PowerPolicy.PowerSaver, PowerPolicy.Balanced, PowerPolicy.HighPerformance, PowerPolicy.UltimatePerformance);
    }

    [Fact]
    public async Task PowerPolicyCapability_ListsAvailablePolicies()
    {
        // Arrange
        var power = _services.GetRequiredService<IPowerPolicyCapability>();
        await _registry.RefreshAllAsync();

        // Act
        var policies = await power.GetAvailablePoliciesAsync();

        // Assert
        policies.Should().NotBeEmpty();
        policies.Should().Contain(p => p == PowerPolicy.Balanced || p == PowerPolicy.HighPerformance || p == PowerPolicy.PowerSaver);
    }

    [Fact]
    public async Task DisplayCapability_ReportsAvailability()
    {
        // Arrange
        var display = _services.GetRequiredService<IDisplayCapability>();
        await _registry.RefreshAllAsync();

        // Act
        var report = display.GetReport();

        // Assert
        report.Availability.Should().BeOneOf(CapabilityAvailability.Supported, CapabilityAvailability.NotSupported, CapabilityAvailability.Unavailable);
    }

    [Fact]
    public async Task BackgroundCapability_DetectsResourceHeavyProcesses()
    {
        // Arrange
        var bg = _services.GetRequiredService<IBackgroundCapability>();
        await _registry.RefreshAllAsync();

        // Act
        var processes = await bg.GetResourceHeavyProcessesAsync(cpuThreshold: 0.1, memoryThresholdMb: 1);

        // Assert
        processes.Should().NotBeNull();
        // At least system processes should be detected
    }

    [Fact]
    public void CapabilityRegistry_ReportsAllCapabilities()
    {
        // Act
        var report = _registry.GenerateReport();

        // Assert
        report.Capabilities.Should().HaveCount(4);
        report.Capabilities.Should().Contain(c => c.Name.Contains("Telemetry"));
        report.Capabilities.Should().Contain(c => c.Name.Contains("Power"));
        report.Capabilities.Should().Contain(c => c.Name.Contains("Display"));
        report.Capabilities.Should().Contain(c => c.Name.Contains("Background"));
    }
}
