namespace Veltrix.Tests.State;

using Veltrix.Core.Models;
using Veltrix.Service.Monitoring;
using Xunit;

public sealed class SystemControlExecutionTests
{
    private static readonly SystemControl Volume = new(SystemControlIds.AppVolume, "Application volume", "Audio",
        ControlKind.Range, ControlScope.Application, "Test audio", "Independent read-back", Minimum: 0, Maximum: 100);
    private static readonly WindowsApplications.Foreground Target = new(new("exe:test", "Test"), 0, 1, 100);

    [Theory]
    [InlineData(true, ControlOutcome.Verified, "40")]
    [InlineData(false, ControlOutcome.Failed, "70")]
    public async Task ASetterRequiresIndependentReadBack(bool applies, ControlOutcome outcome, string actual)
    {
        var fake = new FakeAudio { Applies = applies, Value = "70" };
        var result = await Apply(fake, () => true);
        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(actual, result.Actual);
        Assert.Equal("70", result.Previous);
        Assert.Equal(1, fake.Writes);
    }

    [Theory]
    [InlineData(CapabilityResult.UnknownError, 100, "panel", true)]
    [InlineData(CapabilityResult.UnknownError, 80, "panel", false)]
    [InlineData(CapabilityResult.UnknownError, 100, "other panel", false)]
    [InlineData(CapabilityResult.Success, 80, "panel", false)]
    public async Task BrightnessStatusUsesReadBackFromTheOriginalDisplay(CapabilityResult driver, int value, string device, bool verified)
    {
        var before = new ApplicationExecutionBridge.Brightness("panel", null, 80, [80, 100]);
        var actual = before with { Panel = device, Value = value };
        var reads = 0;

        var result = await ApplicationExecutionBridge.VerifyBrightnessAsync(before, 100, driver,
            () => ++reads == 1 ? before : actual, () => true);

        Assert.Equal(2, reads);
        Assert.Equal(actual, result.Actual);
        Assert.Equal(verified, result.Result.StartsWith("Verified", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("test session", true, ControlOutcome.Verified)]
    [InlineData("test session", false, ControlOutcome.Failed)]
    [InlineData("replacement session", true, ControlOutcome.Failed)]
    public async Task AnErrorAfterWritingOnlySucceedsWithMatchingReadBack(string session, bool applied, ControlOutcome outcome)
    {
        var fake = new FakeAudio { Value = "70", Applies = applied, SessionAfterWrite = session };

        var result = await Apply(fake, () => true);

        Assert.Equal(outcome, result.Outcome);
    }

    [Fact]
    public async Task DeferredVolumeAppliesWhenTheMatchingSessionAppears()
    {
        var fake = new FakeAudio { Applies = true };
        Assert.Equal(ControlOutcome.Waiting, (await Apply(fake, () => true)).Outcome);
        Assert.Equal(0, fake.Writes);
        fake.Value = "73";
        Assert.Equal(ControlOutcome.Verified, (await Apply(fake, () => true)).Outcome);
        Assert.Equal("40", fake.Value);
    }

    [Fact]
    public async Task ObsoleteOrAlreadyAppliedRequestsDoNotWrite()
    {
        var fake = new FakeAudio { Applies = true, Value = "80" };
        Assert.Equal(ControlOutcome.Cancelled, (await Apply(fake, () => false)).Outcome);
        fake.Value = "40";
        Assert.Equal(ControlOutcome.AlreadyApplied, (await Apply(fake, () => true)).Outcome);
        Assert.Equal(0, fake.Writes);
    }

    [Fact]
    public void TemporaryLegacyFailureRetriesButVerifiedValueSettles()
    {
        var clock = new ManualClock();
        var state = new ApplicationAutomation.SessionCapability<int?>(clock);
        Assert.True(state.Begin(30, "panel"));
        state.Complete(70, "panel", "The display did not report the requested brightness");
        Assert.False(state.Begin(30, "panel"));
        clock.Time += TimeSpan.FromSeconds(2);
        Assert.True(state.Begin(30, "panel"));
        state.Complete(30, "panel", "Verified");
        clock.Time += TimeSpan.FromSeconds(2);
        Assert.False(state.Begin(30, "panel"));
        Assert.True(state.Observe(80, "panel"));
        Assert.False(state.Begin(30, "panel"));
    }

    [Fact]
    public void LegacyProfilesMapToCapabilityValuesWithoutLosingExistingSettings()
    {
        var profile = new ApplicationProfile(Target.App)
        {
            Brightness = 30, Power = PowerPolicy.Balanced, Saver = ApplicationSaver.Enable,
            Lock = ApplicationLock.AfterInactivity, LockMinutes = 11
        };
        var controls = profile.GetControls();
        Assert.Equal("30", controls[SystemControlIds.Brightness].Value);
        Assert.Equal("Balanced", controls[SystemControlIds.PowerMode].Value);
        Assert.Equal("Enable", controls[SystemControlIds.EnergySaver].Value);
        Assert.Equal("AfterInactivity", controls[SystemControlIds.WindowsHello].Value);
        Assert.Equal(11, profile.LockMinutes);
    }

    private static async Task<ControlExecution> Apply(FakeAudio fake, Func<bool> current)
    {
        var read = fake.Read(Volume.Id, Target, PowerSource.AC);
        var (result, _) = await ApplicationExecutionBridge.ExecuteAsync(fake, Volume, "40", read, Target, 7,
            PowerSource.AC, current, CancellationToken.None);
        return result;
    }

    private sealed class FakeAudio : IApplicationControlProvider
    {
        public string? Value { get; set; }
        public bool Applies { get; init; }
        public int Writes { get; private set; }
        public string? SessionAfterWrite { get; init; }
        private string _session = "test session";

        public bool Handles(string id) => id == Volume.Id;
        public IEnumerable<SystemControl> Describe(DiscoveredApplication? app, WindowsApplications.Foreground? foreground) => [Volume];
        public ControlReading? Read(string id, WindowsApplications.Foreground target, PowerSource source) =>
            Value is null ? null : new(Value, _session);
        public void Write(string id, string value, ControlReading expected, WindowsApplications.Foreground target,
            PowerSource source, Func<bool> current)
        {
            Writes++;
            if (Applies && current()) Value = value;
            if (SessionAfterWrite is null) return;
            _session = SessionAfterWrite;
            throw new InvalidOperationException("The driver returned an error.");
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Time { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Time;
    }
}

