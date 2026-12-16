namespace Veltrix.Tests.State;

using Veltrix.Core.Models;
using Veltrix.Service.Monitoring;
using Xunit;

public sealed class ApplicationIdentityTests
{
    private const string Executable = @"C:\Apps\Player.exe";

    [Fact]
    public void PackagedForegroundResolvesProfilePreviouslySavedByPath()
    {
        var saved = new DiscoveredApplication("exe:saved", "Player", Executable);
        var foreground = new DiscoveredApplication("package:new", "Player", Executable.ToLowerInvariant(), "family!Main");
        var matched = WindowsApplications.UseSavedIdentity(foreground, WindowsApplications.IndexSavedIdentities([saved]));
        Assert.Equal(saved.Id, matched.Id);
        Assert.Equal(foreground.AppUserModelId, matched.AppUserModelId);
    }

    [Fact]
    public void AppsSharingAnExecutableDoNotInheritEachOthersProfile()
    {
        var first = new DiscoveredApplication("package:first", "Player A", Executable, "family!First");
        var second = new DiscoveredApplication("package:second", "Player B", Executable, "family!Second");
        var third = new DiscoveredApplication("package:third", "Player C", Executable, "family!Third");
        var saved = WindowsApplications.IndexSavedIdentities([first, second]);
        Assert.Equal(second.Id, WindowsApplications.UseSavedIdentity(second with { Id = "detected" }, saved).Id);
        Assert.Equal(third.Id, WindowsApplications.UseSavedIdentity(third, saved).Id);
        var generic = new DiscoveredApplication("exe:detected", "Player", Executable);
        Assert.Equal(generic.Id, WindowsApplications.UseSavedIdentity(generic, saved).Id);
    }
}
