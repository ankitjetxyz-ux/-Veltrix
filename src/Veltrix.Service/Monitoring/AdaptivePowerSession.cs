namespace Veltrix.Service.Monitoring;

using System.Text.Json;
using Veltrix.Core.Capabilities.Windows;
using Veltrix.Core.Models;
using Veltrix.Service.State;

public sealed class AdaptivePowerSession(
    WindowsPowerPolicyCapability power,
    IStateStore store,
    IAuditLogger audit)
{
    private (Guid Target, PowerSource? ModeSource)? _manualOverrideFor;
    private (Guid Target, PowerSource? ModeSource)? _failedTarget;
    private DateTimeOffset _retryAfter;
    private CapabilityResult? _lastFailure;
    private PowerPolicy? _lastManualPolicy;

    public async Task<AuditEntry> ApplyAsync(
        AuditEntry entry, DecisionResult decision, UserPreferences preferences, PowerSource source, CancellationToken cancellationToken)
        => await ApplyCoreAsync(entry, decision, preferences, source, cancellationToken, allowMode: true);

    private async Task<AuditEntry> ApplyCoreAsync(
        AuditEntry entry, DecisionResult decision, UserPreferences preferences, PowerSource source,
        CancellationToken cancellationToken, bool allowMode)
    {
        var manualChanged = _lastManualPolicy != preferences.ManualPowerPolicy;
        if (manualChanged)
        {
            _manualOverrideFor = null;
            _failedTarget = null;
            _lastManualPolicy = preferences.ManualPowerPolicy;
        }

        var requested = decision.ShouldAct && (!preferences.RequireConfirmation || preferences.ManualPowerPolicy.HasValue)
            ? decision.Action switch
            {
                SetPowerPolicyAction action => action,
                CompositeAction plan => plan.Actions.OfType<SetPowerPolicyAction>().FirstOrDefault(),
                _ => null
            }
            : null;

        var restore = await LoadRestoreAsync(cancellationToken);
        PowerSource? modeSource = null;
        Guid? target = null;
        if (requested is not null)
        {
            var schemeIsManaged = restore is { } saved &&
                saved.Schemes.ModeSource is null && power.GetActivePowerScheme() == saved.Schemes.Applied;
            var hasScheme = power.TryGetSchemeId(requested.Policy, out var scheme) && power.HasScheme(requested.Policy);
            var preferSaverScheme = requested.Policy == PowerPolicy.PowerSaver && hasScheme;
            if (allowMode && !preferSaverScheme && !schemeIsManaged && power.IsBalancedSchemeActive && power.TryGetModeId(requested.Policy, out var mode) &&
                power.ReadPowerMode(source).HasValue)
            {
                modeSource = source;
                target = mode;
            }
            else if (hasScheme)
            {
                target = scheme;
            }
        }

        var targetKey = target is Guid targetId ? (targetId, modeSource) : ((Guid, PowerSource?)?)null;
        if (_manualOverrideFor != targetKey)
            _manualOverrideFor = null;

        if (restore is { } baseline)
        {
            var managedValue = ReadSetting(baseline.Schemes.ModeSource);
            if (managedValue is null)
                return WithOutcome(entry, "Windows could not report the managed power setting.");
            if (managedValue != baseline.Schemes.Applied)
            {
                await store.MarkRestorePointUsedAsync(baseline.Point.Id, cancellationToken);
                if (!manualChanged && modeSource == baseline.Schemes.ModeSource) _manualOverrideFor = targetKey;
            }
            else if (target == managedValue && modeSource == baseline.Schemes.ModeSource)
            {
                return WithOutcome(entry, $"Windows reports {Describe(target!.Value, modeSource, requested!.Policy)}.");
            }
            else
            {
                var result = WriteSetting(baseline.Schemes.ModeSource, baseline.Schemes.Previous, cancellationToken);
                if (result != CapabilityResult.Success)
                    return WithOutcome(entry, $"Could not restore the previous Windows scheme ({result}).", result);

                await store.MarkRestorePointUsedAsync(baseline.Point.Id, cancellationToken);

                if (target is null)
                    return WithOutcome(entry, "Restored the previous Windows power setting.");
            }
        }

        if (target is null)
            return requested is not null
                ? WithOutcome(entry, "Windows does not expose this power policy on the current power source.")
                : decision.ShouldAct && preferences.RequireConfirmation
                    ? WithOutcome(entry, "The saved confirmation preference prevents automatic power changes.")
                    : entry;

        var current = ReadSetting(modeSource);
        if (current is null)
            return WithOutcome(entry, "Windows could not report the selected power setting.");

        if (_manualOverrideFor == targetKey)
            return WithOutcome(entry, "Keeping the Windows power setting you selected.");

        if (current == target)
            return WithOutcome(entry, $"Windows reports {Describe(target!.Value, modeSource, requested!.Policy)}.");

        if (_failedTarget == targetKey && DateTimeOffset.UtcNow < _retryAfter)
            return WithOutcome(entry, DescribeFailure(requested!.Policy, _lastFailure ?? CapabilityResult.UnknownError), _lastFailure);

        var operation = entry with { ProposedAction = requested! };
        var auditId = await audit.LogAsync(operation, cancellationToken);
        var payload = JsonSerializer.Serialize(new PowerSchemeChange(current.Value, target.Value, modeSource));
        await store.SaveRestorePointAsync(new RestorePoint
        {
            AuditLogId = auditId,
            Category = RestorePoint.SettingCategory.PowerPolicy,
            PreviousValueJson = payload,
            CreatedAt = DateTimeOffset.UtcNow
        }, cancellationToken);

        var applied = WriteSetting(modeSource, target.Value, cancellationToken);
        var clearedFailedRestore = false;
        if (applied != CapabilityResult.Success)
        {
            if (ReadSetting(modeSource) == current && await LoadRestoreAsync(cancellationToken) is { } failed)
            {
                await store.MarkRestorePointUsedAsync(failed.Point.Id, cancellationToken);
                clearedFailedRestore = true;
            }
            _failedTarget = targetKey;
            _lastFailure = applied;
            _retryAfter = DateTimeOffset.UtcNow.AddSeconds(15);
        }
        else
        {
            _failedTarget = null;
        }

        var completed = WithOutcome(operation, applied == CapabilityResult.Success
            ? $"Windows confirmed {Describe(target.Value, modeSource, requested!.Policy)}."
            : DescribeFailure(requested!.Policy, applied), applied)
            with { Id = auditId, Applied = applied == CapabilityResult.Success, RestoreData = payload };
        await audit.UpdateAsync(completed, cancellationToken);
        if (clearedFailedRestore && modeSource.HasValue && power.HasScheme(requested!.Policy))
            return await ApplyCoreAsync(entry, decision, preferences, source, cancellationToken, allowMode: false);

        return completed;
    }

    public async Task RestoreAsync()
    {
        var restore = await LoadRestoreAsync(CancellationToken.None);
        if (restore is not { } baseline) return;

        var current = ReadSetting(baseline.Schemes.ModeSource);
        if (current is null) return;
        if (current != baseline.Schemes.Applied ||
            WriteSetting(baseline.Schemes.ModeSource, baseline.Schemes.Previous, CancellationToken.None) == CapabilityResult.Success)
        {
            await store.MarkRestorePointUsedAsync(baseline.Point.Id);
        }
    }

    private async Task<(RestorePoint Point, PowerSchemeChange Schemes)?> LoadRestoreAsync(CancellationToken cancellationToken)
    {
        var points = await store.GetRestorePointsAsync(RestorePoint.SettingCategory.PowerPolicy, cancellationToken);
        foreach (var point in points)
        {
            try
            {
                var change = JsonSerializer.Deserialize<PowerSchemeChange>(point.PreviousValueJson);
                if (change is not null && (change.ModeSource is PowerSource.AC or PowerSource.Battery || (change.ModeSource is null && change.Previous != Guid.Empty && change.Applied != Guid.Empty)))
                    return (point, change);
            }
            catch (JsonException)
            {
                // Older restore records may use a different format.
            }
        }
        return null;
    }

    private static string DescribeFailure(PowerPolicy policy, CapabilityResult result) =>
        result == CapabilityResult.AccessDenied
            ? "Windows denied the agent permission to change this power setting."
            : $"Windows did not apply {WindowsPowerPolicyCapability.DescribePolicy(policy)} ({result}).";

    private static AuditEntry WithOutcome(AuditEntry entry, string text, CapabilityResult? result = null) =>
        entry with
        {
            Reason = entry.Reason with { HumanReadableExplanation = text },
            ApplyResult = result,
            ErrorMessage = result is not null and not CapabilityResult.Success ? text : null
        };

    private Guid? ReadSetting(PowerSource? modeSource) =>
        modeSource is PowerSource source ? power.ReadPowerMode(source) : power.GetActivePowerScheme();

    private CapabilityResult WriteSetting(PowerSource? modeSource, Guid value, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return modeSource is PowerSource source
            ? power.SetPowerMode(source, value)
            : power.SetActiveScheme(value, cancellationToken);
    }

    private static string Describe(Guid id, PowerSource? modeSource, PowerPolicy policy) =>
        modeSource.HasValue ? WindowsPowerPolicyCapability.DescribeMode(id) : $"{WindowsPowerPolicyCapability.DescribePolicy(policy)} scheme";

    public string DescribeActivePower(PowerSource source) => power.DescribeActivePower(source);

    private sealed record PowerSchemeChange(Guid Previous, Guid Applied, PowerSource? ModeSource = null);
}
