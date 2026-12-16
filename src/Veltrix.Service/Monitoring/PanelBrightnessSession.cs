namespace Veltrix.Service.Monitoring;

using System.Management;
using System.Text.Json;
using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Veltrix.Service.State;
using Microsoft.Extensions.Logging;

public sealed class PanelBrightnessSession(
    IPanelBrightnessProvider provider,
    IStateStore store,
    IAuditLogger audit,
    ILogger<PanelBrightnessSession> logger)
{
    private int? _lastDesired;
    private DateTimeOffset _nextRead;
    private string? _lastStatus;
    private bool _respectManualChange;

    public async Task<string?> ReconcileAsync(int? desired, AuditEntry context, CancellationToken cancellationToken)
    {
        if (desired is not (>= 10 and <= 100)) desired = null;
        if (desired != _lastDesired)
        {
            _lastDesired = desired;
            _respectManualChange = false;
            if (desired is null || _lastStatus is null) _nextRead = DateTimeOffset.MinValue;
        }

        if (DateTimeOffset.UtcNow < _nextRead)
            return _lastStatus;

        _nextRead = DateTimeOffset.UtcNow.AddSeconds(5);
        try
        {
            _lastStatus = await ReconcilePanelAsync(desired, context, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _nextRead = DateTimeOffset.UtcNow.AddSeconds(30);
            _lastStatus = DescribeException(ex);
            logger.LogWarning(ex, "Could not reconcile panel brightness");
        }

        return _lastStatus;
    }

    private async Task<string?> ReconcilePanelAsync(int? desired, AuditEntry context, CancellationToken cancellationToken)
    {
        var point = (await store.GetRestorePointsAsync(RestorePoint.SettingCategory.PanelBrightness, cancellationToken))
            .FirstOrDefault();
        var baseline = point is null ? null : JsonSerializer.Deserialize<BrightnessChange>(point.PreviousValueJson);
        if (point is not null && baseline is null)
            return "Brightness recovery record is invalid. No display change made.";
        if (baseline is null && desired is null) return null;

        var panel = provider.Read(baseline?.InstanceId);
        if (panel is null)
            return baseline is null ? "No single active display reports supported brightness levels."
                : "Managed display is unavailable. Brightness restoration is pending.";

        var levels = panel.Levels.Where(level => level is >= 10 and <= 100).ToArray();
        byte? target = desired is int percent && levels.Length > 0
            ? levels.MinBy(level => Math.Abs(level - percent))
            : null;

        if (baseline is not null && point is not null)
        {
            if (panel.Current != baseline.Applied)
            {
                await store.MarkRestorePointUsedAsync(point.Id, cancellationToken);
                _respectManualChange = true;
            }
            else if (target == panel.Current)
            {
                return $"Panel brightness verified at {panel.Current}%.";
            }
            else
            {
                if (!panel.Levels.Contains(baseline.Previous))
                    return "The display no longer exposes its original brightness level.";

                var restored = await WriteAndAuditAsync(context, panel, baseline.Previous, point,
                    restoring: true, cancellationToken);
                if (restored is null || target is null) return _lastStatus;
                panel = restored;
            }
        }

        if (_respectManualChange) return "Keeping brightness changed outside Veltrix.";
        if (target is null) return desired is null ? null : "The display has no supported brightness level in the configured range.";
        if (panel.Current == target) return $"Panel brightness already at {panel.Current}%.";

        await WriteAndAuditAsync(context, panel, target.Value, null, restoring: false, cancellationToken);
        return _lastStatus;
    }

    public async Task RestoreAsync(AuditEntry? context)
    {
        if (context is not null)
            await ReconcilePanelAsync(null, context, CancellationToken.None);
    }

    private async Task<PanelBrightness?> WriteAndAuditAsync(AuditEntry context, PanelBrightness before,
        byte target, RestorePoint? restorePoint, bool restoring, CancellationToken cancellationToken)
    {
        var entry = context with
        {
            Id = 0,
            Timestamp = DateTimeOffset.UtcNow,
            ProposedAction = new SetDisplayProfileAction
            {
                Profile = DisplayProfile.Custom,
                BrightnessPercent = target,
                PreviousBrightness = before.Current
            },
            Applied = false,
            ApplyResult = null,
            ApplyDurationMs = 0,
            ErrorMessage = null,
            RestoreData = null,
            Reason = DecisionReason.Create(restoring ? "BrightnessRestore" : "BrightnessApply",
                new Dictionary<string, object> { ["original"] = before.Current, ["target"] = target },
                restoring ? "Restoring the original brightness." : $"Setting panel brightness to {target}%.")
        };

        var id = await audit.LogAsync(entry, cancellationToken);
        if (restorePoint is null)
        {
            await store.SaveRestorePointAsync(new RestorePoint
            {
                AuditLogId = id,
                Category = RestorePoint.SettingCategory.PanelBrightness,
                CreatedAt = DateTimeOffset.UtcNow,
                PreviousValueJson = JsonSerializer.Serialize(new BrightnessChange(before.InstanceId, before.Current, target))
            }, cancellationToken);
        }

        var started = System.Diagnostics.Stopwatch.StartNew();
        CapabilityResult result;
        PanelBrightness? actual = null;
        string? error = null;
        try
        {
            result = provider.Write(before.InstanceId, target);
            actual = provider.Read(before.InstanceId);
            if (result == CapabilityResult.Success && actual?.Current != target)
            {
                await Task.Delay(150, cancellationToken);
                actual = provider.Read(before.InstanceId);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result = ex is UnauthorizedAccessException or ManagementException { ErrorCode: ManagementStatus.AccessDenied }
                ? CapabilityResult.AccessDenied : CapabilityResult.UnknownError;
            error = DescribeException(ex);
            logger.LogWarning(ex, "Brightness write or read-back failed (HRESULT 0x{HResult:X8})", ex.HResult);
        }

        var verified = result == CapabilityResult.Success && actual?.Current == target;
        if (verified && restorePoint is not null)
            await store.MarkRestorePointUsedAsync(restorePoint.Id, cancellationToken);
        if (!verified && restorePoint is null && result != CapabilityResult.Success && actual?.Current == before.Current)
        {
            var points = await store.GetRestorePointsAsync(RestorePoint.SettingCategory.PanelBrightness, cancellationToken);
            var pending = points.FirstOrDefault(point => point.AuditLogId == id);
            if (pending is not null) await store.MarkRestorePointUsedAsync(pending.Id, cancellationToken);
        }

        _lastStatus = verified
            ? (restoring ? $"Original panel brightness restored to {target}%." : $"Panel brightness applied and verified at {target}%.")
            : error ?? (result == CapabilityResult.Success
                ? $"Brightness write was not verified. Read-back: {(actual is null ? "unavailable" : $"{actual.Current}%")}."
                : $"Panel brightness change failed ({result}).");

        // Preserve ownership if Windows reports the exact target after a partial failure.
        if (!verified) _nextRead = DateTimeOffset.UtcNow.AddSeconds(30);
        await audit.UpdateAsync(entry with
        {
            Id = id,
            Applied = verified,
            ApplyResult = verified ? CapabilityResult.Success :
                result == CapabilityResult.Success ? CapabilityResult.UnknownError : result,
            ApplyDurationMs = started.ElapsedMilliseconds,
            ErrorMessage = verified ? null : _lastStatus,
            Reason = entry.Reason with { HumanReadableExplanation = _lastStatus }
        }, cancellationToken);
        return verified ? actual : null;
    }

    private static string DescribeException(Exception ex) => ex switch
    {
        UnauthorizedAccessException or ManagementException { ErrorCode: ManagementStatus.AccessDenied }
            => "Windows denied access to panel brightness.",
        ManagementException { ErrorCode: ManagementStatus.InvalidClass or ManagementStatus.InvalidNamespace }
            => "Windows does not expose brightness control for this device.",
        _ => "Panel brightness is temporarily unavailable."
    };

    private sealed record BrightnessChange(string InstanceId, byte Previous, byte Applied);
}
