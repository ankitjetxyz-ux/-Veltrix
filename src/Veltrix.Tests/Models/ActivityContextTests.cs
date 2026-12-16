namespace Veltrix.Tests.Models;

using Veltrix.Core.Models;
using FluentAssertions;
using Xunit;

public class ActivityContextTests
{
    [Fact]
    public void ForReading_CreatesCorrectContext()
    {
        // Act
        var context = ActivityContext.ForReading("AcroRd32", "C:\\Program Files\\Adobe\\AcroRd32.exe", 1234, TimeSpan.FromMinutes(10), "document.pdf");

        // Assert
        context.Type.Should().Be(ActivityType.Reading);
        context.Confidence.Should().Be(0.9);
        context.ForegroundProcessName.Should().Be("AcroRd32");
        context.ForegroundProcessPath.Should().Be("C:\\Program Files\\Adobe\\AcroRd32.exe");
        context.ForegroundProcessId.Should().Be(1234);
        context.ForegroundWindowTitle.Should().Be("document.pdf");
        context.Duration.Should().Be(TimeSpan.FromMinutes(10));
        context.Signals.Should().Contain(s => s.Source == "window_title" && s.Value == "pdf_or_ereader");
    }

    [Fact]
    public void ForVideo_CreatesCorrectContext()
    {
        // Act
        var context = ActivityContext.ForVideo("vlc", "C:\\Program Files\\VideoLAN\\VLC\\vlc.exe", 1234, TimeSpan.FromMinutes(30), "movie.mp4");

        // Assert
        context.Type.Should().Be(ActivityType.Video);
        context.Confidence.Should().Be(0.85);
        context.ForegroundProcessName.Should().Be("vlc");
        context.Signals.Should().Contain(s => s.Source == "process_name" && s.Value == "media_player");
    }

    [Fact]
    public void ForCompilation_CreatesCorrectContext()
    {
        // Act
        var context = ActivityContext.ForCompilation("msbuild", "C:\\msbuild.exe", 1234, TimeSpan.FromMinutes(5), 85);

        // Assert
        context.Type.Should().Be(ActivityType.Compilation);
        context.Confidence.Should().Be(0.9);
        context.ForegroundProcessName.Should().Be("msbuild");
        context.Metadata.Should().ContainKey("cpu_usage").WhoseValue.Should().Be(85.0);
        context.Signals.Should().Contain(s => s.Source == "cpu_pattern" && s.Value == "sustained_high");
    }

    [Fact]
    public void ForAiInference_CreatesCorrectContext()
    {
        // Act
        var context = ActivityContext.ForAiInference("python", "C:\\python.exe", 1234, TimeSpan.FromMinutes(10), 90);

        // Assert
        context.Type.Should().Be(ActivityType.AiInference);
        context.Confidence.Should().Be(0.85);
        context.Metadata.Should().ContainKey("gpu_usage").WhoseValue.Should().Be(90.0);
    }

    [Fact]
    public void ForGaming_CreatesCorrectContext()
    {
        // Act
        var context = ActivityContext.ForGaming("game", "C:\\game.exe", 1234, TimeSpan.FromHours(1), "Elden Ring");

        // Assert
        context.Type.Should().Be(ActivityType.Gaming);
        context.Confidence.Should().Be(0.9);
        context.ForegroundWindowTitle.Should().Be("Elden Ring");
    }

    [Fact]
    public void ForIdle_CreatesCorrectContext()
    {
        // Act
        var context = ActivityContext.ForIdle(TimeSpan.FromMinutes(10));

        // Assert
        context.Type.Should().Be(ActivityType.Idle);
        context.Confidence.Should().Be(0.95);
        context.ForegroundProcessName.Should().Be("System");
        context.ForegroundProcessId.Should().Be(0);
    }
}