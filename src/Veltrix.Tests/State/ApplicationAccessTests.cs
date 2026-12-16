namespace Veltrix.Tests.State;

using Veltrix.Core.Models;
using Veltrix.Service.Monitoring;
using Xunit;

public sealed class ApplicationAccessTests
{
    private const string App = "exe:protected-app";

    [Fact]
    public void NativePromptAndItsOwnerDoNotRearmPromptForTheSameWindow()
    {
        var activation = new AccessPromptActivation();
        Assert.True(activation.Observe(100));
        Assert.False(activation.Observe(200, transient: true));
        Assert.False(activation.Observe(201, transient: true));
        Assert.False(activation.Observe(0));
        Assert.False(activation.Observe(100));
        Assert.False(activation.Observe(100));
    }

    [Fact]
    public void SwitchingAwayAndReturningAllowsANewPrompt()
    {
        var activation = new AccessPromptActivation();
        Assert.True(activation.Observe(100));
        Assert.False(activation.Observe(200, transient: true));
        Assert.True(activation.Observe(300));
        Assert.True(activation.Observe(100));
        Assert.False(activation.Observe(100));
    }

    [Fact]
    public void VerificationLastsUntilAllObservedAppProcessesExit()
    {
        var first = new ApplicationProcess(1, 100);
        var second = new ApplicationProcess(2, 200);
        var later = new ApplicationProcess(1, 300);
        var live = new HashSet<ApplicationProcess> { first, second };
        var access = new ApplicationAccessSessions();

        Assert.False(access.TryUse(App, first, live.Contains));
        access.Grant(App, [first]);
        Assert.True(access.TryUse(App, first, live.Contains));
        Assert.True(access.TryUse(App, second, live.Contains));
        Assert.False(access.TryUse("exe:other-app", second, live.Contains));
        live.Remove(first);
        Assert.True(access.TryUse(App, second, live.Contains));
        live.Remove(second);
        live.Add(later);
        Assert.False(access.TryUse(App, later, live.Contains));
    }

    [Fact]
    public void RevocationOrAnUnknownProcessRequiresVerification()
    {
        var process = new ApplicationProcess(1, 100);
        var access = new ApplicationAccessSessions();
        access.Grant(App, [process]);
        Assert.False(access.TryUse(App, new(2, 0), _ => true));
        access.Revoke(App);
        Assert.False(access.TryUse(App, process, _ => true));
    }

    [Fact]
    public void LegacyLockModesStayEnabledAndAnExplicitDisabledControlWins()
    {
        var profile = new ApplicationProfile(new(App, "Protected app")) { Lock = ApplicationLock.EveryActivation };
        Assert.True(ApplicationAutomation.LocksApp(profile));
        Assert.False(ApplicationAutomation.LocksApp(profile with { Enabled = false }));
        Assert.False(ApplicationAutomation.LocksApp(profile with
        {
            Controls = new() { [SystemControlIds.WindowsHello] = new(nameof(ApplicationLock.OnLaunch), Enabled: false) }
        }));
    }
}
