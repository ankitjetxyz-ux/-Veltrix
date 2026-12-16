namespace Veltrix.Tests.DecisionEngine;

using Veltrix.Core.DecisionEngine.Strategies;
using Veltrix.Core.Models;
using FluentAssertions;
using Xunit;

public class CompilationStrategyTests
{
    private readonly CompilationStrategy _strategy = new();

    [Fact]
    public void IsApplicable_CompilationWithHighCpu_ReturnsTrue()
    {
        // Arrange
        var context = ActivityContext.ForCompilation("msbuild", "C:\\msbuild.exe", 1234, TimeSpan.FromMinutes(5), 85);
        var state = SystemState.Create(cpu: 85, battery: 80, thermal: ThermalState.Cool);

        // Act
        var result = _strategy.IsApplicable(context, state);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public void IsApplicable_CompilationWithLowCpu_ReturnsFalse()
    {
        // Arrange
        var context = ActivityContext.ForCompilation("msbuild", "C:\\msbuild.exe", 1234, TimeSpan.FromMinutes(5), 20);
        var state = SystemState.Create(cpu: 20, battery: 80, thermal: ThermalState.Cool);

        // Act
        var result = _strategy.IsApplicable(context, state);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public void IsApplicable_CompilationTooShort_ReturnsFalse()
    {
        // Arrange
        var context = ActivityContext.ForCompilation("msbuild", "C:\\msbuild.exe", 1234, TimeSpan.FromSeconds(30), 85);
        var state = SystemState.Create(cpu: 85, battery: 80, thermal: ThermalState.Cool);

        // Act
        var result = _strategy.IsApplicable(context, state);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public void IsApplicable_WrongActivityType_ReturnsFalse()
    {
        // Arrange
        var context = ActivityContext.ForCoding("code", "C:\\code.exe", 1234, TimeSpan.FromMinutes(10));
        var state = SystemState.Create(cpu: 85, battery: 80, thermal: ThermalState.Cool);

        // Act
        var result = _strategy.IsApplicable(context, state);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public async Task ProposeActionAsync_ReturnsHighPerformanceAction()
    {
        // Arrange
        var context = ActivityContext.ForCompilation("msbuild", "C:\\msbuild.exe", 1234, TimeSpan.FromMinutes(5), 85);
        var state = SystemState.Create(cpu: 85, battery: 80, thermal: ThermalState.Cool);
        var prefs = UserPreferences.Default;

        // Act
        var action = await _strategy.ProposeActionAsync(context, state, prefs);

        // Assert
        action.Should().NotBeNull();
        action.Should().BeOfType<CompositeAction>().Which.Actions.OfType<SetPowerPolicyAction>()
            .Should().ContainSingle()
            .Which.Policy.Should().Be(PowerPolicy.HighPerformance);
    }

    [Fact]
    public async Task ProposeActionAsync_IncludesDisplayAndBackground()
    {
        // Arrange
        var context = ActivityContext.ForCompilation("msbuild", "C:\\msbuild.exe", 1234, TimeSpan.FromMinutes(5), 85);
        var state = SystemState.Create(cpu: 85, battery: 80, thermal: ThermalState.Cool);
        var prefs = UserPreferences.Default;

        // Act
        var action = await _strategy.ProposeActionAsync(context, state, prefs);

        // Assert
        action.Should().BeOfType<CompositeAction>()
            .Which.Actions.Should().Contain(a => a.ActionType == "SetPowerPolicy")
            .And.Contain(a => a.ActionType == "SetDisplayProfile")
            .And.Contain(a => a.ActionType == "SetBackgroundPolicy");
    }
}
