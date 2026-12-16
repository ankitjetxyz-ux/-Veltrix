namespace Veltrix.Service.Monitoring;

using System.Drawing;
using Veltrix.Core.Models;
using Microsoft.Extensions.Logging;
using static Veltrix.Core.Models.SystemControlIds;

public sealed partial class ApplicationAutomation
{
    private readonly object _accessGate = new();
    private readonly ApplicationAccessSessions _accessSessions = new();
    private PendingAccess? _pendingAccess;
    private readonly AccessPromptActivation _accessActivation = new();

    internal static bool LocksApp(ApplicationProfile? profile) => profile is { Enabled: true } &&
        (profile.Controls.TryGetValue(WindowsHello, out var control)
            ? control is { Enabled: true } && Enum.TryParse<ApplicationLock>(control.Value, out var mode) &&
                Enum.IsDefined(mode) && mode != ApplicationLock.Disabled
            : Enum.IsDefined(profile.Lock) && profile.Lock != ApplicationLock.Disabled);

    private bool AccessIsActive => !_windowsLocked && Utility.Mode == UtilityMode.Active;

    private bool RequiresAccess(WindowsApplications.Foreground target) =>
        AccessIsActive && target.App.Id != WindowsApplications.Desktop.Id &&
        target.App.Id != WindowsApplications.Sharing.Id && applications.CanConfigure(target.App) &&
        LocksApp(profiles.Current.Profiles.GetValueOrDefault(target.App.Id));

    private bool HasWindowAccess(WindowsApplications.Foreground target)
    {
        lock (_accessGate)
            return !RequiresAccess(target) || _accessSessions.TryUse(target.App.Id,
                WindowsApplications.AccessProcess(target), WindowsApplications.IsAccessProcessRunning);
    }

    private bool LockWindow(WindowsApplications.Foreground target, bool requestVerification)
    {
        lock (_accessGate)
        {
            if (!RequiresAccess(target) || _accessSessions.TryUse(target.App.Id,
                WindowsApplications.AccessProcess(target), WindowsApplications.IsAccessProcessRunning)) return false;

            var activated = requestVerification && _accessActivation.Observe(target.Window);
            var anchor = activated ? WindowsApplications.GetAccessPromptAnchor(target.Window) : default;
            var minimized = applications.MinimizeForAccess(target);
            if (activated && _pendingAccess is null && applications.IsSameAccessWindow(target))
            {
                // Minimize exposed sibling windows as well, without bringing them forward.
                foreach (var window in applications.AccessWindows(target.App.Id))
                    if (window.Window != target.Window && WindowsApplications.IsPresentable(window.Window))
                        applications.MinimizeForAccess(window);
                var request = new PendingAccess(target, anchor, new CancellationTokenSource());
                _pendingAccess = request;
                _ = VerifyWindowAccessAsync(request);
            }
            else if (!minimized && requestVerification)
                logger.LogDebug("Windows did not minimize a protected window of {Application}", target.App.Id);

            return true;
        }
    }

    private void ObserveShownWindow(nint window)
    {
        if (!AccessIsActive || !profiles.Current.Profiles.Values.Any(LocksApp)) return;
        try
        {
            if (applications.Resolve(window) is { } target)
            {
                if (window == WindowsApplications.CurrentWindow) Observe(window);
                else LockWindow(target, requestVerification: false);
            }
        }
        catch (Exception ex) { logger.LogDebug(ex, "Could not inspect a newly shown app window"); }
    }

    private async Task VerifyWindowAccessAsync(PendingAccess request)
    {
        var target = request.Target;
        var token = request.Cancellation.Token;
        try
        {
            if (!await authentication.VerifyAsync(target.App.Name, request.Anchor, token)) return;
            lock (_accessGate)
            {
                if (token.IsCancellationRequested || !RequiresAccess(target) || !applications.IsSameAccessWindow(target)) return;
                var processes = applications.AccessWindows(target.App.Id).Select(WindowsApplications.AccessProcess)
                    .Append(WindowsApplications.AccessProcess(target));
                _accessSessions.Grant(target.App.Id, processes);
                applications.RestoreAfterAccess(target);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { logger.LogWarning(ex, "App verification failed for {Application}", target.App.Id); }
        finally
        {
            lock (_accessGate)
            {
                _pendingAccess = null;
                request.Cancellation.Dispose();
            }
            Wake();
        }
    }

    private void CancelAccessPrompt(string? appId = null)
    {
        lock (_accessGate)
        {
            if (appId is not null) _accessSessions.Revoke(appId);
            if (_pendingAccess is { } pending && (appId is null || pending.Target.App.Id == appId))
                _ = pending.Cancellation.CancelAsync();
        }
    }

    private void CancelObsoleteAccessPrompt()
    {
        if (Volatile.Read(ref _pendingAccess) is null) return;
        lock (_accessGate)
        {
            if (_pendingAccess is { } pending && !pending.Cancellation.IsCancellationRequested &&
                !applications.IsSameAccessWindow(pending.Target))
                _ = pending.Cancellation.CancelAsync();
        }
    }

    private sealed record PendingAccess(WindowsApplications.Foreground Target, Point Anchor, CancellationTokenSource Cancellation);
}
