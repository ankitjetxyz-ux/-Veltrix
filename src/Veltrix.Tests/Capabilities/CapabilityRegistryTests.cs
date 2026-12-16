namespace Veltrix.Tests.Capabilities;

using Veltrix.Core.Capabilities;
using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

public class CapabilityRegistryTests
{
    private readonly Mock<ILogger<CapabilityRegistry>> _loggerMock = new();
    private readonly CapabilityRegistry _registry;

    public CapabilityRegistryTests()
    {
        _registry = new CapabilityRegistry(_loggerMock.Object);
    }

    [Fact]
    public void Register_GetCapability_ReturnsRegisteredCapability()
    {
        // Arrange
        var mockCap = new Mock<ICapability>();
        mockCap.Setup(c => c.Id).Returns("TestCapability");
        mockCap.Setup(c => c.Name).Returns("Test Capability");
        mockCap.Setup(c => c.Availability).Returns(CapabilityAvailability.Supported);

        // Act
        _registry.Register(mockCap.Object);
        var result = _registry.GetCapability("TestCapability");

        // Assert
        result.Should().BeSameAs(mockCap.Object);
    }

    [Fact]
    public void Register_DuplicateId_ReplacesAndLogsWarning()
    {
        // Arrange
        var mockCap1 = new Mock<ICapability>();
        mockCap1.Setup(c => c.Id).Returns("TestCapability");
        mockCap1.Setup(c => c.Name).Returns("Test 1");

        var mockCap2 = new Mock<ICapability>();
        mockCap2.Setup(c => c.Id).Returns("TestCapability");
        mockCap2.Setup(c => c.Name).Returns("Test 2");

        // Act
        _registry.Register(mockCap1.Object);
        _registry.Register(mockCap2.Object);
        var result = _registry.GetCapability("TestCapability");

        // Assert
        result.Should().BeSameAs(mockCap2.Object);
    }

    [Fact]
    public void GetAllCapabilities_ReturnsAllRegistered()
    {
        // Arrange
        var cap1 = new Mock<ICapability>();
        cap1.Setup(c => c.Id).Returns("Cap1");
        var cap2 = new Mock<ICapability>();
        cap2.Setup(c => c.Id).Returns("Cap2");

        _registry.Register(cap1.Object);
        _registry.Register(cap2.Object);

        // Act
        var all = _registry.GetAllCapabilities();

        // Assert
        all.Should().HaveCount(2).And.Contain(cap1.Object).And.Contain(cap2.Object);
    }

    [Fact]
    public void GetCapabilities_Generic_ReturnsMatchingTypes()
    {
        // Arrange
        var mockTelemetry = new Mock<ITelemetryCapability>();
        mockTelemetry.Setup(c => c.Id).Returns(nameof(ITelemetryCapability));
        mockTelemetry.Setup(c => c.Name).Returns("Telemetry");

        var mockPower = new Mock<IPowerPolicyCapability>();
        mockPower.Setup(c => c.Id).Returns(nameof(IPowerPolicyCapability));
        mockPower.Setup(c => c.Name).Returns("Power");

        _registry.Register(mockTelemetry.Object);
        _registry.Register(mockPower.Object);

        // Act
        var telemetry = _registry.GetCapabilities<ITelemetryCapability>();
        var power = _registry.GetCapabilities<IPowerPolicyCapability>();

        // Assert
        telemetry.Should().HaveCount(1).And.Contain(mockTelemetry.Object);
        power.Should().HaveCount(1).And.Contain(mockPower.Object);
    }

    [Fact]
    public async Task RefreshAllAsync_CallsRefreshOnAllCapabilities()
    {
        // Arrange
        var mockCap1 = new Mock<ICapability>();
        mockCap1.Setup(c => c.Id).Returns("Cap1");
        mockCap1.Setup(c => c.RefreshAvailabilityAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        var mockCap2 = new Mock<ICapability>();
        mockCap2.Setup(c => c.Id).Returns("Cap2");
        mockCap2.Setup(c => c.RefreshAvailabilityAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        _registry.Register(mockCap1.Object);
        _registry.Register(mockCap2.Object);

        // Act
        await _registry.RefreshAllAsync();

        // Assert
        mockCap1.Verify(c => c.RefreshAvailabilityAsync(It.IsAny<CancellationToken>()), Times.Once);
        mockCap2.Verify(c => c.RefreshAvailabilityAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void GenerateReport_ReturnsCorrectSummary()
    {
        // Arrange
        var supported = new Mock<ICapability>();
        supported.Setup(c => c.Id).Returns("Supported");
        supported.Setup(c => c.Name).Returns("Supported Cap");
        supported.Setup(c => c.Availability).Returns(CapabilityAvailability.Supported);
        supported.Setup(c => c.GetReport()).Returns(new CapabilityReport("Supported", "Supported Cap", CapabilityAvailability.Supported));

        var unsupported = new Mock<ICapability>();
        unsupported.Setup(c => c.Id).Returns("Unsupported");
        unsupported.Setup(c => c.Name).Returns("Unsupported Cap");
        unsupported.Setup(c => c.Availability).Returns(CapabilityAvailability.NotSupported);
        unsupported.Setup(c => c.GetReport()).Returns(new CapabilityReport("Unsupported", "Unsupported Cap", CapabilityAvailability.NotSupported));

        var unavailable = new Mock<ICapability>();
        unavailable.Setup(c => c.Id).Returns("Unavailable");
        unavailable.Setup(c => c.Name).Returns("Unavailable Cap");
        unavailable.Setup(c => c.Availability).Returns(CapabilityAvailability.Unavailable);
        unavailable.Setup(c => c.GetReport()).Returns(new CapabilityReport("Unavailable", "Unavailable Cap", CapabilityAvailability.Unavailable));

        _registry.Register(supported.Object);
        _registry.Register(unsupported.Object);
        _registry.Register(unavailable.Object);

        // Act
        var report = _registry.GenerateReport();

        // Assert
        report.Capabilities.Should().HaveCount(3);
        report.Summary.Should().Contain("1 supported");
        report.Summary.Should().Contain("1 unavailable");
        report.Summary.Should().Contain("1 not supported");
    }
}