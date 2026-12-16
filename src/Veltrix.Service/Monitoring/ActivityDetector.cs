namespace Veltrix.Service.Monitoring;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using ActivityContext = Veltrix.Core.Models.ActivityContext;

/// <summary>
/// Detects and classifies user activity based on foreground window and process telemetry.
/// </summary>
public sealed class ActivityDetector
{
    private readonly ITelemetryCapability _telemetry;
    private readonly ILogger<ActivityDetector> _logger;
    private readonly ActivityClassificationRules _rules;
    private readonly VideoPlaybackDetector _video;
    private readonly ApplicationCategoryRegistry _applications = new();

    private ActivityContext? _lastContext;
    private DateTimeOffset? _inspectionStarted;
    private DateTimeOffset _activityStartTime = DateTimeOffset.UtcNow;

    public ActivityDetector(ITelemetryCapability telemetry, ILogger<ActivityDetector> logger)
    {
        _telemetry = telemetry;
        _logger = logger;
        _rules = new ActivityClassificationRules();
        _video = new VideoPlaybackDetector(logger);
    }

    private readonly ProcessWorkloadSampler _workloads = new();

    public async Task<ActivityContext> DetectAsync(
        SystemState state, UserPreferences preferences, CancellationToken cancellationToken = default)
    {
        var foreground = await _telemetry.GetForegroundInfoAsync(preferences.Privacy, cancellationToken);
        var userActivity = preferences.GetActivityOverride(foreground.ProcessName);
        var inspecting = foreground.ProcessName.Equals("Veltrix.UI", StringComparison.OrdinalIgnoreCase) ||
            foreground.ProcessName.Equals("SystemSettings", StringComparison.OrdinalIgnoreCase);
        var videoApp = await _video.FindPlayingAppAsync(
            foreground.ProcessName, state.VideoDecodeProcesses, cancellationToken);
        var publisherIsForeground = string.Equals(videoApp, foreground.ProcessName, StringComparison.OrdinalIgnoreCase);
        if (userActivity is null && videoApp is not null && (publisherIsForeground || inspecting || foreground.ProcessId == 0 ||
            state.IdleTime >= TimeSpan.FromMinutes(5)))
        {
            var videoWorkloads = _workloads.Sample(foreground.ProcessId, cancellationToken)
                .Where(workload => !workload.ProcessName.Equals(videoApp, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            return Track(ActivityContext.ForVideo(
                videoApp, "", publisherIsForeground ? foreground.ProcessId : 0, TimeSpan.Zero, confidence: 0.95)
                with { ConcurrentWorkloads = videoWorkloads, Signals = [new("windows_playback", "video_playing", 0.95)] });
        }

        if (inspecting)
        {
            _inspectionStarted ??= state.Timestamp;
            // Give users time to see the active setting before the inspection window becomes the activity.
            if (state.Timestamp - _inspectionStarted.Value < TimeSpan.FromSeconds(30) &&
                _lastContext is { Type: not (ActivityType.Unknown or ActivityType.Video) } previous &&
                (previous.Type == ActivityType.Idle ||
                 (previous.ForegroundProcessId > 0 && state.IdleTime < TimeSpan.FromMinutes(5) && IsStillRunning(previous))))
            {
                return Track(previous with
                {
                    ConcurrentWorkloads = _workloads.Sample(previous.ForegroundProcessId, cancellationToken)
                });
            }
        }
        else
        {
            _inspectionStarted = null;
        }

        var workloads = _workloads.Sample(foreground.ProcessId, cancellationToken);
        var type = userActivity ?? _applications.Identify(foreground.ProcessName, foreground.ProcessId, foreground.StartTime);
        if (userActivity is null && type == ActivityType.Browsing && preferences.Privacy.CollectWindowTitles &&
            foreground.WindowTitle?.Contains(".pdf", StringComparison.OrdinalIgnoreCase) == true &&
            foreground.ProcessName.ToLowerInvariant() is "msedge" or "chrome" or "firefox" or "brave")
        {
            type = ActivityType.Reading;
        }

        if (userActivity is null && type == ActivityType.Coding)
        {
            var compilers = workloads.Where(workload =>
                _applications.Identify(workload.ProcessName, 0, default) == ActivityType.Compilation).ToArray();
            if (compilers.Length > 0)
            {
                var descendants = ProcessTree.DescendantsOf(foreground.ProcessId);
                var related = compilers.Where(workload => descendants.Contains(workload.ProcessId))
                    .Select(workload => workload.ProcessId).ToHashSet();
                if (related.Count > 0)
                {
                    type = ActivityType.Compilation;
                    workloads = workloads.Where(workload => !related.Contains(workload.ProcessId)).ToArray();
                }
            }
        }

        if (userActivity is null && type == ActivityType.Browsing &&
            preferences.Privacy.CollectWindowTitles && IsKnownSocialTitle(foreground.WindowTitle))
        {
            type = ActivityType.Social;
        }

        var optionalContext = type == ActivityType.Unknown ? ClassifyActivity(foreground) : null;
        if (optionalContext is { Type: not (ActivityType.Idle or ActivityType.Video) })
            type = optionalContext.Type;

        if (userActivity is null && type is (ActivityType.Unknown or ActivityType.Desktop or ActivityType.Browsing or ActivityType.Media) && videoApp is not null)
        {
            return Track(ActivityContext.ForVideo(videoApp, "", 0, TimeSpan.Zero, confidence: 0.9) with
            {
                Signals = [new("windows_playback", "video_playing", 0.9)],
                ConcurrentWorkloads = workloads.Where(workload =>
                    !workload.ProcessName.Equals(videoApp, StringComparison.OrdinalIgnoreCase)).ToArray()
            });
        }

        var isIdle = state.IdleTime >= TimeSpan.FromMinutes(5) && type is not (ActivityType.Video or ActivityType.Communication);
        var context = isIdle ? ActivityContext.ForIdle(state.IdleTime) : new ActivityContext
        {
            Type = type,
            Confidence = type == ActivityType.Unknown ? 0 : optionalContext?.Confidence ?? 0.85,
            ForegroundProcessName = foreground.ProcessName,
            ForegroundProcessPath = foreground.ExecutablePath,
            ForegroundProcessId = foreground.ProcessId,
            Duration = TimeSpan.Zero,
            DetectedAt = state.Timestamp,
            Signals = type == ActivityType.Unknown ? [] : [new(userActivity.HasValue ? "user_rule" : type == ActivityType.Compilation ? "active_compiler" : "foreground_process", foreground.ProcessName, 0.85)]
        };

        return Track(context with { ConcurrentWorkloads = workloads });
    }

    public async Task<ActivityContext> DetectAsync(CancellationToken cancellationToken = default)
    {
        var foreground = await _telemetry.GetForegroundInfoAsync(cancellationToken);
        return Track(ClassifyActivity(foreground));
    }

    private static bool IsKnownSocialTitle(string? title) =>
        title is not null && new[] { "Reddit", "Instagram", "Facebook", "TikTok" }.Any(site =>
            title.EndsWith($" - {site}", StringComparison.OrdinalIgnoreCase) ||
            title.EndsWith($" | {site}", StringComparison.OrdinalIgnoreCase) ||
            title.Equals(site, StringComparison.OrdinalIgnoreCase));

    private static bool IsStillRunning(ActivityContext context)
    {
        try
        {
            using var process = Process.GetProcessById(context.ForegroundProcessId);
            return !process.HasExited &&
                process.ProcessName.Equals(context.ForegroundProcessName, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private ActivityContext Track(ActivityContext context)
    {

        // Track activity duration
        if (_lastContext?.Type == context.Type && _lastContext.ForegroundProcessId == context.ForegroundProcessId)
        {
            context = context with { Duration = DateTimeOffset.UtcNow - _activityStartTime, PreviousType = _lastContext.Type, DetectedAt = _activityStartTime };
        }
        else
        {
            _activityStartTime = DateTimeOffset.UtcNow;
            context = context with { DetectedAt = _activityStartTime, PreviousType = _lastContext?.Type ?? ActivityType.Unknown };
        }

        _lastContext = context;
        return context;
    }

    private ActivityContext ClassifyActivity(ForegroundInfo foreground)
    {
        var processName = foreground.ProcessName.ToLowerInvariant();
        var windowTitle = foreground.WindowTitle?.ToLowerInvariant() ?? "";
        var executablePath = foreground.ExecutablePath?.ToLowerInvariant() ?? "";

        // Check rules in priority order
        foreach (var rule in _rules.Rules)
        {
            if (rule.Matches(processName, windowTitle, executablePath))
            {
                return rule.CreateContext(foreground, _rules.GetConfidence(rule.Type));
            }
        }

        // Default: check idle time
        var idleTime = GetIdleTime();
        if (idleTime > TimeSpan.FromMinutes(5))
        {
            return ActivityContext.ForIdle(idleTime);
        }

        return new ActivityContext
        {
            Type = ActivityType.Unknown,
            Confidence = 0.3,
            ForegroundProcessName = foreground.ProcessName,
            ForegroundProcessPath = foreground.ExecutablePath ?? string.Empty,
            ForegroundProcessId = foreground.ProcessId,
            ForegroundWindowTitle = foreground.WindowTitle,
            ForegroundCommandLine = foreground.CommandLine,
            Duration = DateTimeOffset.UtcNow - _activityStartTime,
            DetectedAt = DateTimeOffset.UtcNow
        };
    }

    private TimeSpan GetIdleTime()
    {
        try
        {
            var li = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
            if (GetLastInputInfo(ref li))
            {
                var idleMs = Environment.TickCount64 - li.dwTime;
                return TimeSpan.FromMilliseconds(Math.Max(0, idleMs));
            }
        }
        catch { }
        return TimeSpan.Zero;
    }

    // P/Invoke
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }
}

/// <summary>
/// Rule-based activity classification.
/// </summary>
internal sealed class ActivityClassificationRules
{
    public IReadOnlyList<ClassificationRule> Rules { get; } = new List<ClassificationRule>
    {
        // Gaming - highest priority (exclusive full-screen)
        new ClassificationRule(ActivityType.Gaming, 0.95,
            processPatterns: ["steam", "epicgames", "battle.net", "origin", "gog", "xbox", "game"],
            windowPatterns: ["game", "playing"],
            executablePatterns: ["games", "steamapps"]),

        // AI/ML Inference
        new ClassificationRule(ActivityType.AiInference, 0.9,
            processPatterns: ["python", "ollama", "llama", "whisper", "stable-diffusion", "comfyui", "automatic1111"],
            windowPatterns: ["inference", "training", "generating"],
            executablePatterns: ["site-packages", "models", "checkpoints"]),

        // Compilation/Build
        new ClassificationRule(ActivityType.Compilation, 0.9,
            processPatterns: ["msbuild", "dotnet", "csc", "vcbuild", "devenv", "msdev", "make", "cmake", "ninja", "gradle", "mvn", "cargo", "go build", "rustc", "javac", "tsc", "webpack", "vite", "esbuild", "rollup"],
            windowPatterns: ["build", "compiling", "building", "output", "error list"],
            executablePatterns: ["bin", "obj", "build", "dist", "target"]),

        // Video playback
        new ClassificationRule(ActivityType.Video, 0.85,
            processPatterns: ["vlc", "mpv", "mpc-hc", "potplayer", "kmplayer", "movies", "tv", "netflix", "youtube", "primevideo", "disneyplus", "hulu", "plex", "jellyfin", "emby", "wmplayer", "media player"],
            windowPatterns: ["playing", "video", "movie", "episode", "streaming"],
            executablePatterns: []),

        // Reading - PDFs, docs, ebooks
        new ClassificationRule(ActivityType.Reading, 0.9,
            processPatterns: ["acrord32", "foxit", "sumatra", "pdf", "kindle", "calibre", "okular", "evince", "zathura", "mupdf", "edge", "chrome", "firefox"],
            windowPatterns: [".pdf", "document", "reading", "ebook", "epub", "paper"],
            executablePatterns: []),

        // Social media
        new ClassificationRule(ActivityType.Social, 0.75,
            processPatterns: ["twitter", "x.com", "facebook", "instagram", "tiktok", "reddit", "discord", "slack", "teams", "whatsapp", "telegram", "signal"],
            windowPatterns: ["feed", "timeline", "chat", "messages", "notifications"],
            executablePatterns: []),

        // Coding/Editing
        new ClassificationRule(ActivityType.Coding, 0.85,
            processPatterns: ["code", "devenv", "rider", "idea", "pycharm", "webstorm", "clion", "goland", "vim", "nvim", "neovim", "emacs", "sublime", "notepad\\+\\+", "zed", "cursor", "windsurf"],
            windowPatterns: ["editor", "code", "workspace", "project", "solution", ".cs", ".js", ".ts", ".py", ".rs", ".go", ".java", ".cpp", ".h"],
            executablePatterns: ["src", "source", "projects", "repos"]),
    };

    public double GetConfidence(ActivityType type)
    {
        var rule = Rules.FirstOrDefault(r => r.Type == type);
        return rule?.BaseConfidence ?? 0.5;
    }
}

/// <summary>
/// Single classification rule.
/// </summary>
internal sealed class ClassificationRule
{
    public ActivityType Type { get; }
    public double BaseConfidence { get; }
    private readonly List<Regex> _processPatterns;
    private readonly List<Regex> _windowPatterns;
    private readonly List<Regex> _executablePatterns;

    public ClassificationRule(
        ActivityType type,
        double baseConfidence,
        IEnumerable<string> processPatterns,
        IEnumerable<string> windowPatterns,
        IEnumerable<string> executablePatterns)
    {
        Type = type;
        BaseConfidence = baseConfidence;
        _processPatterns = processPatterns.Select(p => new Regex(p, RegexOptions.IgnoreCase | RegexOptions.Compiled)).ToList();
        _windowPatterns = windowPatterns.Select(p => new Regex(p, RegexOptions.IgnoreCase | RegexOptions.Compiled)).ToList();
        _executablePatterns = executablePatterns.Select(p => new Regex(p, RegexOptions.IgnoreCase | RegexOptions.Compiled)).ToList();
    }

    public bool Matches(string processName, string windowTitle, string executablePath)
    {
        var processMatch = _processPatterns.Any(r => r.IsMatch(processName));
        var windowMatch = _windowPatterns.Any(r => r.IsMatch(windowTitle));
        var exeMatch = _executablePatterns.Any(r => r.IsMatch(executablePath));

        // Require process match + (window OR exe match) for higher confidence
        return processMatch && (windowMatch || exeMatch);
    }

    public ActivityContext CreateContext(ForegroundInfo foreground, double confidence)
    {
        return Type switch
        {
            ActivityType.Reading => ActivityContext.ForReading(foreground.ProcessName, foreground.ExecutablePath, foreground.ProcessId, TimeSpan.Zero, foreground.WindowTitle, confidence),
            ActivityType.Video => ActivityContext.ForVideo(foreground.ProcessName, foreground.ExecutablePath, foreground.ProcessId, TimeSpan.Zero, foreground.WindowTitle, confidence),
            ActivityType.Social => new ActivityContext
            {
                Type = ActivityType.Social,
                Confidence = confidence,
                ForegroundProcessName = foreground.ProcessName,
                ForegroundProcessPath = foreground.ExecutablePath,
                ForegroundProcessId = foreground.ProcessId,
                ForegroundWindowTitle = foreground.WindowTitle,
                ForegroundCommandLine = foreground.CommandLine,
                Duration = TimeSpan.Zero,
                DetectedAt = DateTimeOffset.UtcNow
            },
            ActivityType.Coding => ActivityContext.ForCoding(foreground.ProcessName, foreground.ExecutablePath, foreground.ProcessId, TimeSpan.Zero, foreground.WindowTitle, confidence),
            ActivityType.Compilation => ActivityContext.ForCompilation(foreground.ProcessName, foreground.ExecutablePath, foreground.ProcessId, TimeSpan.Zero, 0, confidence),
            ActivityType.AiInference => ActivityContext.ForAiInference(foreground.ProcessName, foreground.ExecutablePath, foreground.ProcessId, TimeSpan.Zero, 0, confidence),
            ActivityType.Gaming => ActivityContext.ForGaming(foreground.ProcessName, foreground.ExecutablePath, foreground.ProcessId, TimeSpan.Zero, foreground.WindowTitle, confidence),
            _ => new ActivityContext
            {
                Type = Type,
                Confidence = confidence,
                ForegroundProcessName = foreground.ProcessName,
                ForegroundProcessPath = foreground.ExecutablePath,
                ForegroundProcessId = foreground.ProcessId,
                ForegroundWindowTitle = foreground.WindowTitle,
                ForegroundCommandLine = foreground.CommandLine,
                Duration = TimeSpan.Zero,
                DetectedAt = DateTimeOffset.UtcNow
            }
        };
    }
}
