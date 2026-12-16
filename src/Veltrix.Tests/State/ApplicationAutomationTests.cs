namespace Veltrix.Tests.State;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Veltrix.Service.Monitoring;
using Xunit;

public sealed class ApplicationAutomationTests
{
    [Fact]
    public void AnExternalBrightnessChangeIsLocalToThisCapabilityAndActivation()
    {
        var brightness = new ApplicationAutomation.SessionCapability<int?>();
        var saver = new ApplicationAutomation.SessionCapability<bool?>();
        Assert.True(brightness.Begin(20, "panel"));
        brightness.Complete(20, "panel", "Verified");
        Assert.False(brightness.Observe(20, "panel"));
        Assert.True(brightness.Observe(70, "panel"));
        brightness.ResetRequest();
        Assert.False(brightness.Begin(20, "panel"));
        Assert.True(saver.Begin(true, PowerSource.Battery));
        var nextActivation = new ApplicationAutomation.SessionCapability<int?>();
        Assert.True(nextActivation.Begin(20, "panel"));
    }

    [Theory]
    [InlineData(ApplicationSaver.Unchanged, 20, null)]
    [InlineData(ApplicationSaver.Disable, 20, false)]
    [InlineData(ApplicationSaver.FollowGlobal, 20, true)]
    [InlineData(ApplicationSaver.FollowGlobal, 35, null)]
    [InlineData(ApplicationSaver.FollowGlobal, 55, false)]
    public void OnlyFollowGlobalConsultsTheBatteryBreakpoints(ApplicationSaver selection, int percent, bool? expected)
    {
        var battery = new BatteryInfo(percent, PowerSource.Battery, false, null, null, null);
        var prefs = UserPreferences.Default with
        {
            EnergySaver = EnergySaverPreference.Automatic,
            EnergySaverRules = new() { UseBatteryBreakpoints = true, EnableAtPercent = 25, DisableAtPercent = 50 }
        };
        Assert.Equal(expected, ApplicationAutomation.SelectSaver(selection, prefs, battery));
    }
}
