namespace Veltrix.Tests.State;

using Veltrix.Core.Models;
using Veltrix.Service.State;
using Veltrix.Service.Monitoring;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

public class SqliteStateStoreTests : IDisposable
{
    private readonly SqliteStateStore _store;
    private readonly string _dbPath;

    public SqliteStateStoreTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"adaptive_test_{Guid.NewGuid():N}", "state.db");
        var options = Options.Create(new StateStoreOptions { DatabasePath = Path.GetDirectoryName(_dbPath) });
        var logger = Mock.Of<ILogger<SqliteStateStore>>();
        _store = new SqliteStateStore(logger, options);
    }

    [Fact]
    public void ApplicationProfilesSurviveRepositoryReloadAndKeepTheirCreationTimeWhenDisabled()
    {
        var first = new ApplicationProfileStore(_store);
        var app = new DiscoveredApplication("package:test!app", "Test");
        first.Save(app.Id, new(app) { Brightness = 20, Saver = ApplicationSaver.Enable }, app);

        var reloaded = new ApplicationProfileStore(_store);
        var original = reloaded.Current.Profiles[app.Id];
        reloaded.Save(app.Id, original with { Enabled = false }, app);
        var updated = new ApplicationProfileStore(_store).Current.Profiles[app.Id];
        Assert.False(updated.Enabled);
        Assert.Equal(20, updated.Brightness);
        Assert.Equal(original.CreatedAt, updated.CreatedAt);
        Assert.Equal(original.Version + 1, updated.Version);
    }

    [Fact]
    public async Task SaveAndLoadPreferences_RoundTrip()
    {
        // Arrange
        var prefs = UserPreferences.Default with
        {
            AutomationEnabled = false,
            MinBatteryForPerformance = 30
        };

        // Act
        await _store.SavePreferencesAsync(prefs);
        var loaded = await _store.LoadPreferencesAsync();

        // Assert
        loaded.Should().NotBeNull();
        loaded!.AutomationEnabled.Should().BeFalse();
        loaded.MinBatteryForPerformance.Should().Be(30);
    }

    [Fact]
    public void NewerSchemaIsRejectedWithoutChangingSavedData()
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _dbPath, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        var newer = AgentProtocol.ConfigurationSchema + 1;
        command.CommandText = $"PRAGMA user_version={newer}";
        command.ExecuteNonQuery();

        var options = Options.Create(new StateStoreOptions { DatabasePath = Path.GetDirectoryName(_dbPath) });
        Assert.Throws<InvalidDataException>(() => new SqliteStateStore(Mock.Of<ILogger<SqliteStateStore>>(), options));
        command.CommandText = "PRAGMA user_version";
        Assert.Equal(newer, Convert.ToInt32(command.ExecuteScalar()));
    }

    [Fact]
    public async Task StoreTelemetry_RetrievesHistory()
    {
        // Arrange
        var snapshot = new TelemetrySnapshot
        {
            Timestamp = DateTimeOffset.UtcNow,
            CpuUsagePercent = 50,
            GpuUsagePercent = 30,
            MemoryPressurePercent = 40,
            BatteryPercent = 80,
            PowerSource = PowerSource.AC,
            ThermalState = ThermalState.Cool,
            ForegroundApp = "code",
            ActivityType = ActivityType.Coding,
            AutomationEnabled = true
        };

        // Act
        await _store.StoreTelemetryAsync(snapshot);
        var history = await _store.GetTelemetryHistoryAsync(limit: 10);

        // Assert
        history.Should().HaveCount(1);
        history[0].CpuUsagePercent.Should().Be(50);
        history[0].ActivityType.Should().Be(ActivityType.Coding);
    }

    [Fact]
    public async Task SaveRestorePoint_RetrievesByCategory()
    {
        // Arrange
        var restorePoint = new RestorePoint
        {
            AuditLogId = await _store.LogAsync(AuditEntry.ForSkipped(
                ActivityContext.ForIdle(TimeSpan.Zero), SystemState.Create(), DecisionResult.NoAction("Fixture", []))),
            Category = RestorePoint.SettingCategory.PowerPolicy,
            PreviousValueJson = "{}",
            CreatedAt = DateTimeOffset.UtcNow
        };

        // Act
        await _store.SaveRestorePointAsync(restorePoint);
        var points = await _store.GetRestorePointsAsync(RestorePoint.SettingCategory.PowerPolicy);

        // Assert
        points.Should().HaveCount(1);
        points[0].Category.Should().Be(RestorePoint.SettingCategory.PowerPolicy);
    }

    [Fact]
    public async Task MarkRestorePointUsed_RemovesFromAvailable()
    {
        // Arrange
        var restorePoint = new RestorePoint
        {
            AuditLogId = await _store.LogAsync(AuditEntry.ForSkipped(
                ActivityContext.ForIdle(TimeSpan.Zero), SystemState.Create(), DecisionResult.NoAction("Fixture", []))),
            Category = RestorePoint.SettingCategory.DisplayProfile,
            PreviousValueJson = "{}",
            CreatedAt = DateTimeOffset.UtcNow
        };
        await _store.SaveRestorePointAsync(restorePoint);

        var points = await _store.GetRestorePointsAsync(RestorePoint.SettingCategory.DisplayProfile);
        var id = points[0].Id;

        // Act
        await _store.MarkRestorePointUsedAsync(id);
        var remaining = await _store.GetRestorePointsAsync(RestorePoint.SettingCategory.DisplayProfile);

        // Assert
        remaining.Should().BeEmpty();
    }

    [Fact]
    public async Task LogAuditEntry_RetrievesWithQuery()
    {
        // Arrange
        var entry = AuditEntry.ForSkipped(
            ActivityContext.ForCoding("code", "C:\\code.exe", 1234, TimeSpan.FromMinutes(10)),
            SystemState.Create(),
            new DecisionResult
            {
                ShouldAct = false,
                Action = new NoAction { Reason = "Test" },
                Reason = DecisionReason.Create("Test", new Dictionary<string, object>(), "Test reason"),
                SafetyChecks = new List<SafetyCheck>(),
                Timestamp = DateTimeOffset.UtcNow
            });

        // Act
        var id = await _store.LogAsync(entry);
        var entries = await _store.QueryAsync(limit: 10);

        // Assert
        entries.Should().HaveCount(1);
        entries[0].Id.Should().Be(id);
        entries[0].ActivityType.Should().Be(ActivityType.Coding);
        entries[0].Applied.Should().BeFalse();
    }

    [Fact]
    public async Task UpdateAuditEntry_PersistsChanges()
    {
        // Arrange
        var entry = AuditEntry.ForSkipped(
            ActivityContext.ForCoding("code", "C:\\code.exe", 1234, TimeSpan.FromMinutes(10)),
            SystemState.Create(),
            new DecisionResult
            {
                ShouldAct = false,
                Action = new NoAction { Reason = "Test" },
                Reason = DecisionReason.Create("Test", new Dictionary<string, object>(), "Test reason"),
                SafetyChecks = new List<SafetyCheck>(),
                Timestamp = DateTimeOffset.UtcNow
            });

        var id = await _store.LogAsync(entry);

        // Act
        var updated = entry with
        {
            Id = id,
            Applied = true,
            ApplyResult = CapabilityResult.Success,
            ApplyDurationMs = 100
        };
        await _store.UpdateAsync(updated);
        var entries = await _store.QueryAsync(limit: 10);

        // Assert
        entries[0].Applied.Should().BeTrue();
        entries[0].ApplyResult.Should().Be(CapabilityResult.Success);
        entries[0].ApplyDurationMs.Should().Be(100);
    }

    [Fact]
    public async Task GetStats_ReturnsCorrectCounts()
    {
        // Arrange
        await _store.StoreTelemetryAsync(new TelemetrySnapshot
        {
            Timestamp = DateTimeOffset.UtcNow,
            CpuUsagePercent = 10,
            MemoryPressurePercent = 20,
            BatteryPercent = 90,
            PowerSource = PowerSource.AC,
            ThermalState = ThermalState.Cool,
            ForegroundApp = "idle",
            ActivityType = ActivityType.Idle,
            AutomationEnabled = true
        });

        // Act
        var stats = await _store.GetStatsAsync();

        // Assert
        stats.TelemetrySnapshotsCount.Should().Be(1);
        stats.DatabaseSizeBytes.Should().BeGreaterThan(0);
    }

    public void Dispose()
    {
        _store.Dispose();
        if (File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }
    }
}
