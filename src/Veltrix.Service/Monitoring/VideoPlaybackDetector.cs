namespace Veltrix.Service.Monitoring;

using System.Diagnostics;
using Microsoft.Extensions.Logging;
using System.Runtime.InteropServices;
using Windows.Media;
using Windows.Media.Control;

internal sealed class VideoPlaybackDetector(ILogger logger)
{
    private GlobalSystemMediaTransportControlsSessionManager? _sessions;
    private DateTimeOffset _retryAfter;

    public async Task<string?> FindPlayingAppAsync(
        string foregroundApp, IReadOnlyList<int> decodingProcesses, CancellationToken cancellationToken)
    {
        var decodingApps = FindDecodingApps(decodingProcesses);
        if (DateTimeOffset.UtcNow < _retryAfter)
            return decodingApps.Contains(foregroundApp) ? foregroundApp : decodingApps.FirstOrDefault();

        try
        {
            _sessions ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync()
                .AsTask(cancellationToken).WaitAsync(TimeSpan.FromSeconds(1), cancellationToken);
            string? backgroundApp = null;

            foreach (var session in _sessions.GetSessions())
            {
                var playback = session.GetPlaybackInfo();
                if (playback is null || playback.PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                    continue;

                var source = session.SourceAppUserModelId;
                var browser = IdentifyBrowser(source);
                var name = browser ?? source;
                if (string.IsNullOrWhiteSpace(name) ||
                    (playback.PlaybackType != MediaPlaybackType.Video &&
                     (browser is null || !decodingApps.Contains(browser))))
                    continue;

                if (name.Equals(foregroundApp, StringComparison.OrdinalIgnoreCase))
                    return name;
                backgroundApp ??= name;
            }

            // Hardware decoding can identify video even when a browser omits its media session.
            if (decodingApps.Contains(foregroundApp))
                return foregroundApp;

            return backgroundApp ?? decodingApps.FirstOrDefault();
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or TimeoutException)
        {
            _sessions = null;
            _retryAfter = DateTimeOffset.UtcNow.AddSeconds(15);
            logger.LogDebug(ex, "Could not read Windows media playback sessions");
            return decodingApps.Contains(foregroundApp) ? foregroundApp : decodingApps.FirstOrDefault();
        }
    }

    private static HashSet<string> FindDecodingApps(IReadOnlyList<int> processes)
    {
        var apps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pid in processes)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                var name = IdentifyBrowser(process.ProcessName) ?? (process.ProcessName.ToLowerInvariant() switch
                {
                    "vlc" or "mpv" or "mpc-hc" => process.ProcessName,
                    _ => null
                });
                if (name is not null) apps.Add(name);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // The process can exit after the performance counter was sampled.
            }
        }
        return apps;
    }

    private static string? IdentifyBrowser(string source)
    {
        var id = source.ToLowerInvariant();
        if (id.Contains("msedge", StringComparison.Ordinal) || id.Contains("microsoftedge", StringComparison.Ordinal)) return "msedge";
        if (id.Contains("chrome", StringComparison.Ordinal)) return "chrome";
        if (id.Contains("firefox", StringComparison.Ordinal)) return "firefox";
        if (id.Contains("brave", StringComparison.Ordinal)) return "brave";
        if (id.Contains("opera", StringComparison.Ordinal)) return "opera";
        if (id.Contains("vivaldi", StringComparison.Ordinal)) return "vivaldi";
        return null;
    }
}
