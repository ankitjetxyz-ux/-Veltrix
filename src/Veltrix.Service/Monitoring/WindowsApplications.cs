namespace Veltrix.Service.Monitoring;

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Veltrix.Core.Models;
using Microsoft.Extensions.Logging;

public sealed partial class WindowsApplications(ApplicationProfileStore profiles, ILogger<WindowsApplications> logger)
{
    internal sealed record Foreground(DiscoveredApplication App, nint Window, uint ProcessId, long ProcessStart);
    private sealed record ProcessIdentity(long Start, DiscoveredApplication? App, string? Name);
    private readonly ConcurrentDictionary<uint, ProcessIdentity> _processes = new();
    private readonly ConcurrentDictionary<string, DiscoveredApplication> _encountered = new();

    private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
    {
        "Veltrix.UI", "Veltrix.Service", "AdaptiveComputing.UI", "AdaptiveComputing.Service", "Taskmgr", "SecurityHealthSystray",
        "SecHealthUI", "consent", "CredentialUIBroker", "LogonUI", "LockApp", "Narrator", "Magnify", "osk",
        "SecurityHealthHost", "SecurityHealthService", "MsMpEng", "MsSense", "Utilman", "sethc", "AtBroker", "Winlogon",
        "BioEnrollmentHost", "CloudExperienceHostBroker", "AccountsControlHost",
        "ShellHost", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "SearchApp", "TextInputHost",
        "dwm", "sihost", "ApplicationFrameHost", "RuntimeBroker", "SystemSettingsBroker", "rundll32",
        "svchost", "services", "csrss", "smss", "lsass", "wininit", "fontdrvhost", "dllhost", "conhost", "ctfmon"
    };

    internal static nint CurrentWindow => GetForegroundWindow();

    internal bool MatchesProcess(Foreground application, uint processId)
    {
        if (processId == 0) return false;
        if (processId == application.ProcessId) return ResolveProcess(processId)?.Start == application.ProcessStart;
        if (ResolveProcess(processId)?.App is not { } candidate) return false;
        if (application.App.AppUserModelId is { } aumid)
            return string.Equals(candidate.AppUserModelId, aumid, StringComparison.OrdinalIgnoreCase);
        return application.App.Path is { } path && string.Equals(candidate.Path, path, StringComparison.OrdinalIgnoreCase);
    }

    internal Foreground? FindWindow(string applicationId)
    {
        if (applicationId == Desktop.Id) return null;
        Foreground? found = null;
        EnumWindows((window, _) =>
        {
            if (ResolveApplicationWindow(window) is not { } candidate || candidate.App.Id != applicationId) return true;
            found = candidate;
            return false;
        }, 0);
        return found;
    }

    internal bool IsTransientWindow(nint window)
    {
        if (window == 0) return false;
        GetWindowThreadProcessId(window, out var pid);
        if (pid == Environment.ProcessId) return true;
        var process = ResolveProcess(pid);
        if (process?.Name is { } name && TransientProcesses.Contains(name)) return true;
        return WindowClass(window) switch
        {
            "ControlCenterWindow" => process?.Name is { } shell &&
                (shell.Equals("ShellHost", StringComparison.OrdinalIgnoreCase) ||
                 shell.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase)),
            "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" => process?.Name?.Equals("explorer", StringComparison.OrdinalIgnoreCase) == true,
            _ => false
        };
    }

    internal Foreground? Resolve(nint window, bool includeMinimized = false)
    {
        if (window == 0 || !includeMinimized && !IsPresentable(window)) return null;
        if (window == GetShellWindow() || WindowClass(window) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
            return null;

        GetWindowThreadProcessId(window, out var pid);
        var process = ResolveProcess(pid);
        if (process?.Name?.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) == true)
        {
            EnumChildWindows(window, (child, _) =>
            {
                GetWindowThreadProcessId(child, out var childPid);
                if (childPid == pid || ResolveProcess(childPid) is not { App.AppUserModelId: not null } package) return true;
                pid = childPid;
                process = package;
                return false;
            }, 0);
        }

        if (process?.App is not { } app) return null;
        if (Volatile.Read(ref _registry).ByIdentity.TryGetValue(IdentityKey(app), out var match))
            app = match with { Path = app.Path ?? match.Path };
        app = UseSavedIdentity(app, SavedIdentities());
        _encountered[app.Id] = app;
        return new(app, window, pid, process.Start);
    }

    internal bool CanConfigure(DiscoveredApplication app)
    {
        if (app.Path is { } path && Excluded.Contains(Path.GetFileNameWithoutExtension(path))) return false;
        if (app.AppUserModelId is not { } id) return true;
        var separator = id.IndexOf('_');
        return separator < 0 || !ExcludedPackages.Contains(id[..separator]);
    }

    public DiscoveredApplication? Find(string id)
    {
        var settings = profiles.Current;
        return id == Desktop.Id ? Desktop : id == Sharing.Id ? Sharing : Volatile.Read(ref _registry).ById.GetValueOrDefault(id) ?? _encountered.GetValueOrDefault(id) ??
            settings.Added.GetValueOrDefault(id) ?? settings.Profiles.GetValueOrDefault(id)?.Application;
    }

    public void Add(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new ArgumentException("Select an existing local executable.");
        var app = FromPath(path);
        if (!CanConfigure(app)) throw new ArgumentException("Windows infrastructure cannot be configured.");
        app = UseSavedIdentity(Volatile.Read(ref _registry).ByIdentity.GetValueOrDefault(IdentityKey(app)) ?? app, SavedIdentities());
        profiles.Update(s => s with { Added = new(s.Added) { [app.Id] = app } });
    }

    internal IReadOnlyList<ApplicationListing> List(IReadOnlyDictionary<string, ApplicationExecution> results, string? activeEnvironment,
        out ApplicationDiscoveryStatus discovery)
    {
        RequestRunningRefresh();
        var observed = Volatile.Read(ref _runningApps);
        var registry = Volatile.Read(ref _registry);
        var installed = registry.ById;
        discovery = registry.Status;
        var settings = profiles.Current;
        var saved = SavedIdentities(settings);
        var available = installed.Values.Select(app => UseSavedIdentity(app, saved).Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        available.Add(Desktop.Id);
        available.Add(Sharing.Id);
        return installed.Values.Concat(settings.Added.Values).Concat(_encountered.Values)
            .Prepend(Desktop).Prepend(Sharing).Concat(settings.Profiles.Values.Select(p => p.Application))
            .Where(CanConfigure).Select(app => UseSavedIdentity(app, saved))
            .DistinctBy(a => IdentityKey(a), StringComparer.OrdinalIgnoreCase).DistinctBy(a => a.Id, StringComparer.OrdinalIgnoreCase)
            .Where(a => a.Path is null || available.Contains(a.Id) || observed.Ids.Contains(a.Id) ||
                settings.Profiles.ContainsKey(a.Id) || settings.Added.ContainsKey(a.Id) || observed.Paths.Contains(a.Path))
            .OrderBy(a => a.Id == Sharing.Id ? 0 : a.Id == Desktop.Id ? 1 : 2)
            .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(a => new ApplicationListing(a, available.Contains(a.Id) || observed.Ids.Contains(a.Id) ||
                a.Path is { } path && observed.Paths.Contains(path),
                a.Id == Desktop.Id || a.Id == Sharing.Id ? a.Id == activeEnvironment : observed.Ids.Contains(a.Id),
                settings.Profiles.GetValueOrDefault(a.Id), results.GetValueOrDefault(a.Id))).ToArray();
    }

    private Foreground? ResolveApplicationWindow(nint window)
    {
        if (!IsWindowVisible(window)) return null;
        const long ToolWindow = 0x80, AppWindow = 0x40000;
        var style = (long)GetWindowLongPtr(window, -20);
        if ((style & AppWindow) == 0 && ((style & ToolWindow) != 0 || GetWindow(window, 4) != 0)) return null;
        try
        {
            return Resolve(window, includeMinimized: true);
        }
        catch (Exception ex) when (IsDiscoveryException(ex))
        {
            logger.LogDebug(ex, "Could not resolve running application window {Window}", window);
            return null;
        }
    }

    private SavedIdentityIndex? _savedIdentities;

    private IReadOnlyDictionary<string, DiscoveredApplication> SavedIdentities(ApplicationSettings? snapshot = null)
    {
        var settings = snapshot ?? profiles.Current;
        if (Volatile.Read(ref _savedIdentities) is { } cached && ReferenceEquals(cached.Settings, settings))
            return cached.Identities;
        var entries = settings.Profiles.Values.OrderByDescending(profile => profile.ModifiedAt)
            .Select(profile => profile.Application).Concat(settings.Added.Values);
        var index = IndexSavedIdentities(entries);
        Volatile.Write(ref _savedIdentities, new(settings, index));
        return index;
    }

    internal static IReadOnlyDictionary<string, DiscoveredApplication> IndexSavedIdentities(IEnumerable<DiscoveredApplication> entries)
    {
        var index = new Dictionary<string, DiscoveredApplication>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in entries) index.TryAdd(IdentityKey(app), app);
        foreach (var group in index.Values.Where(app => app.Path is not null).GroupBy(app => app.Path, StringComparer.OrdinalIgnoreCase).ToArray())
        {
            // One executable may host multiple packaged apps. Only add an alias for a unique identity.
            var candidates = group.ToArray();
            if (candidates.Length == 1) index.TryAdd($"fallback:{group.Key}", candidates[0]);
        }
        return index;
    }

    private static string IdentityKey(DiscoveredApplication app) => app.AppUserModelId is { Length: > 0 } id
        ? $"package:{id}" : app.Path is { Length: > 0 } path ? $"path:{path}" : app.Id;

    internal static DiscoveredApplication UseSavedIdentity(DiscoveredApplication app,
        IReadOnlyDictionary<string, DiscoveredApplication> saved) =>
        (saved.TryGetValue(IdentityKey(app), out var existing) ||
            app.Path is { } path && saved.TryGetValue($"fallback:{path}", out existing) &&
            (app.AppUserModelId is null || existing.AppUserModelId is null)) ? app with
        {
            Id = existing.Id,
            Path = app.Path ?? existing.Path,
            AppUserModelId = app.AppUserModelId ?? existing.AppUserModelId
        } : app;

    private sealed record SavedIdentityIndex(ApplicationSettings Settings,
        IReadOnlyDictionary<string, DiscoveredApplication> Identities);

    private ProcessIdentity? ResolveProcess(uint id)
    {
        if (id == 0 || id == Environment.ProcessId) return null;
        try
        {
            using var process = Process.GetProcessById((int)id);
            var start = process.StartTime.ToFileTimeUtc();
            if (_processes.TryGetValue(id, out var cached) && cached.Start == start) return cached;
            var name = process.ProcessName;
            DiscoveredApplication? app = null;
            if (!Excluded.Contains(name))
            {
                using var handle = OpenProcess(0x1000, false, id);
                if (!handle.IsInvalid)
                {
                    var path = new StringBuilder(32768);
                    var size = path.Capacity;
                    var exe = QueryFullProcessImageName(handle, 0, path, ref size) ? path.ToString() : null;
                    uint length = 0;
                    GetApplicationUserModelId(handle, ref length, null);
                    var modelId = length is > 0 and < 1024 ? new StringBuilder((int)length) : null;
                    if (modelId is not null && GetApplicationUserModelId(handle, ref length, modelId) == 0)
                    {
                        var aumid = modelId.ToString();
                        app = new(PackageKey(aumid), name, exe, aumid, Installation: "Windows package");
                    }
                    else if (exe is not null) app = FromPath(exe);
                }
            }
            return _processes[id] = new(start, app, name);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static string PackageKey(string aumid) => "package:" + aumid.ToUpperInvariant();
    private static bool IsExecutable(string? path) => path is not null && Path.IsPathFullyQualified(path) &&
        !path.StartsWith(@"\\", StringComparison.Ordinal) && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
        File.Exists(path);

    private static DiscoveredApplication FromPath(string exe, string? name = null, string? installation = null)
    {
        exe = Path.GetFullPath(exe);
        FileVersionInfo? info = null;
        try { info = FileVersionInfo.GetVersionInfo(exe); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
        var description = info?.FileDescription?.Trim();
        var displayName = !string.IsNullOrWhiteSpace(name) ? name.Trim() : !string.IsNullOrWhiteSpace(description)
            ? description : Path.GetFileNameWithoutExtension(exe);
        return new("exe:" + exe.ToUpperInvariant(), displayName, exe, Publisher: info?.CompanyName, Installation: installation);
    }

    internal static IDisposable Observe(Action<nint> changed, Func<nint, bool> isTracked, Action<nint> shown) =>
        new ForegroundHook(changed, isTracked, shown);

    private sealed class ForegroundHook : IDisposable
    {
        private readonly TaskCompletionSource<System.Windows.Threading.Dispatcher> _dispatcher = new();
        private readonly WinEventProc _callback;
        private readonly Action<nint> _changed;
        private System.Windows.Threading.DispatcherTimer? _layoutTimer;

        public ForegroundHook(Action<nint> changed, Func<nint, bool> isTracked, Action<nint> shown)
        {
            _changed = changed;
            _callback = (_, eventId, window, objectId, childId, _, _) =>
            {
                var foreground = CurrentWindow;
                if (eventId is 0x800B or 0x000B)
                {
                    if (childId == 0 && objectId == 0 && window != 0)
                        _layoutTimer?.Start();
                    return;
                }
                if (eventId is 0x0003 or 0x0020 || objectId == 0 && childId == 0 && window != 0 &&
                    (window == foreground || isTracked(window))) changed(foreground);
                else if ((eventId is 0x8002 or 0x8018) && objectId == 0 && childId == 0 && window != 0)
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                        System.Windows.Threading.DispatcherPriority.Background, new Action(() => shown(window)));
            };
            var thread = new Thread(Run) { IsBackground = true, Name = "Foreground window events" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        private void Run()
        {
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            var hooks = new[]
            {
                SetWinEventHook(0x0003, 0x0003, 0, _callback, 0, 0, 2), // Foreground
                SetWinEventHook(0x0016, 0x0017, 0, _callback, 0, 0, 2), // Minimize and restore
                SetWinEventHook(0x0020, 0x0020, 0, _callback, 0, 0, 2), // Desktop switch
                SetWinEventHook(0x000B, 0x000B, 0, _callback, 0, 0, 2), // Move/resize ended
                SetWinEventHook(0x800B, 0x800B, 0, _callback, 0, 0, 2), // Window location
                SetWinEventHook(0x8001, 0x8003, 0, _callback, 0, 0, 2), // Destroy, show and hide
                SetWinEventHook(0x8017, 0x8018, 0, _callback, 0, 0, 2) // Cloak and uncloak
            };
            var reconcile = new System.Windows.Threading.DispatcherTimer(
                TimeSpan.FromMilliseconds(750), System.Windows.Threading.DispatcherPriority.Background,
                (_, _) => _changed(CurrentWindow), dispatcher);
            _layoutTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(110) };
            _layoutTimer.Tick += (_, _) => { _layoutTimer.Stop(); _changed(CurrentWindow); };
            _dispatcher.SetResult(dispatcher);
            try { System.Windows.Threading.Dispatcher.Run(); }
            finally
            {
                reconcile.Stop();
                _layoutTimer.Stop();
                foreach (var hook in hooks)
                    if (hook != 0) UnhookWinEvent(hook);
                GC.KeepAlive(_callback);
            }
        }

        public void Dispose()
        {
            if (_dispatcher.Task.IsCompletedSuccessfully)
                _dispatcher.Task.Result.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Send);
            else
                _ = DisposeWhenReadyAsync();
        }

        private async Task DisposeWhenReadyAsync() =>
            (await _dispatcher.Task).BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Send);
    }

    private delegate bool EnumWindowProc(nint window, nint data);
    private delegate void WinEventProc(nint hook, uint eventId, nint window, int objectId, int child, uint thread, uint time);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int count);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowProc callback, nint data);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint window, EnumWindowProc callback, nint data);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventProc callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(
        Microsoft.Win32.SafeHandles.SafeProcessHandle process, uint flags, StringBuilder path, ref int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(
        Microsoft.Win32.SafeHandles.SafeProcessHandle process, ref uint length, StringBuilder? id);
    [DllImport("kernel32.dll")] private static extern Microsoft.Win32.SafeHandles.SafeProcessHandle OpenProcess(
        uint access, bool inheritHandle, uint processId);
}
