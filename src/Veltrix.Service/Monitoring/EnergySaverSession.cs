namespace Veltrix.Service.Monitoring;

using Stopwatch = System.Diagnostics.Stopwatch;
using System.Text.Json;
using Veltrix.Core.Capabilities.Windows;
using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Veltrix.Service.Hosting;
using Veltrix.Service.State;

public sealed class EnergySaverSession
{
    private const RestorePoint.SettingCategory Category = RestorePoint.SettingCategory.EnergySaverThreshold;
    private static readonly TimeSpan RestoreSettleTime = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ExternalChangeConfirmation = TimeSpan.FromSeconds(4);
    private readonly IBatteryEnergySaverSettings _power;
    private readonly ITelemetryCapability telemetry;
    private readonly IStateStore store;
    private readonly IAuditLogger audit;
    private readonly TimeProvider _clock;
    private readonly EnergySaverShellController? _shell;
    private int _shellUsable;

    public EnergySaverSession(WindowsPowerPolicyCapability power, ITelemetryCapability telemetry, IStateStore store, IAuditLogger audit)
        : this(new WindowsBatteryEnergySaverSettings(power), telemetry, store, audit, TimeProvider.System)
    {
    }

    internal EnergySaverSession(IBatteryEnergySaverSettings power,
        ITelemetryCapability telemetry, IStateStore store, IAuditLogger audit, TimeProvider clock)
    {
        _power = power;
        this.telemetry = telemetry;
        this.store = store;
        this.audit = audit;
        _clock = clock;
        _shell = telemetry is WindowsTelemetryCapability windows ? new(windows) : null;
    }

    private RestorePoint? _point;
    private ThresholdSnapshot? _baseline;
    private bool _loaded;
    private PolicyKey? _condition;
    private PolicyKey? _overrideFor;
    private PolicyKey? _verified;
    private PolicyKey? _failedFor;
    private DateTimeOffset _conditionSince;
    private DateTimeOffset? _mismatchSince;
    private DateTimeOffset _nextAttempt;
    private DateTimeOffset _settleUntil;
    private string? _lastResult;
    private int _failedAttempts;
    private EnergySaverRules? _rules;
    private bool? _breakpointState;
    private DateTimeOffset _overrideUntil;
    public string ActiveRule { get; private set; } = "Windows managed";
    internal bool? GlobalTarget { get; private set; }

    internal void ResumePolicy()
    {
        _overrideFor = null;
        _overrideUntil = default;
        _failedFor = null;
        _failedAttempts = 0;
        _verified = null;
        _mismatchSince = null;
        _conditionSince = DateTimeOffset.MinValue;
    }

    internal bool CanReadBatteryThreshold() =>
        _power.GetActiveScheme() is Guid scheme && _power.Read(scheme, out _) == 0;

    internal bool CanControl(BatteryInfo battery) => battery.EnergySaverEnabled.HasValue &&
        (battery.PowerSource == PowerSource.Battery && CanReadBatteryThreshold() || Volatile.Read(ref _shellUsable) != 0);

    internal async Task InspectShellAsync(CancellationToken token)
    {
        if (_shell is null) return;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        var result = await _shell.InspectAsync(deadline.Token).WaitAsync(deadline.Token);
        if (result.CanSwitch) Volatile.Write(ref _shellUsable, 1);
    }

    internal async Task<(bool? Actual, string Status)> ApplyProfileAsync(bool desired, AuditEntry context,
        Func<bool> isCurrent, CancellationToken token, bool waitForPanel = false)
    {
        await LoadAsync(token);
        var battery = await telemetry.GetBatteryInfoAsync(token);
        var actual = battery.EnergySaverEnabled;
        if (!isCurrent()) return (actual, "The foreground application changed.");
        if (!desired && battery.PowerSource == PowerSource.Battery && battery.PercentRemaining is >= 0 and < 20)
            return (actual, "Low battery protection keeps Energy Saver under Windows control.");
        if (actual == desired) return (actual, DescribeVerified(desired));
        if (actual is not bool initial) return (actual, "Windows did not report Energy Saver.");
        if (battery.PowerSource == PowerSource.AC)
        {
            if (_verified is { Source: PowerSource.AC }) _verified = null;
            return await ApplyShellAsync(desired, initial, battery.PowerSource, token, isCurrent, waitForPanel);
        }
        if (battery.PowerSource != PowerSource.Battery || battery.PercentRemaining is < 0 or > 100)
            return (actual, "Windows did not report usable battery status.");

        if (_baseline is not null)
        {
            var restore = await RestoreAsync(token, isCurrent);
            battery = await telemetry.GetBatteryInfoAsync(token);
            if (restore is not null) return (battery.EnergySaverEnabled, restore);
            if (!isCurrent() || battery.PowerSource != PowerSource.Battery)
                return (battery.EnergySaverEnabled, "Energy Saver conditions changed before execution.");
            if (!desired && battery.PercentRemaining < 20)
                return (battery.EnergySaverEnabled, "Low battery protection keeps Energy Saver under Windows control.");
            if (battery.EnergySaverEnabled == desired) return (desired, DescribeVerified(desired));
            if (battery.EnergySaverEnabled is not bool refreshed)
                return (battery.EnergySaverEnabled, "Energy Saver changed while preparing the next setting.");
            initial = refreshed;
        }
        if (_power.GetActiveScheme() is not Guid scheme)
            return await ApplyShellAsync(desired, initial, battery.PowerSource, token, isCurrent);
        var key = new PolicyKey(scheme, desired ? EnergySaverPreference.AlwaysOn : EnergySaverPreference.AlwaysOff, desired);
        return await ApplyBatteryAsync(key, initial, UserPreferences.FirstRun, context, token, isCurrent, global: false);
    }

    public async Task<(bool? Actual, string Status)> ReconcileAsync(ActivityContext activity, SystemState state,
        UserPreferences preferences, AuditEntry context, CancellationToken cancellationToken, Func<bool>? isCurrent = null)
    {
        await LoadAsync(cancellationToken);
        var selected = preferences.EnergySaver;
        var enabled = preferences.AutomationEnabled && selected != EnergySaverPreference.WindowsManaged &&
            !preferences.RequireConfirmation;
        var rules = preferences.EnergySaverRules is { IsValid: true } configured ? configured : new();
        if (_rules != rules)
        {
            if (_rules is { } previousRules && previousRules.ResumeRequest != rules.ResumeRequest)
            {
                _overrideFor = null;
                _conditionSince = DateTimeOffset.MinValue;
            }
            if (_rules?.EnableAtPercent != rules.EnableAtPercent || _rules?.DisableAtPercent != rules.DisableAtPercent ||
                _rules?.UseBatteryBreakpoints != rules.UseBatteryBreakpoints)
            {
                _breakpointState = null;
                _failedFor = null;
                _settleUntil = default;
            }
            _rules = rules;
        }

        // Power mode reconciliation runs earlier in the cycle and may have reloaded the active plan.
        var battery = _baseline is not null || enabled
            ? await telemetry.GetBatteryInfoAsync(cancellationToken)
            : new BatteryInfo(state.BatteryPercent, state.PowerSource, state.IsBatteryCharging,
                null, null, null, state.EnergySaverEnabled);
        var actual = battery.EnergySaverEnabled;
        if (!enabled || selected != EnergySaverPreference.Automatic) _breakpointState = null;
        else if (rules.UseBatteryBreakpoints && battery.PowerSource != PowerSource.Unknown && battery.PercentRemaining is >= 0 and <= 100)
        {
            if (battery.PercentRemaining <= rules.EnableAtPercent) _breakpointState = true;
            else if (battery.PercentRemaining >= rules.DisableAtPercent) _breakpointState = false;
            else if (battery.PowerSource == PowerSource.Battery) _breakpointState ??= actual;
        }
        var selection = SelectDesired(activity, battery, preferences, rules, enabled, out var immediate, out var activeRule);
        ActiveRule = activeRule;
        GlobalTarget = selection switch { SaverIntent.On => true, SaverIntent.Off => false, _ => null };
        if (selection == SaverIntent.Release)
        {
            _condition = _overrideFor = _failedFor = null;
            if (_verified is { Global: true }) _verified = null;
            _settleUntil = default;
            if (_baseline is { Global: true })
            {
                var restoreError = await RestoreAsync(cancellationToken, isCurrent);
                if (restoreError is not null) return (actual, restoreError);
                actual = (await telemetry.GetBatteryInfoAsync(cancellationToken)).EnergySaverEnabled;
            }
            return (actual, !enabled ? DisabledStatus(preferences)
                : battery.PowerSource == PowerSource.AC ? "Windows manages Energy Saver while plugged in."
                : battery.PercentRemaining < 20 ? "Windows manages Energy Saver at low charge."
                : "Energy Saver automation is disabled for this activity.");
        }

        if (battery.PowerSource == PowerSource.AC && GlobalTarget is bool pluggedInTarget)
        {
            if (_baseline is { Global: true })
            {
                var restoreError = await RestoreAsync(cancellationToken, isCurrent);
                battery = await telemetry.GetBatteryInfoAsync(cancellationToken);
                if (restoreError is not null) return (battery.EnergySaverEnabled, restoreError);
                if (battery.PowerSource != PowerSource.AC)
                    return (battery.EnergySaverEnabled, "The power source changed before Energy Saver execution.");
                actual = battery.EnergySaverEnabled;
            }
            var acPolicy = new PolicyKey(_power.GetActiveScheme() ?? Guid.Empty, selected, pluggedInTarget, PowerSource.AC, Global: true);
            return await ReconcileShellAsync(acPolicy, actual, rules, cancellationToken, isCurrent);
        }

        if (battery.PowerSource != PowerSource.Battery || battery.PercentRemaining is < 0 or > 100)
            return (actual, "Keeping the current Energy Saver setting while battery status is unavailable.");

        if (_power.GetActiveScheme() is not Guid scheme)
            return GlobalTarget is bool batteryTarget
                ? await ReconcileShellAsync(new(Guid.Empty, selected, batteryTarget, Global: true), actual, rules, cancellationToken, isCurrent)
                : (actual, "Windows did not report the active power plan.");

        var now = _clock.GetUtcNow();
        PolicyKey? key = selection == SaverIntent.Hold ? null : new(scheme, selected, selection == SaverIntent.On, Global: true);
        if (_condition != key)
        {
            _condition = key;
            _conditionSince = now;
            _mismatchSince = null;
        }
        var waitingForCondition = key.HasValue && selected == EnergySaverPreference.Automatic &&
            !immediate && now - _conditionSince <
                TimeSpan.FromSeconds(Math.Clamp(preferences.EnergySaverHysteresisSeconds, 0, 60));

        if (_baseline is { } owned)
        {
            var read = _power.Read(owned.Scheme, out var current);
            if (read != 0) return (actual, $"Cannot read the managed Energy Saver threshold (Windows error {read}).");

            var ownership = new PolicyKey(owned.Scheme, selected, owned.Enabled, Global: owned.Global);
            if (current != owned.Applied)
            {
                if (owned.Scheme == scheme && (current != owned.Original || _verified == ownership))
                    RecordOverride(ownership, rules, now);
                var restoreError = await RestoreAsync(cancellationToken, isCurrent);
                if (restoreError is not null) return (actual, restoreError);
            }
            else if (owned.Scheme != scheme)
            {
                var restoreError = await RestoreAsync(cancellationToken, isCurrent);
                if (restoreError is not null) return (actual, restoreError);
            }
            else if (key is null)
                return (actual, "Keeping the current Energy Saver setting during this activity.");
            else if (owned.Enabled == key.Value.Enabled)
            {
                if (actual == owned.Enabled)
                {
                    _verified = ownership;
                    _mismatchSince = null;
                    return (actual, DescribeVerified(owned.Enabled));
                }
                if (actual is null)
                    return (actual, "Waiting for Windows Energy Saver status.");

                _mismatchSince ??= now;
                if (now - _mismatchSince.Value < ExternalChangeConfirmation)
                    return (actual, "Checking a change to Windows Energy Saver.");

                // An unchanged owner and threshold plus a sustained mismatch is external to this session.
                // A recovery record that has never been verified can be retried instead.
                if (_verified == ownership)
                    RecordOverride(ownership, rules, now);
                return await RestoreAndSettleAsync(actual, key.Value.Enabled, cancellationToken, isCurrent);
            }
            else if (waitingForCondition)
                return (actual, "Keeping the current Energy Saver setting while the new activity settles.");
            else
            {
                var restored = await RestoreAndSettleAsync(actual, key.Value.Enabled, cancellationToken, isCurrent);
                if (!immediate || restored.Actual is not bool currentState || currentState == key.Value.Enabled ||
                    _baseline is not null || isCurrent?.Invoke() == false)
                    return restored;
                _settleUntil = default;
                actual = currentState;
            }
        }

        if (key is not { } desired)
            return (actual, "Keeping the current Energy Saver setting during this activity.");
        if (actual == desired.Enabled)
        {
            _mismatchSince = null;
            return (actual, DescribeVerified(desired.Enabled));
        }
        if (waitingForCondition)
            return (actual, "Waiting for the Energy Saver condition to remain stable.");
        if (battery.PercentRemaining >= 20 && RespectOverride(desired, rules, now))
            return (actual, "Keeping the Energy Saver setting changed outside Veltrix.");
        if (battery.PercentRemaining >= 20 && actual.HasValue && _baseline is null && CheckShellOverride(desired, rules, now) is { } shellOverride)
            return (actual, shellOverride);
        _overrideFor = null;
        if (now < _settleUntil)
            return (actual, "Waiting for Windows to settle after restoring the original battery threshold.");
        if (!actual.HasValue)
            return (actual, "Windows did not report the actual Energy Saver state.");
        if (_failedFor == desired && now < _nextAttempt)
            return (actual, _lastResult ?? "Waiting before retrying Energy Saver.");

        return await ApplyBatteryAsync(desired, actual.Value, preferences, context, cancellationToken, isCurrent, global: true);
    }

    private bool RespectOverride(PolicyKey desired, EnergySaverRules rules, DateTimeOffset now) =>
        _overrideFor is { } changedOutside && changedOutside.Preference == desired.Preference &&
        (rules.OverrideMode == EnergySaverOverrideMode.UntilResumed ||
         (rules.OverrideMode == EnergySaverOverrideMode.Timed && now < _overrideUntil) ||
         (rules.OverrideMode == EnergySaverOverrideMode.UntilConditionChanges && changedOutside == desired));

    private async Task<(bool? Actual, string Status)> ReconcileShellAsync(PolicyKey key, bool? actual,
        EnergySaverRules rules, CancellationToken token, Func<bool>? isCurrent)
    {
        if (_condition != key)
        {
            _condition = key;
            _mismatchSince = null;
        }
        if (actual == key.Enabled)
        {
            _mismatchSince = null;
            return (actual, DescribeVerified(key.Enabled));
        }
        if (actual is not bool initial) return (actual, "Windows did not report the actual Energy Saver state.");
        var now = _clock.GetUtcNow();
        if (RespectOverride(key, rules, now))
            return (actual, "Keeping the Energy Saver setting changed outside Veltrix.");
        if (CheckShellOverride(key, rules, now) is { } shellOverride) return (actual, shellOverride);
        if (_failedFor == key && now < _nextAttempt)
            return (actual, _lastResult ?? "Waiting before retrying Energy Saver.");
        var result = await ApplyShellAsync(key.Enabled, initial, key.Source, token, isCurrent);
        if (result.Status == DescribeVerified(key.Enabled)) RecordSuccess(key);
        else if (isCurrent?.Invoke() != false) RecordFailure(key, result.Status);
        return result;
    }

    private string? CheckShellOverride(PolicyKey key, EnergySaverRules rules, DateTimeOffset now)
    {
        if (_verified != key) return null;
        _mismatchSince ??= now;
        if (now - _mismatchSince.Value < ExternalChangeConfirmation)
            return "Checking a change to Windows Energy Saver.";
        RecordOverride(key, rules, now);
        _verified = null;
        return "Keeping the Energy Saver setting changed outside Veltrix.";
    }

    private async Task<(bool? Actual, string Status)> ApplyBatteryAsync(PolicyKey key, bool initial,
        UserPreferences preferences, AuditEntry context, CancellationToken token, Func<bool>? isCurrent, bool global)
    {
        var native = await ApplyAsync(key, initial, context, token, preferences, isCurrent, global);
        if (native.Status == DescribeVerified(key.Enabled)) return native;
        if (isCurrent?.Invoke() == false || token.IsCancellationRequested) return native;

        var result = native;
        if (_shell is not null && native.Actual is bool observed && observed != key.Enabled)
        {
            var fallback = await ApplyShellAsync(key.Enabled, observed, PowerSource.Battery, token, isCurrent);
            result = fallback.Status == DescribeVerified(key.Enabled) ? fallback
                : (fallback.Actual, $"{native.Status} {fallback.Status}");
        }
        if (result.Status == DescribeVerified(key.Enabled)) RecordSuccess(key);
        else if (isCurrent?.Invoke() != false) RecordFailure(key, result.Status);
        return result;
    }

    private async Task<(bool? Actual, string Status)> ApplyShellAsync(bool desired, bool initial, PowerSource source,
        CancellationToken token, Func<bool>? isCurrent, bool waitForPanel = false)
    {
        if (_shell is null) return (initial, "Windows Quick Settings automation is unavailable.");
        var result = await _shell.SetEnergySaverAsync(desired, initial, source, token, isCurrent, waitForPanel);
        var verified = await telemetry.GetBatteryInfoAsync(CancellationToken.None);
        if (result.VerifiedTransition) Volatile.Write(ref _shellUsable, 1);
        else if (result.Status == "Unavailable") Volatile.Write(ref _shellUsable, 0);
        return (verified.EnergySaverEnabled, verified.PowerSource == source && verified.EnergySaverEnabled == desired
            ? DescribeVerified(desired) : result.Detail ?? "Windows did not confirm the requested Energy Saver state.");
    }

    private void RecordSuccess(PolicyKey key)
    {
        _verified = key;
        _mismatchSince = null;
        _failedFor = null;
        _failedAttempts = 0;
        _lastResult = DescribeVerified(key.Enabled);
    }

    private void RecordFailure(PolicyKey key, string status)
    {
        _failedAttempts = _failedFor == key ? Math.Min(_failedAttempts + 1, 4) : 1;
        _failedFor = key;
        _nextAttempt = _clock.GetUtcNow().AddSeconds(15 * (1 << (_failedAttempts - 1)));
        _lastResult = status;
    }

    private void RecordOverride(PolicyKey key, EnergySaverRules rules, DateTimeOffset now)
    {
        _overrideFor = key;
        _overrideUntil = now.AddMinutes(rules.OverrideMinutes);
    }

    private async Task<(bool? Actual, string Status)> RestoreAndSettleAsync(bool? actual, bool desired,
        CancellationToken cancellationToken, Func<bool>? isCurrent = null)
    {
        var error = await RestoreAsync(cancellationToken, isCurrent);
        if (error is not null) return (actual, error);
        var updated = await telemetry.GetBatteryInfoAsync(cancellationToken);
        if (updated.EnergySaverEnabled == desired)
        {
            _settleUntil = default;
            return (updated.EnergySaverEnabled, DescribeVerified(desired));
        }
        _settleUntil = _clock.GetUtcNow() + RestoreSettleTime;
        return (updated.EnergySaverEnabled, "Original battery threshold restored. Waiting for Windows to update Energy Saver.");
    }

    private async Task<(bool? Actual, string Status)> ApplyAsync(PolicyKey key, bool initial,
        AuditEntry context, CancellationToken cancellationToken, UserPreferences preferences, Func<bool>? isCurrent, bool global)
    {
        var (scheme, preference, desired, _, _) = key;
        var before = await telemetry.GetBatteryInfoAsync(cancellationToken);
        if (isCurrent?.Invoke() == false || before.PowerSource != PowerSource.Battery || before.EnergySaverEnabled != initial ||
            _power.GetActiveScheme() != scheme || (!desired && before.PercentRemaining < 20))
            return (before.EnergySaverEnabled, "Energy Saver conditions changed before execution.");

        var target = desired ? 100u : 0u;
        var read = _power.Read(scheme, out var original);
        if (read != 0) return (initial, $"Cannot read the battery Energy Saver threshold (Windows error {read}).");
        if (original == target)
            return (initial, "The battery threshold already matches. Windows or a manual setting controls the actual state.");

        var reason = desired ? "Enable Windows Energy Saver" : "Disable Windows Energy Saver";
        var entry = context with
        {
            Id = 0, Timestamp = _clock.GetUtcNow(), ProposedAction = new SetEnergySaverAction { Enabled = desired },
            Applied = false, ApplyResult = null,
            Reason = DecisionReason.Create("EnergySaverThreshold", new Dictionary<string, object>
            {
                ["scheme"] = scheme, ["previousThreshold"] = original, ["targetThreshold"] = target
            }, reason),
            ErrorMessage = null, RestoreData = null
        };
        var id = await audit.LogAsync(entry, cancellationToken);
        var snapshot = new ThresholdSnapshot(scheme, original, target, desired, global);
        var json = JsonSerializer.Serialize(snapshot);
        _loaded = false;
        await store.SaveRestorePointAsync(new RestorePoint
        {
            AuditLogId = id, Category = Category, PreviousValueJson = json, CreatedAt = _clock.GetUtcNow()
        }, cancellationToken);
        await LoadAsync(cancellationToken);

        var start = Stopwatch.StartNew();
        var ready = await telemetry.GetBatteryInfoAsync(cancellationToken);
        var obsolete = cancellationToken.IsCancellationRequested;
        if (isCurrent is not null)
            obsolete |= !isCurrent();
        else
        {
            var latest = await store.LoadPreferencesAsync(cancellationToken) ?? UserPreferences.FirstRun;
            obsolete |= latest.AutomationEnabled != preferences.AutomationEnabled ||
                latest.RequireConfirmation != preferences.RequireConfirmation || latest.EnergySaver != preference ||
                latest.EnergySaverRules != preferences.EnergySaverRules;
        }
        string? error;
        var dispatched = false;
        if (obsolete)
            error = "A newer Energy Saver preference replaced this request.";
        else if (ready.PowerSource != PowerSource.Battery || ready.EnergySaverEnabled != initial ||
                 ready.PercentRemaining is < 0 or > 100 || (!desired && ready.PercentRemaining < 20) ||
                 _power.GetActiveScheme() != scheme || _power.Read(scheme, out var current) != 0 || current != original)
            error = "The power source, plan or battery threshold changed before execution.";
        else if (cancellationToken.IsCancellationRequested || isCurrent?.Invoke() == false)
            error = "A newer Energy Saver preference replaced this request.";
        else
        {
            dispatched = true;
            error = _power.Write(scheme, target);
        }
        var observed = await telemetry.GetBatteryInfoAsync(CancellationToken.None);
        while (error is null && !cancellationToken.IsCancellationRequested && isCurrent?.Invoke() != false &&
               observed.PowerSource == PowerSource.Battery &&
               observed.EnergySaverEnabled != desired && start.Elapsed < TimeSpan.FromSeconds(2))
        {
            await Task.Delay(50);
            observed = await telemetry.GetBatteryInfoAsync(CancellationToken.None);
        }
        var verified = error is null && observed.PowerSource == PowerSource.Battery &&
            observed.EnergySaverEnabled == desired && _power.GetActiveScheme() == scheme;
        string status;
        if (verified)
        {
            RecordSuccess(key);
            status = DescribeVerified(desired);
        }
        else
        {
            var superseded = cancellationToken.IsCancellationRequested || isCurrent?.Invoke() == false;
            error ??= superseded ? "A newer Energy Saver preference replaced this request."
                : $"Windows did not confirm Energy Saver {(desired ? "On" : "Off")}.";
            if (!dispatched)
            {
                await ClearRestorePointAsync(CancellationToken.None);
                status = error;
            }
            else if (superseded)
                status = error;
            else
            {
                var restoreError = await RestoreAsync(CancellationToken.None, isCurrent);
                status = restoreError is null ? $"{error} Original threshold preserved." : $"{error} {restoreError}";
                observed = await telemetry.GetBatteryInfoAsync(CancellationToken.None);
            }
        }
        await audit.UpdateAsync(entry with
        {
            Id = id, Applied = verified, ApplyResult = verified ? CapabilityResult.Success : CapabilityResult.UnknownError,
            ApplyDurationMs = (int)start.ElapsedMilliseconds, ErrorMessage = error, RestoreData = json,
            Reason = entry.Reason with { HumanReadableExplanation = status }
        }, CancellationToken.None);
        return (observed.EnergySaverEnabled, status);
    }

    public async Task<string?> RestoreAsync(CancellationToken cancellationToken, Func<bool>? isCurrent = null)
    {
        await LoadAsync(cancellationToken);
        if (_baseline is not { } baseline) return null;
        var read = _power.Read(baseline.Scheme, out var current);
        if (read != 0) return $"Energy Saver restoration pending (Windows error {read}).";
        if (current == baseline.Applied)
        {
            if (isCurrent?.Invoke() == false || cancellationToken.IsCancellationRequested)
                return "The foreground application changed.";
            var error = _power.Write(baseline.Scheme, baseline.Original);
            if (error is not null) return $"Energy Saver restoration pending. {error}";
        }
        await ClearRestorePointAsync(cancellationToken);
        return null;
    }

    private async Task ClearRestorePointAsync(CancellationToken cancellationToken)
    {
        if (_point is { } point) await store.MarkRestorePointUsedAsync(point.Id, cancellationToken);
        _point = null;
        _baseline = null;
        _verified = null;
        _mismatchSince = null;
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (_loaded) return;
        _point = (await store.GetRestorePointsAsync(Category, cancellationToken)).FirstOrDefault();
        _baseline = _point is null ? null : JsonSerializer.Deserialize<ThresholdSnapshot>(_point.PreviousValueJson)
            ?? throw new InvalidDataException("The Energy Saver recovery record is invalid.");
        _loaded = true;
    }

    private static string DescribeVerified(bool enabled) => $"Windows confirms Energy Saver {(enabled ? "On" : "Off")}.";

    private static string DisabledStatus(UserPreferences prefs) => prefs.RequireConfirmation &&
        prefs.AutomationEnabled && prefs.EnergySaver != EnergySaverPreference.WindowsManaged
            ? "Energy Saver automation is paused by the confirmation preference." : "Windows managed";

    private SaverIntent SelectDesired(ActivityContext activity, BatteryInfo battery, UserPreferences prefs,
        EnergySaverRules rules, bool enabled, out bool immediate, out string rule)
    {
        immediate = true;
        rule = "Windows managed";
        if (!enabled) return SaverIntent.Release;
        if (battery.PowerSource == PowerSource.AC)
        {
            rule = "Plugged-in preference";
            return prefs.EnergySaver switch
            {
                EnergySaverPreference.AlwaysOn => SaverIntent.On,
                EnergySaverPreference.AlwaysOff => SaverIntent.Off,
                _ => SaverIntent.Release
            };
        }
        rule = "Waiting for battery status";
        if (battery.PowerSource != PowerSource.Battery || battery.PercentRemaining is < 0 or > 100)
            return SaverIntent.Hold;
        rule = "Low battery protection";
        if (battery.PercentRemaining < 20)
            return prefs.EnergySaver == EnergySaverPreference.AlwaysOff ? SaverIntent.Release : SaverIntent.On;
        rule = "Manual preference";
        if (prefs.EnergySaver == EnergySaverPreference.AlwaysOn) return SaverIntent.On;
        if (prefs.EnergySaver == EnergySaverPreference.AlwaysOff) return SaverIntent.Off;
        rule = "Activity excluded";
        if (prefs.BlockedProcesses.Contains(activity.ForegroundProcessName)) return SaverIntent.Release;
        if (prefs.EnergySaver != EnergySaverPreference.Automatic)
            return SaverIntent.Hold;
        if (activity.Type != ActivityType.Unknown && !prefs.GetForActivity(activity.Type).Enabled)
            return SaverIntent.Release;
        if (rules.UseBatteryBreakpoints && _breakpointState is bool latched)
        {
            rule = $"Battery breakpoints · {rules.EnableAtPercent}% on / {rules.DisableAtPercent}% off";
            return latched ? SaverIntent.On : SaverIntent.Off;
        }
        if (rules.EnableWhenUnplugged)
        {
            rule = "Battery power";
            return SaverIntent.On;
        }
        immediate = false;
        rule = "Sustained background workload";
        if (rules.DisableForIntensiveWork && prefs.ProtectBackgroundWorkloads && activity.ConcurrentWorkloads.Count > 0)
            return SaverIntent.Off;
        rule = "Keeping the current state";
        if (!rules.FollowActivities) return SaverIntent.Hold;
        rule = activity.Type switch
        {
            ActivityType.Reading or ActivityType.Browsing => "Light activity",
            ActivityType.Idle when rules.EnableWhenIdle => "Idle",
            ActivityType.Compilation or ActivityType.Gaming or ActivityType.AiInference when rules.DisableForIntensiveWork => "Intensive activity",
            _ => "Keeping the current state"
        };
        return activity.Type switch
        {
            ActivityType.Reading or ActivityType.Browsing => SaverIntent.On,
            ActivityType.Idle when rules.EnableWhenIdle => SaverIntent.On,
            ActivityType.Compilation or ActivityType.Gaming or ActivityType.AiInference when rules.DisableForIntensiveWork => SaverIntent.Off,
            ActivityType.Coding when prefs.GetForActivity(activity.Type).PowerPolicy == PowerPolicy.PowerSaver => SaverIntent.On,
            _ => SaverIntent.Hold
        };
    }

    private enum SaverIntent { Hold, Release, On, Off }
    private readonly record struct PolicyKey(Guid Scheme, EnergySaverPreference Preference, bool Enabled,
        PowerSource Source = PowerSource.Battery, bool Global = false);
    private sealed record ThresholdSnapshot(Guid Scheme, uint Original, uint Applied, bool Enabled, bool Global = false);
}
