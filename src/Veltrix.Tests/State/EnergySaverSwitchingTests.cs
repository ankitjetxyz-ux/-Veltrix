namespace Veltrix.Tests.State;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Veltrix.Service.Hosting;
using Veltrix.Service.Monitoring;
using Veltrix.Service.State;
using Moq;
using Xunit;

public sealed class EnergySaverSwitchingTests
{
    [Fact]
    public void BriefAppSwitchesKeepTheConfirmedActivityAndUseFreshWorkloads()
    {
        var stabilizer = new ActivityStabilizer();
        var time = DateTimeOffset.UnixEpoch;
        var reading = Activity(ActivityType.Reading, "reader");
        var gaming = Activity(ActivityType.Gaming, "game") with
        {
            ConcurrentWorkloads = [new ConcurrentWorkload(2, "compiler", 30)]
        };

        Assert.Equal(ActivityType.Reading, stabilizer.Observe(reading, time).Type);
        var transient = stabilizer.Observe(gaming, time.AddSeconds(1));
        Assert.Equal(ActivityType.Reading, transient.Type);
        Assert.Single(transient.ConcurrentWorkloads);
        Assert.Equal(ActivityType.Reading, stabilizer.Observe(reading, time.AddSeconds(2)).Type);
        Assert.Equal(ActivityType.Reading, stabilizer.Observe(gaming, time.AddSeconds(3)).Type);
        Assert.Equal(ActivityType.Reading, stabilizer.Observe(gaming, time.AddSeconds(5)).Type);
        Assert.Equal(ActivityType.Gaming, stabilizer.Observe(gaming, time.AddSeconds(6)).Type);
    }

    [Fact]
    public async Task UnknownAndNeutralAppsKeepTheOwnedThresholdUntilAConfirmedChange()
    {
        var fixture = new Fixture();
        await fixture.Observe(ActivityType.Reading);
        fixture.Advance(5);
        Assert.True((await fixture.Observe(ActivityType.Reading)).Actual);

        fixture.Advance(1);
        Assert.True((await fixture.Observe(ActivityType.Unknown)).Actual);
        fixture.Advance(1);
        Assert.True((await fixture.Observe(ActivityType.Coding)).Actual);
        fixture.Advance(1);
        Assert.True((await fixture.Observe(ActivityType.Gaming)).Actual);
        fixture.Advance(1);
        Assert.True((await fixture.Observe(ActivityType.Reading)).Actual);
        Assert.Equal(new uint[] { 100 }, fixture.Power.Writes);

        fixture.Advance(30);
        Assert.True((await fixture.Observe(ActivityType.Gaming)).Actual);
        fixture.Advance(5);
        Assert.False((await fixture.Observe(ActivityType.Gaming)).Actual);
        Assert.Equal(new uint[] { 100, 30 }, fixture.Power.Writes);
    }

    [Fact]
    public async Task AnAlreadyMatchingStateDoesNotBecomeAPermanentManualOverride()
    {
        var fixture = new Fixture { EnergySaver = true };
        Assert.True((await fixture.Observe(ActivityType.Reading)).Actual);
        Assert.Empty(fixture.Power.Writes);

        fixture.Advance(5);
        fixture.EnergySaver = false;
        Assert.True((await fixture.Observe(ActivityType.Reading)).Actual);
        Assert.Equal(new uint[] { 100 }, fixture.Power.Writes);
    }

    [Fact]
    public async Task ABriefStatusMismatchDoesNotDiscardVerifiedOwnership()
    {
        var fixture = new Fixture();
        await fixture.Observe(ActivityType.Reading);
        fixture.Advance(5);
        Assert.True((await fixture.Observe(ActivityType.Reading)).Actual);

        fixture.Advance(2);
        fixture.EnergySaver = false;
        Assert.Contains("Checking", (await fixture.Observe(ActivityType.Reading)).Status);
        fixture.Advance(2);
        fixture.EnergySaver = true;
        Assert.True((await fixture.Observe(ActivityType.Reading)).Actual);
        Assert.Equal(new uint[] { 100 }, fixture.Power.Writes);
    }

    [Fact]
    public async Task TransientWindowsFailuresBackOffAndCanRecoverWithoutChangingApps()
    {
        var fixture = new Fixture();
        fixture.Power.FailuresLeft = 2;
        await fixture.Observe(ActivityType.Reading);
        fixture.Advance(5);
        Assert.False((await fixture.Observe(ActivityType.Reading)).Actual);
        fixture.Advance(1);
        await fixture.Observe(ActivityType.Unknown);
        fixture.Advance(5);
        await fixture.Observe(ActivityType.Reading);
        fixture.Advance(5);
        Assert.False((await fixture.Observe(ActivityType.Reading)).Actual);
        Assert.Single(fixture.Power.Writes);
        fixture.Advance(4);
        Assert.False((await fixture.Observe(ActivityType.Reading)).Actual);
        fixture.Advance(30);
        Assert.True((await fixture.Observe(ActivityType.Reading)).Actual);
        Assert.Equal(new uint[] { 100, 100, 100 }, fixture.Power.Writes);
    }

    [Fact]
    public async Task PluggingInOrPausingStillRestoresTheBatteryThreshold()
    {
        var fixture = new Fixture();
        await fixture.Observe(ActivityType.Reading);
        fixture.Advance(5);
        Assert.True((await fixture.Observe(ActivityType.Reading)).Actual);

        fixture.Source = PowerSource.Unknown;
        await fixture.Observe(ActivityType.Unknown);
        Assert.Equal(new uint[] { 100 }, fixture.Power.Writes);
        fixture.Source = PowerSource.AC;
        await fixture.Observe(ActivityType.Reading);
        Assert.Equal(new uint[] { 100, 30 }, fixture.Power.Writes);

        fixture.Source = PowerSource.Battery;
        await fixture.Observe(ActivityType.Reading);
        fixture.Advance(5);
        Assert.True((await fixture.Observe(ActivityType.Reading)).Actual);
        fixture.Preferences = fixture.Preferences with { AutomationEnabled = false };
        Assert.False((await fixture.Observe(ActivityType.Reading)).Actual);
        Assert.Equal(new uint[] { 100, 30, 100, 30 }, fixture.Power.Writes);
    }

    [Fact]
    public async Task BatteryBreakpointsHandleSkippedPercentagesAndRepeatWithHysteresis()
    {
        var fixture = new Fixture();
        fixture.Preferences = fixture.Preferences with
        {
            EnergySaverRules = new EnergySaverRules { UseBatteryBreakpoints = true }
        };

        fixture.Percent = 32;
        Assert.False((await fixture.Observe(ActivityType.Reading)).Actual);
        fixture.Percent = 29;
        Assert.True((await fixture.Observe(ActivityType.Gaming)).Actual);
        fixture.Percent = 31;
        Assert.True((await fixture.Observe(ActivityType.Gaming)).Actual);
        fixture.Percent = 46;
        Assert.False((await fixture.Observe(ActivityType.Reading)).Actual);
        fixture.Advance(2);
        fixture.Percent = 28;
        Assert.True((await fixture.Observe(ActivityType.Unknown)).Actual);
        Assert.Equal(new uint[] { 100, 30, 100 }, fixture.Power.Writes);
    }

    [Fact]
    public async Task AManualChoiceIgnoresTheActivityDelayAndSkipsAnAlreadyMatchingState()
    {
        var fixture = new Fixture();
        fixture.Preferences = fixture.Preferences with { EnergySaver = EnergySaverPreference.AlwaysOn };
        Assert.True((await fixture.Observe(ActivityType.Unknown)).Actual);
        Assert.True((await fixture.Observe(ActivityType.Gaming)).Actual);
        Assert.Equal(new uint[] { 100 }, fixture.Power.Writes);
    }

    [Fact]
    public async Task ANewPreferenceSupersedesAnUncommittedWrite()
    {
        var fixture = new Fixture();
        fixture.Preferences = fixture.Preferences with { EnergySaver = EnergySaverPreference.AlwaysOn };
        fixture.AfterSavingRestorePoint = () =>
            fixture.Preferences = fixture.Preferences with { EnergySaver = EnergySaverPreference.AlwaysOff };

        Assert.Contains("newer", (await fixture.Observe(ActivityType.Unknown)).Status);
        Assert.False((await fixture.Observe(ActivityType.Reading)).Actual);
        Assert.Empty(fixture.Power.Writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AConfirmedExternalChangeCanPauseUntilTheUserResumes(bool useResumeCommand)
    {
        var fixture = new Fixture();
        var rules = new EnergySaverRules { OverrideMode = EnergySaverOverrideMode.UntilResumed };
        fixture.Preferences = fixture.Preferences with { EnergySaverRules = rules };
        await fixture.Observe(ActivityType.Reading);
        fixture.Advance(5);
        Assert.True((await fixture.Observe(ActivityType.Reading)).Actual);

        fixture.EnergySaver = false;
        await fixture.Observe(ActivityType.Reading);
        fixture.Advance(4);
        Assert.False((await fixture.Observe(ActivityType.Reading)).Actual);
        fixture.Advance(2);
        Assert.Equal(new uint[] { 100, 30 }, fixture.Power.Writes);
        if (useResumeCommand) fixture.ResumePolicy();
        else fixture.Preferences = fixture.Preferences with { EnergySaverRules = rules with { ResumeRequest = Guid.NewGuid() } };
        Assert.True((await fixture.Observe(ActivityType.Reading)).Actual);
        Assert.Equal(new uint[] { 100, 30, 100 }, fixture.Power.Writes);
    }

    [Fact]
    public async Task ForegroundProfilesCanSwitchSaverBothWaysAndNeverDisableItAtCriticalCharge()
    {
        var fixture = new Fixture();
        Assert.True((await fixture.ApplyProfile(true, () => true)).Actual);
        Assert.False((await fixture.ApplyProfile(false, () => true)).Actual);
        Assert.True((await fixture.ApplyProfile(true, () => true)).Actual);
        fixture.Percent = 15;
        Assert.True((await fixture.ApplyProfile(false, () => true)).Actual);
        Assert.Equal(new uint[] { 100, 30, 100 }, fixture.Power.Writes);
    }

    [Fact]
    public async Task SupersededForegroundProfileDoesNotWriteItsPendingThreshold()
    {
        var fixture = new Fixture();
        var current = true;
        fixture.AfterSavingRestorePoint = () => current = false;
        Assert.False((await fixture.ApplyProfile(true, () => current)).Actual);
        Assert.Empty(fixture.Power.Writes);
    }

    private static ActivityContext Activity(ActivityType type, string process) => new()
    {
        Type = type, Confidence = 0.9, ForegroundProcessId = 1, ForegroundProcessName = process,
        ForegroundProcessPath = "", DetectedAt = DateTimeOffset.UnixEpoch, Duration = TimeSpan.Zero
    };

    private sealed class Fixture
    {
        private readonly TestClock _clock = new();
        private readonly EnergySaverSession _session;
        public FakePower Power { get; }
        public PowerSource Source { get; set; } = PowerSource.Battery;
        public bool EnergySaver { get; set; }
        public int Percent { get; set; } = 50;
        public Action? AfterSavingRestorePoint { get; set; }
        public UserPreferences Preferences { get; set; } = UserPreferences.Default with { EnergySaver = EnergySaverPreference.Automatic };

        public Fixture()
        {
            var store = new Mock<IStateStore>();
            var audit = new Mock<IAuditLogger>();
            var telemetry = new Mock<ITelemetryCapability>();
            RestorePoint? point = null;
            Power = new FakePower(value => EnergySaver = Source == PowerSource.Battery && value != 0 && value >= Percent);
            telemetry.Setup(t => t.GetBatteryInfoAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() =>
                new BatteryInfo(Percent, Source, Source == PowerSource.AC, null, null, null, EnergySaver));
            store.Setup(s => s.GetRestorePointsAsync(RestorePoint.SettingCategory.EnergySaverThreshold, It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => point is null ? [] : [point]);
            store.Setup(s => s.LoadPreferencesAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => Preferences);
            store.Setup(s => s.SaveRestorePointAsync(It.IsAny<RestorePoint>(), It.IsAny<CancellationToken>()))
                .Callback<RestorePoint, CancellationToken>((saved, _) =>
                {
                    point = saved with { Id = 1 };
                    AfterSavingRestorePoint?.Invoke();
                })
                .Returns(Task.CompletedTask);
            store.Setup(s => s.MarkRestorePointUsedAsync(1, It.IsAny<CancellationToken>()))
                .Callback(() => point = null).Returns(Task.CompletedTask);
            audit.Setup(a => a.LogAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>())).ReturnsAsync(4);
            audit.Setup(a => a.UpdateAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            _session = new EnergySaverSession(Power, telemetry.Object, store.Object, audit.Object, _clock);
        }

        public void Advance(int seconds) => _clock.Now = _clock.Now.AddSeconds(seconds);
        public void ResumePolicy() => _session.ResumePolicy();

        public Task<(bool? Actual, string Status)> ApplyProfile(bool desired, Func<bool> current)
        {
            var state = SystemState.Create(battery: Percent, powerSource: Source) with { EnergySaverEnabled = EnergySaver };
            var entry = AuditEntry.ForSkipped(Activity(ActivityType.Unknown, "App"), state, DecisionResult.NoAction("test", []));
            return _session.ApplyProfileAsync(desired, entry, current, CancellationToken.None);
        }

        public Task<(bool? Actual, string Status)> Observe(ActivityType type)
        {
            var activity = Activity(type, type.ToString());
            var state = SystemState.Create(battery: Percent, powerSource: Source) with { EnergySaverEnabled = EnergySaver };
            var entry = AuditEntry.ForSkipped(activity, state, DecisionResult.NoAction("test", []));
            return _session.ReconcileAsync(activity, state, Preferences, entry, CancellationToken.None);
        }
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakePower(Action<uint> changed) : IBatteryEnergySaverSettings
    {
        private readonly Guid _scheme = Guid.NewGuid();
        private uint _threshold = 30;
        public List<uint> Writes { get; } = [];
        public int FailuresLeft { get; set; }

        public Guid? GetActiveScheme() => _scheme;

        public uint Read(Guid scheme, out uint value)
        {
            value = _threshold;
            return 0;
        }

        public string? Write(Guid scheme, uint value)
        {
            Writes.Add(value);
            if (FailuresLeft > 0)
            {
                FailuresLeft--;
                return "Temporary Windows failure.";
            }
            _threshold = value;
            changed(value);
            return null;
        }
    }
}
