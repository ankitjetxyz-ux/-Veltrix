namespace Veltrix.Tests.Capabilities;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Veltrix.Service.Monitoring;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

public class ActivityDetectorTests
{
    private readonly Mock<ITelemetryCapability> _telemetryMock = new();
    private readonly Mock<ILogger<ActivityDetector>> _loggerMock = new();
    private readonly ActivityDetector _detector;

    public ActivityDetectorTests()
    {
        _detector = new ActivityDetector(_telemetryMock.Object, _loggerMock.Object);
    }

    [Fact]
    public async Task DetectAsync_GameProcess_ReturnsGamingActivity()
    {
        // Arrange
        _telemetryMock.Setup(t => t.GetForegroundInfoAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ForegroundInfo(1234, "game", "C:\\Games\\game.exe", "Elden Ring", null, DateTimeOffset.UtcNow));

        // Act
        var context = await _detector.DetectAsync();

        // Assert
        context.Type.Should().Be(ActivityType.Gaming);
        context.Confidence.Should().BeGreaterThan(0.9);
        context.ForegroundProcessName.Should().Be("game");
        context.ForegroundWindowTitle.Should().Be("Elden Ring");
    }

    [Fact]
    public async Task DetectAsync_VideoPlayer_ReturnsVideoActivity()
    {
        // Arrange
        _telemetryMock.Setup(t => t.GetForegroundInfoAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ForegroundInfo(1234, "vlc", "C:\\Program Files\\VideoLAN\\VLC\\vlc.exe", "movie.mp4 - VLC", null, DateTimeOffset.UtcNow));

        // Act
        var context = await _detector.DetectAsync();

        // Assert
        context.Type.Should().Be(ActivityType.Video);
        context.Confidence.Should().BeGreaterThan(0.8);
    }

    [Fact]
    public async Task DetectAsync_CodeEditor_ReturnsCodingActivity()
    {
        // Arrange
        _telemetryMock.Setup(t => t.GetForegroundInfoAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ForegroundInfo(1234, "code", "C:\\Program Files\\Microsoft VS Code\\Code.exe", "project.cs - Visual Studio Code", null, DateTimeOffset.UtcNow));

        // Act
        var context = await _detector.DetectAsync();

        // Assert
        context.Type.Should().Be(ActivityType.Coding);
        context.Confidence.Should().BeGreaterThan(0.8);
    }

    [Fact]
    public async Task DetectAsync_BuildProcess_ReturnsCompilationActivity()
    {
        // Arrange
        _telemetryMock.Setup(t => t.GetForegroundInfoAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ForegroundInfo(1234, "msbuild", "C:\\msbuild.exe", "Build Output", null, DateTimeOffset.UtcNow));

        // Act
        var context = await _detector.DetectAsync();

        // Assert
        context.Type.Should().Be(ActivityType.Compilation);
        context.Confidence.Should().BeGreaterThan(0.8);
    }

    [Fact]
    public async Task DetectAsync_PdfReader_ReturnsReadingActivity()
    {
        // Arrange
        _telemetryMock.Setup(t => t.GetForegroundInfoAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ForegroundInfo(1234, "AcroRd32", "C:\\Program Files\\Adobe\\Acrobat\\AcroRd32.exe", "document.pdf - Adobe Acrobat", null, DateTimeOffset.UtcNow));

        // Act
        var context = await _detector.DetectAsync();

        // Assert
        context.Type.Should().Be(ActivityType.Reading);
        context.Confidence.Should().BeGreaterThan(0.8);
    }

    [Fact]
    public async Task DetectAsync_AiInference_ReturnsAiActivity()
    {
        // Arrange
        _telemetryMock.Setup(t => t.GetForegroundInfoAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ForegroundInfo(1234, "python", "C:\\python.exe", "inference.py", null, DateTimeOffset.UtcNow));

        // Act
        var context = await _detector.DetectAsync();

        // Assert
        context.Type.Should().Be(ActivityType.AiInference);
        context.Confidence.Should().BeGreaterThan(0.7);
    }

    [Fact]
    public async Task DetectAsync_SustainedActivity_IncrementsDuration()
    {
        // Arrange
        var info = new ForegroundInfo(1234, "code", "C:\\code.exe", "file.cs", null, DateTimeOffset.UtcNow);
        _telemetryMock.Setup(t => t.GetForegroundInfoAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(info);

        // Act - First detection
        var context1 = await _detector.DetectAsync();
        await Task.Delay(50); // Small delay
        var context2 = await _detector.DetectAsync();

        // Assert
        context2.Duration.Should().BeGreaterThan(context1.Duration);
        context2.PreviousType.Should().Be(ActivityType.Coding);
    }

    [Fact]
    public async Task DetectAsync_ActivityChange_ResetsDuration()
    {
        // Arrange
        var codingInfo = new ForegroundInfo(1234, "code", "C:\\code.exe", "file.cs", null, DateTimeOffset.UtcNow);
        var videoInfo = new ForegroundInfo(5678, "vlc", "C:\\vlc.exe", "movie.mp4", null, DateTimeOffset.UtcNow);

        _telemetryMock.Setup(t => t.GetForegroundInfoAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(codingInfo);

        var context1 = await _detector.DetectAsync();

        _telemetryMock.Setup(t => t.GetForegroundInfoAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(videoInfo);

        // Act
        var context2 = await _detector.DetectAsync();

        // Assert
        context2.Duration.Should().BeCloseTo(TimeSpan.Zero, TimeSpan.FromSeconds(1));
        context2.PreviousType.Should().Be(ActivityType.Coding);
    }
}