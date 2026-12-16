namespace Veltrix.Tests.Models;

using Veltrix.Core.Models;
using FluentAssertions;
using Xunit;

public class UserPreferencesTests
{
    [Fact]
    public void Default_HasAllActivityPreferences()
    {
        // Act
        var prefs = UserPreferences.Default;

        // Assert
        prefs.ActivityPreferences.Should().ContainKey(ActivityType.Reading);
        prefs.ActivityPreferences.Should().ContainKey(ActivityType.Video);
        prefs.ActivityPreferences.Should().ContainKey(ActivityType.Social);
        prefs.ActivityPreferences.Should().ContainKey(ActivityType.Coding);
        prefs.ActivityPreferences.Should().ContainKey(ActivityType.Compilation);
        prefs.ActivityPreferences.Should().ContainKey(ActivityType.AiInference);
        prefs.ActivityPreferences.Should().ContainKey(ActivityType.Gaming);
        prefs.ActivityPreferences.Should().ContainKey(ActivityType.Idle);
    }

    [Fact]
    public void GetForActivity_ExistingType_ReturnsConfiguredPrefs()
    {
        // Arrange
        var prefs = UserPreferences.Default;

        // Act
        var readingPrefs = prefs.GetForActivity(ActivityType.Reading);

        // Assert
        readingPrefs.DisplayProfile.Should().Be(DisplayProfile.Warm);
        readingPrefs.PowerPolicy.Should().Be(PowerPolicy.PowerSaver);
        readingPrefs.BackgroundPolicy.Should().Be(BackgroundPolicy.Reduce);
        readingPrefs.Enabled.Should().BeTrue();
    }

    [Fact]
    public void GetForActivity_UnknownType_ReturnsDefaults()
    {
        // Arrange
        var prefs = UserPreferences.Default;

        // Act
        var unknownPrefs = prefs.GetForActivity((ActivityType)999);

        // Assert
        unknownPrefs.DisplayProfile.Should().Be(DisplayProfile.Neutral);
        unknownPrefs.PowerPolicy.Should().Be(PowerPolicy.Balanced);
        unknownPrefs.BackgroundPolicy.Should().Be(BackgroundPolicy.Normal);
        unknownPrefs.Enabled.Should().BeTrue();
    }

    [Fact]
    public void BlockedProcesses_ContainsSystemCriticalProcesses()
    {
        // Arrange
        var prefs = UserPreferences.Default;

        // Act & Assert
        prefs.BlockedProcesses.Should().Contain("explorer");
        prefs.BlockedProcesses.Should().Contain("dwm");
        prefs.BlockedProcesses.Should().Contain("lsass");
        prefs.BlockedProcesses.Should().Contain("svchost");
        prefs.BlockedProcesses.Should().Contain("services");
        prefs.BlockedProcesses.Should().Contain("windowsupdate");
    }

    [Fact]
    public void PrivacyDefaults_AreReasonable()
    {
        // Arrange
        var prefs = UserPreferences.Default;

        // Act & Assert
        prefs.Privacy.CollectWindowTitles.Should().BeFalse();
        prefs.Privacy.CollectCommandLines.Should().BeFalse();
        prefs.Privacy.AuditRetention.Should().Be(TimeSpan.FromDays(30));
        prefs.Privacy.TelemetryRetention.Should().Be(TimeSpan.FromDays(30));
    }

    [Fact]
    public void AdvancedDefaults_AreReasonable()
    {
        // Arrange
        var prefs = UserPreferences.Default;

        // Act & Assert
        prefs.Advanced.MinPolicyChangeInterval.Should().Be(TimeSpan.FromMinutes(2));
        prefs.Advanced.TelemetryInterval.Should().Be(TimeSpan.FromSeconds(30));
        prefs.Advanced.DebugLogging.Should().BeFalse();
        prefs.Advanced.ExperimentalFeatures.Should().BeFalse();
    }
}
