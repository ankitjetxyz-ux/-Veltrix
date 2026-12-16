namespace Veltrix.Tests.Models;

using Veltrix.Core.Models;
using FluentAssertions;
using Xunit;

public class SystemStateTests
{
    [Fact]
    public void Create_ReturnsValidState()
    {
        // Act
        var state = SystemState.Create();

        // Assert
        state.CpuUsagePercent.Should().Be(20);
        state.MemoryPressurePercent.Should().Be(40);
        state.BatteryPercent.Should().Be(80);
        state.PowerSource.Should().Be(PowerSource.AC);
        state.ThermalState.Should().Be(ThermalState.Cool);
        state.IdleTime.Should().Be(TimeSpan.Zero);
        state.TotalMemoryBytes.Should().Be(16L * 1024 * 1024 * 1024);
    }

    [Fact]
    public void Create_WithCustomValues_ReturnsCorrectState()
    {
        // Act
        var state = SystemState.Create(cpu: 90, gpu: 80, memory: 85, battery: 15, powerSource: PowerSource.Battery, thermal: ThermalState.Hot);

        // Assert
        state.CpuUsagePercent.Should().Be(90);
        state.GpuUsagePercent.Should().Be(80);
        state.MemoryPressurePercent.Should().Be(85);
        state.BatteryPercent.Should().Be(15);
        state.PowerSource.Should().Be(PowerSource.Battery);
        state.ThermalState.Should().Be(ThermalState.Hot);
    }

    [Fact]
    public void IsOnBattery_BatterySource_ReturnsTrue()
    {
        // Arrange
        var state = SystemState.Create(powerSource: PowerSource.Battery);

        // Act & Assert
        state.IsOnBattery.Should().BeTrue();
    }

    [Fact]
    public void IsOnBattery_ACSource_ReturnsFalse()
    {
        // Arrange
        var state = SystemState.Create(powerSource: PowerSource.AC);

        // Act & Assert
        state.IsOnBattery.Should().BeFalse();
    }

    [Fact]
    public void IsThermalAtLeast_Hot_ReturnsTrueForHotAndCritical()
    {
        // Arrange
        var hot = SystemState.Create(thermal: ThermalState.Hot);
        var critical = SystemState.Create(thermal: ThermalState.Critical);

        // Act & Assert
        hot.IsThermalAtLeast(ThermalState.Hot).Should().BeTrue();
        critical.IsThermalAtLeast(ThermalState.Hot).Should().BeTrue();
    }

    [Fact]
    public void IsThermalAtLeast_Warm_ReturnsTrueForWarmHotCritical()
    {
        // Arrange
        var warm = SystemState.Create(thermal: ThermalState.Warm);
        var hot = SystemState.Create(thermal: ThermalState.Hot);

        // Act & Assert
        warm.IsThermalAtLeast(ThermalState.Warm).Should().BeTrue();
        hot.IsThermalAtLeast(ThermalState.Warm).Should().BeTrue();
    }

    [Fact]
    public void IsBatteryAtOrBelow_ReturnsCorrectResults()
    {
        // Arrange
        var state = SystemState.Create(battery: 20);

        // Act & Assert
        state.IsBatteryAtOrBelow(20).Should().BeTrue();
        state.IsBatteryAtOrBelow(15).Should().BeFalse();
        state.IsBatteryAtOrBelow(25).Should().BeTrue();
    }
}