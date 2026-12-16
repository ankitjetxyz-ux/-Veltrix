namespace Veltrix.Service.Monitoring;

using System.Runtime.InteropServices;
using Veltrix.Core.Models;
using Windows.Media.Control;

internal sealed class WindowsMediaControls
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;

    private async Task<GlobalSystemMediaTransportControlsSession?> FindAsync(DiscoveredApplication app, CancellationToken token)
    {
        var id = app.AppUserModelId ?? (app.Id.StartsWith("start:", StringComparison.OrdinalIgnoreCase) ? app.Id[6..] : app.Path);
        if (string.IsNullOrWhiteSpace(id)) return null;
        _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(token);
        var matches = _manager.GetSessions().Where(session =>
            session.SourceAppUserModelId.Equals(id, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    internal async Task<CompanionMedia?> ReadAsync(DiscoveredApplication app, CancellationToken token)
    {
        try
        {
            if (await FindAsync(app, token) is not { } session) return null;
            var playback = session.GetPlaybackInfo();
            var controls = playback.Controls;
            var properties = await session.TryGetMediaPropertiesAsync().AsTask(token);
            return new(properties?.Title, properties?.Artist, controls.IsPlayPauseToggleEnabled,
                controls.IsPreviousEnabled, controls.IsNextEnabled,
                playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing, null, null);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidOperationException) { return null; }
    }

    internal async Task<bool> InvokeAsync(DiscoveredApplication app, string command, CancellationToken token)
    {
        try
        {
            if (await FindAsync(app, token) is not { } session) return false;
            var controls = session.GetPlaybackInfo().Controls;
            token.ThrowIfCancellationRequested();
            return command switch
            {
                "playPause" when controls.IsPlayPauseToggleEnabled => await session.TryTogglePlayPauseAsync().AsTask(token),
                "previous" when controls.IsPreviousEnabled => await session.TrySkipPreviousAsync().AsTask(token),
                "next" when controls.IsNextEnabled => await session.TrySkipNextAsync().AsTask(token),
                _ => false
            };
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or InvalidOperationException) { return false; }
    }
}

