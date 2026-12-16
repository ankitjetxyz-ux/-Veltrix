namespace Veltrix.Tests.DecisionEngine;

using Veltrix.Core.DecisionEngine;
using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

public class PolicyValidatorTests
{
    private readonly Mock<ICapabilityRegistry> _registryMock = new();
    private readonly Mock<IPowerPolicyCapability> _powerCapMock = new();
    private readonly Mock<IDisplayCapability> _displayCapMock = new();
    private readonly Mock<IBackgroundCapability> _bgCapMock = new();
    private readonly Mock<ILogger<PolicyValidator>> _loggerMock = new();
    private readonly PolicyValidator _validator;

    public PolicyValidatorTests()
    {
        _registryMock.Setup(r => r.GetCapability<IPowerPolicyCapability>()).Returns(_powerCapMock.Object);
        _registryMock.Setup(r => r.GetCapability<IDisplayCapability>()).Returns(_displayCapMock.Object);
        _registryMock.Setup(r => r.GetCapability<IBackgroundCapability>()).Returns(_bgCapMock.Object);

        _powerCapMock.Setup(c => c.Availability).Returns(CapabilityAvailability.Supported);
        _powerCapMock.Setup(c => c.IsPolicySupported(It.IsAny<PowerPolicy>())).Returns(true);
        _powerCapMock.Setup(c => c.RefreshAvailabilityAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        _displayCapMock.Setup(c => c.Availability).Returns(CapabilityAvailability.Supported);
        _displayCapMock.Setup(c => c.IsProfileSupported(It.IsAny<DisplayProfile>())).Returns(true);
        _displayCapMock.Setup(c => c.IsBrightnessSupported).Returns(true);
        _displayCapMock.Setup(c => c.RefreshAvailabilityAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        _bgCapMock.Setup(c => c.Availability).Returns(CapabilityAvailability.Supported);
        _bgCapMock.Setup(c => c.IsPolicySupported(It.IsAny<BackgroundPolicy>())).Returns(true);
        _bgCapMock.Setup(c => c.IsProcessThrottlingSupported).Returns(true);
        _bgCapMock.Setup(c => c.RefreshAvailabilityAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        _validator = new PolicyValidator(_registryMock.Object, _loggerMock.Object);
    }

    [Fact]
    public async Task ValidateAsync_PowerPolicyHighPerformanceOnBattery_Rejects()
    {
        // Arrange
        var action = new SetPowerPolicyAction { Policy = PowerPolicy.HighPerformance };
        var state = SystemState.Create(battery: 80, powerSource: PowerSource.Battery);
        var prefs = UserPreferences.Default;

        // Act
        var result = await _validator.ValidateAsync(action, state, prefs);

        // Assert
        result.IsValid.Should().BeFalse();
        result.RejectionReason.Should().Contain("battery");
    }

    [Fact]
    public async Task ValidateAsync_PowerPolicyHighPerformanceOnAc_Allows()
    {
        // Arrange
        var action = new SetPowerPolicyAction { Policy = PowerPolicy.HighPerformance };
        var state = SystemState.Create(battery: 80, powerSource: PowerSource.AC);
        var prefs = UserPreferences.Default;

        // Act
        var result = await _validator.ValidateAsync(action, state, prefs);

        // Assert
        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ValidateAsync_PowerPolicyHighPerformanceThermalHot_Rejects()
    {
        // Arrange
        var action = new SetPowerPolicyAction { Policy = PowerPolicy.HighPerformance };
        var state = SystemState.Create(thermal: ThermalState.Hot, powerSource: PowerSource.AC);
        var prefs = UserPreferences.Default;

        // Act
        var result = await _validator.ValidateAsync(action, state, prefs);

        // Assert
        result.IsValid.Should().BeFalse();
        result.RejectionReason.Should().Contain("Thermal");
    }

    [Fact]
    public async Task ValidateAsync_PowerSaverThermalHot_Allows()
    {
        // Arrange
        var action = new SetPowerPolicyAction { Policy = PowerPolicy.PowerSaver };
        var state = SystemState.Create(thermal: ThermalState.Hot, powerSource: PowerSource.AC);
        var prefs = UserPreferences.Default;

        // Act
        var result = await _validator.ValidateAsync(action, state, prefs);

        // Assert
        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ValidateAsync_UltimatePerformanceOnBattery_Rejects()
    {
        // Arrange
        var action = new SetPowerPolicyAction { Policy = PowerPolicy.UltimatePerformance };
        var state = SystemState.Create(powerSource: PowerSource.Battery);
        var prefs = UserPreferences.Default;

        // Act
        var result = await _validator.ValidateAsync(action, state, prefs);

        // Assert
        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ValidateAsync_DisplayProfileUnsupported_Rejects()
    {
        // Arrange
        _displayCapMock.Setup(c => c.IsProfileSupported(DisplayProfile.Custom)).Returns(false);
        var action = new SetDisplayProfileAction { Profile = DisplayProfile.Custom };
        var state = SystemState.Create();
        var prefs = UserPreferences.Default;

        // Act
        var result = await _validator.ValidateAsync(action, state, prefs);

        // Assert
        result.IsValid.Should().BeFalse();
        result.RejectionReason.Should().Contain("not supported");
    }

    [Fact]
    public async Task ValidateAsync_BrightnessOutOfRange_Rejects()
    {
        // Arrange
        var action = new SetDisplayProfileAction { Profile = DisplayProfile.Neutral, BrightnessPercent = 150 };
        var state = SystemState.Create();
        var prefs = UserPreferences.Default;

        // Act
        var result = await _validator.ValidateAsync(action, state, prefs);

        // Assert
        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task ValidateAsync_BackgroundPolicyThrottlesCriticalProcess_Rejects()
    {
        // Arrange
        _bgCapMock.Setup(c => c.GetResourceHeavyProcessesAsync(It.IsAny<double>(), It.IsAny<double>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BackgroundProcessInfo>
            {
                new(1234, "lsass", "C:\\Windows\\System32\\lsass.exe", 10, 50_000_000, false, true)
            });

        var action = new SetProcessPowerThrottlingAction { Enable = true, ProcessIds = [1234] };
        var state = SystemState.Create();
        var prefs = UserPreferences.Default;

        // Act
        var result = await _validator.ValidateAsync(action, state, prefs);

        // Assert
        result.IsValid.Should().BeFalse();
        result.RejectionReason.Should().Contain("system-critical");
    }

    [Fact]
    public async Task ValidateAsync_CompositeAction_ValidatesAllSubActions()
    {
        // Arrange
        var action = new CompositeAction
        {
            Actions = new List<OptimizationAction>
            {
                new SetPowerPolicyAction { Policy = PowerPolicy.HighPerformance },
                new SetDisplayProfileAction { Profile = DisplayProfile.Cool }
            }
        };
        var state = SystemState.Create(powerSource: PowerSource.AC);
        var prefs = UserPreferences.Default;

        // Act
        var result = await _validator.ValidateAsync(action, state, prefs);

        // Assert
        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ValidateAsync_CapabilityUnavailable_Rejects()
    {
        // Arrange
        _powerCapMock.Setup(c => c.Availability).Returns(CapabilityAvailability.Unavailable);
        var action = new SetPowerPolicyAction { Policy = PowerPolicy.Balanced };
        var state = SystemState.Create();
        var prefs = UserPreferences.Default;

        // Act
        var result = await _validator.ValidateAsync(action, state, prefs);

        // Assert
        result.IsValid.Should().BeFalse();
        result.RejectionReason.Should().Contain("not available");
    }
}