namespace Veltrix.Service.Monitoring;

using Veltrix.Core.Models;
using Microsoft.Extensions.Logging;
using static Veltrix.Core.Models.SystemControlIds;

public sealed partial class ApplicationAutomation
{
    private readonly Guid _agentInstance = Guid.NewGuid();
    private long _liveRevision;
    internal event Action? LiveChanged;

    internal ApplicationLiveStatus ReadLiveStatus()
    {
        lock (_foregroundGate)
        {
            var capabilities = Capabilities;
            return new(_agentInstance, _liveRevision, AgentProtocol.CurrentVersion, Latest, Utility,
                capabilities.EnergySaver, ManualSaverResult, capabilities.Brightness, capabilities.PowerLabel, capabilities.CanControlSaver,
                EnergySaverOverride: Volatile.Read(ref _saverOverrideActive));
        }
    }

    private void SignalLiveChange()
    {
        lock (_foregroundGate) _liveRevision++;
        LiveChanged?.Invoke();
    }

    private bool PublishLatest(ApplicationExecution? execution, CancellationToken token = default)
    {
        lock (_foregroundGate)
        {
            if (token.IsCancellationRequested || execution is not null &&
                (execution.SessionId != _generation || Utility.Mode == UtilityMode.Disabled || token.CanBeCanceled &&
                    (profiles.Current.Profiles.GetValueOrDefault(execution.Application.Id)?.Version ?? 0) != execution.ProfileVersion))
                return false;

            var previous = Latest;
            if (ReferenceEquals(execution, previous) || execution is not null && previous is not null &&
                (execution with { ControlResults = previous.ControlResults }) == previous &&
                (execution.ControlResults ?? []).SequenceEqual(previous.ControlResults ?? []))
                return true;

            Volatile.Write(ref _latest, execution);
            SignalLiveChange();
            return true;
        }
    }

    private void PublishControl(ControlExecution control, CancellationToken token)
    {
        lock (_foregroundGate)
        {
            if (Latest is not { } active || active.SessionId != control.ActivationId ||
                active.Application.Id != control.ApplicationId || token.IsCancellationRequested ||
                (profiles.Current.Profiles.GetValueOrDefault(active.Application.Id)?.Version ?? 0) != active.ProfileVersion) return;
            var existing = active.ControlResults ?? [];
            var results = existing.Any(result => result.Id == control.Id)
                ? existing.Select(result => result.Id == control.Id ? control : result).ToArray()
                : existing.Append(control).ToArray();
            var capabilities = Capabilities;
            if (control.Id == Brightness && int.TryParse(control.Actual, out var brightness))
                capabilities = capabilities with { Brightness = brightness };
            if (control.Id == EnergySaver && bool.TryParse(control.Actual, out var saver))
                capabilities = capabilities with { EnergySaver = saver };
            if (control.Id == PowerMode)
                capabilities = capabilities with { PowerLabel = control.Actual };
            PublishCapabilities(capabilities);
            PublishLatest(active with
            {
                ControlResults = results,
                Status = ExecutionStatus(results),
                Brightness = capabilities.Brightness,
                EnergySaver = capabilities.EnergySaver,
                Power = capabilities.PowerLabel
            }, token);
        }
    }

    private static string ExecutionStatus(IReadOnlyList<ControlExecution> results)
    {
        if (results.Count == 0) return "No settings apply in this activation";
        if (results.Any(result => result.Outcome == ControlOutcome.Pending)) return "Applying configuration";
        if (results.Any(result => result.Outcome is ControlOutcome.Failed or ControlOutcome.PermissionRequired or ControlOutcome.Unsupported))
            return results.Any(result => result.IsVerified) ? "Partially applied" : "Configuration needs attention";
        if (results.Any(result => result.Outcome == ControlOutcome.Waiting)) return "Waiting for a capability";
        if (results.Any(result => result.Outcome == ControlOutcome.Overridden)) return "Manual override";
        return "Configuration active";
    }

    private void PublishCapabilities(ApplicationCapabilities value)
    {
        lock (_foregroundGate)
        {
            var previous = Capabilities;
            Volatile.Write(ref _capabilities, value);
            if (value.EnergySaver != previous.EnergySaver || value.Brightness != previous.Brightness ||
                value.PowerLabel != previous.PowerLabel || value.CanControlSaver != previous.CanControlSaver) SignalLiveChange();
        }
    }

    private void PublishSaverDetail(string? value)
    {
        if (Interlocked.Exchange(ref _manualSaverResult, value) != value) SignalLiveChange();
    }

    private void BeginProfileDisplay(Session session, ApplicationProfile profile,
        IReadOnlyDictionary<string, ProfileControl> settings, PowerSource source, CancellationToken token)
    {
        var previous = Latest;
        var previousResults = previous?.SessionId == session.Generation && previous.ProfileVersion == profile.Version
            ? previous.ControlResults ?? [] : [];
        var names = bridge.Describe(null).ToDictionary(control => control.Id, control => control.Name, StringComparer.Ordinal);
        var results = settings.Where(pair => pair.Value.Enabled && (pair.Value.Source is null || pair.Value.Source == source) &&
            pair.Key is not WindowsHello and not Companion).Select(pair =>
        {
            var existing = previousResults.FirstOrDefault(result => result.Id == pair.Key && result.Saved == pair.Value.Value);
            return existing ?? new ControlExecution(session.Application.Id, session.Generation, pair.Key,
                names.GetValueOrDefault(pair.Key) ?? pair.Key, null, pair.Value.Value, null, "", ControlOutcome.Pending, 0,
                Saved: pair.Value.Value);
        }).ToArray();
        var snapshot = previous?.SessionId == session.Generation && previous.ProfileVersion == profile.Version
            ? previous : new ApplicationExecution(session.Generation, session.Application, session.Started, profile.Version, "");
        PublishLatest(snapshot! with { Status = ExecutionStatus(results), ControlResults = results }, token);
    }

    private sealed record BrightnessAttempt(ApplicationExecutionBridge.Brightness? Actual, ControlExecution? Result,
        ApplicationExecutionBridge.Brightness? Ownership = null, bool ReleasedOwnership = false);

    private async Task<BrightnessAttempt> ReconcileBrightnessAsync(WindowsApplications.Foreground target,
        Session session, ProfileControl? setting, int? desired, bool restoreBaseline, Func<bool> current, CancellationToken token)
    {
        ApplicationExecutionBridge.Brightness? actual = null;
        ApplicationExecutionBridge.Brightness? original = null;
        bool released = false;
        long? duration = null;
        try
        {
            actual = bridge.ReadBrightness();
            original = actual;
            released = session.Brightness.Observe(actual?.Value, BrightnessIdentity(actual), setting?.RespectManualOverride != false) ||
                (_managedBrightness is { } managed && actual is not null && !SameBrightness(managed, actual));
            if (desired is int value && current())
            {
                if (actual is null) session.Brightness.Result = "Waiting for a controllable display";
                else if (session.Brightness.Begin(value, BrightnessIdentity(actual), setting?.Timing == ControlTiming.OnActivation))
                {
                    var started = System.Diagnostics.Stopwatch.StartNew();
                    var applied = await bridge.SetBrightnessAsync(actual, value, current);
                    duration = started.ElapsedMilliseconds;
                    actual = applied.Actual;
                    session.Brightness.Complete(actual?.Value, BrightnessIdentity(actual), applied.Result);
                    if (applied.Result.StartsWith("Verified", StringComparison.Ordinal) && actual?.Value != original?.Value &&
                        (restoreBaseline || setting?.Restore == false)) released = true;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Application brightness could not be changed");
            session.Brightness.Result = "Brightness control failed. See the agent log.";
        }

        ControlExecution? result = null;
        if (setting is not null && desired.HasValue)
        {
            var effectiveTarget = original?.Levels.MinBy(level => Math.Abs(level - desired.Value)).ToString() ?? setting.Value;
            result = LegacyResult(Brightness, "Brightness", "Windows WMI or DDC/CI",
                effectiveTarget, original?.Value.ToString(), actual?.Value.ToString(), session.Brightness.Result,
                target, session.Generation, session.Brightness.Overridden, duration ?? 0) with { Saved = setting.Value };
            result = session.RecordLegacy(result, duration.HasValue);
            PublishControl(result, token);
        }

        var ownership = !restoreBaseline && setting?.Restore != false && duration.HasValue && actual is not null &&
            actual.Value != original?.Value && session.Brightness.Result?.StartsWith("Verified", StringComparison.Ordinal) == true
            ? original : null;
        return new(actual, result, ownership, released);
    }

    private void PublishBrightness(ApplicationExecutionBridge.Brightness? brightness) => PublishCapabilities(Capabilities with
    {
        Brightness = brightness?.Value, MinBrightness = brightness?.Levels.FirstOrDefault(),
        MaxBrightness = brightness?.Levels.LastOrDefault()
    });
}
