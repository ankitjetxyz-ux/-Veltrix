namespace Veltrix.Tests.DecisionEngine;

using Veltrix.Core.DecisionEngine;
using Veltrix.Core.DecisionEngine.Strategies;
using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

public class DecisionEngineTests
{
    private readonly Mock<IPolicyValidator> _validatorMock = new();
    private readonly Mock<ILogger<DecisionEngine>> _loggerMock = new();
    private readonly List<IActivityStrategy> _strategies;
    private readonly DecisionEngine _engine;

    public DecisionEngineTests()
    {
        _strategies = new List<IActivityStrategy>
        {
            new ReadingStrategy(),
            new VideoStrategy(),
            new SocialStrategy(),
            new CodingStrategy(),
            new CompilationStrategy(),
            new AiInferenceStrategy(),
            new GamingStrategy(),
            new IdleStrategy()
        };

        _engine = new DecisionEngine(_strategies, _validatorMock.Object, _loggerMock.Object);
    }

    [Fact]
    public async Task ReadingWithSustainedBackgroundWork_ProposesDisplayOnly()
    {
        var context = ActivityContext.ForReading("sumatrapdf", "", 10, TimeSpan.FromMinutes(1)) with
        {
            ConcurrentWorkloads = [new ConcurrentWorkload(11, "compiler", 60)]
        };
        _validatorMock.Setup(v => v.ValidateAsync(It.IsAny<OptimizationAction>(), It.IsAny<SystemState>(), It.IsAny<UserPreferences>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ValidationResult.Valid([]));

        var result = await _engine.EvaluateAsync(context, SystemState.Create(), UserPreferences.Default);

        result.Action.Should().BeOfType<SetDisplayProfileAction>();
        result.Reason.HumanReadableExplanation.Should().Contain("background work");
    }

    [Fact]
    public async Task EvaluateAsync_AutomationDisabled_ReturnsNoAction()
    {
        // Arrange
        var context = ActivityContext.ForCoding("code", "C:\\code.exe", 1234, TimeSpan.FromMinutes(10));
        var state = SystemState.Create();
        var prefs = UserPreferences.Default with { AutomationEnabled = false };

        _validatorMock.Setup(v => v.ValidateAsync(It.IsAny<OptimizationAction>(), It.IsAny<SystemState>(), It.IsAny<UserPreferences>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ValidationResult.Valid(new List<SafetyCheck>()));

        // Act
        var result = await _engine.EvaluateAsync(context, state, prefs);

        // Assert
        result.ShouldAct.Should().BeFalse();
        result.Action.Should().BeOfType<NoAction>()
            .Which.Reason.Should().Be("Automation disabled");
    }

    [Fact]
    public async Task EvaluateAsync_BlockedProcess_ReturnsNoAction()
    {
        // Arrange
        var context = ActivityContext.ForCoding("explorer", "C:\\explorer.exe", 1234, TimeSpan.FromMinutes(10));
        var state = SystemState.Create();
        var prefs = UserPreferences.Default;

        _validatorMock.Setup(v => v.ValidateAsync(It.IsAny<OptimizationAction>(), It.IsAny<SystemState>(), It.IsAny<UserPreferences>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ValidationResult.Valid(new List<SafetyCheck>()));

        // Act
        var result = await _engine.EvaluateAsync(context, state, prefs);

        // Assert
        result.ShouldAct.Should().BeFalse();
        result.Action.Should().BeOfType<NoAction>()
            .Which.Reason.Should().Contain("Blocked process");
    }

    [Fact]
    public async Task EvaluateAsync_BatteryLow_BlocksPerformancePolicy()
    {
        // Arrange
        var context = ActivityContext.ForCompilation("msbuild", "C:\\msbuild.exe", 1234, TimeSpan.FromMinutes(5), 85);
        var state = SystemState.Create(cpu: 85, battery: 10, powerSource: PowerSource.Battery, thermal: ThermalState.Cool);
        var prefs = UserPreferences.Default with { MinBatteryForPerformance = 20 };

        _validatorMock.Setup(v => v.ValidateAsync(It.IsAny<OptimizationAction>(), It.IsAny<SystemState>(), It.IsAny<UserPreferences>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ValidationResult.Valid(new List<SafetyCheck>()));

        // Act
        var result = await _engine.EvaluateAsync(context, state, prefs);

        // Assert
        result.ShouldAct.Should().BeFalse();
        result.Action.Should().BeOfType<NoAction>();
    }

    [Fact]
    public async Task EvaluateAsync_ThermalHot_BlocksPerformancePolicy()
    {
        // Arrange
        var context = ActivityContext.ForCompilation("msbuild", "C:\\msbuild.exe", 1234, TimeSpan.FromMinutes(5), 85);
        var state = SystemState.Create(cpu: 85, battery: 80, powerSource: PowerSource.AC, thermal: ThermalState.Hot);
        var prefs = UserPreferences.Default;

        _validatorMock.Setup(v => v.ValidateAsync(It.IsAny<OptimizationAction>(), It.IsAny<SystemState>(), It.IsAny<UserPreferences>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ValidationResult.Valid(new List<SafetyCheck>()));

        // Act
        var result = await _engine.EvaluateAsync(context, state, prefs);

        // Assert
        result.ShouldAct.Should().BeFalse();
    }

    [Fact]
    public async Task EvaluateAsync_ValidCompilation_ReturnsAction()
    {
        // Arrange
        var context = ActivityContext.ForCompilation("msbuild", "C:\\msbuild.exe", 1234, TimeSpan.FromMinutes(5), 85);
        var state = SystemState.Create(cpu: 85, battery: 80, powerSource: PowerSource.AC, thermal: ThermalState.Cool);
        var prefs = UserPreferences.Default;

        _validatorMock.Setup(v => v.ValidateAsync(It.IsAny<OptimizationAction>(), It.IsAny<SystemState>(), It.IsAny<UserPreferences>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ValidationResult.Valid(new List<SafetyCheck>()));

        // Act
        var result = await _engine.EvaluateAsync(context, state, prefs);

        // Assert
        result.ShouldAct.Should().BeTrue();
        result.Action.Should().NotBeNull();
        result.Action!.ActionType.Should().Be("Composite");
        result.Reason.PrimaryFactor.Should().Be("Compilation");
    }

    [Fact]
    public async Task EvaluateAsync_ValidationFails_ReturnsNoAction()
    {
        // Arrange
        var context = ActivityContext.ForCompilation("msbuild", "C:\\msbuild.exe", 1234, TimeSpan.FromMinutes(5), 85);
        var state = SystemState.Create(cpu: 85, battery: 80, powerSource: PowerSource.AC, thermal: ThermalState.Cool);
        var prefs = UserPreferences.Default;

        _validatorMock.Setup(v => v.ValidateAsync(It.IsAny<OptimizationAction>(), It.IsAny<SystemState>(), It.IsAny<UserPreferences>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ValidationResult.Invalid("Capability not supported", new List<SafetyCheck>
            {
                SafetyCheck.Fail(SafetyCheckCategory.CapabilitySupport, "Power policy not supported")
            }));

        // Act
        var result = await _engine.EvaluateAsync(context, state, prefs);

        // Assert
        result.ShouldAct.Should().BeFalse();
        result.Action.Should().BeOfType<NoAction>()
            .Which.Reason.Should().Be("Capability not supported");
    }
}
