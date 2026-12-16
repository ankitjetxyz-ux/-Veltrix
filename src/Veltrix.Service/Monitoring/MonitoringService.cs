namespace Veltrix.Service.Monitoring;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Veltrix.Service.State;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

public sealed class MonitoringService(ITelemetryCapability telemetry, IStateStore stateStore,
    ILogger<MonitoringService> logger, IOptions<MonitoringOptions> options,
    ApplicationAutomation? applications = null) : BackgroundService
{
    private readonly SemaphoreSlim _wake = new(0, 1);
    private MonitoringSample? _latest;
    private DateTimeOffset _lastCleanup = DateTimeOffset.MinValue;
    private DateTimeOffset _lastTelemetry = DateTimeOffset.MinValue;

    public MonitoringSample? Latest => Volatile.Read(ref _latest);

    public void RequestRefresh()
    {
        applications?.RequestRefresh();
        try { _wake.Release(); }
        catch (SemaphoreFullException) { }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = options.Value.MonitoringInterval;
            try
            {
                if (applications?.Utility.Mode == UtilityMode.Disabled)
                {
                    Volatile.Write(ref _latest, null);
                    await _wake.WaitAsync(TimeSpan.FromSeconds(30), stoppingToken);
                    continue;
                }
                var state = await telemetry.CollectAsync(stoppingToken);
                var preferences = await stateStore.LoadPreferencesAsync(stoppingToken) ?? UserPreferences.FirstRun;
                var application = applications?.Latest;
                var entry = new AuditEntry
                {
                    Timestamp = state.Timestamp, ForegroundProcess = application?.Application.Name ?? "",
                    ActivityType = ActivityType.Unknown, ProposedAction = new NoAction { Reason = "Telemetry sample" },
                    Reason = DecisionReason.Create("Foreground application", new Dictionary<string, object>(),
                        application?.Status ?? "Waiting for foreground application"),
                    SafetyChecks = []
                };
                Volatile.Write(ref _latest, new MonitoringSample(state, entry, preferences.EnergySaver));

                var interval = preferences.Advanced.TelemetryInterval > TimeSpan.Zero
                    ? preferences.Advanced.TelemetryInterval : options.Value.TelemetryInterval;
                if (state.Timestamp - _lastTelemetry >= interval &&
                    (stateStore is not SqliteStateStore sqlite || sqlite.CanPersistHistory()))
                {
                    await stateStore.StoreTelemetryAsync(TelemetrySnapshot.FromSystemState(state,
                        entry.ForegroundProcess, ActivityType.Unknown,
                        applications?.Utility.Mode == UtilityMode.Active || applications is null && preferences.AutomationEnabled), stoppingToken);
                    _lastTelemetry = state.Timestamp;
                }
                if (state.Timestamp - _lastCleanup >= TimeSpan.FromHours(1))
                {
                    await stateStore.CleanupAsync(preferences.Privacy.AuditRetention,
                        preferences.Privacy.TelemetryRetention, stoppingToken);
                    _lastCleanup = state.Timestamp;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Could not collect system telemetry");
                delay = TimeSpan.FromSeconds(10);
            }
            await _wake.WaitAsync(delay, stoppingToken);
        }
    }
}

public sealed record MonitoringSample(SystemState State, AuditEntry Decision, EnergySaverPreference EnergySaverPreference);

public sealed class MonitoringOptions
{
    public TimeSpan MonitoringInterval { get; set; } = TimeSpan.FromSeconds(2);
    public TimeSpan TelemetryInterval { get; set; } = TimeSpan.FromSeconds(10);
}
