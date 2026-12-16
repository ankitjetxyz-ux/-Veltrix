namespace Veltrix.Service.Monitoring;

using System.Runtime.InteropServices;
using System.Security;
using Veltrix.Core.Models;
using Microsoft.CSharp.RuntimeBinder;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

public sealed partial class WindowsApplications
{
    private const string AppsFolder = "shell:::{4234d49b-0245-4df3-b780-3893943456e1}";
    private readonly object _discoveryGate = new();
    private ApplicationRegistry _registry = new(new Dictionary<string, DiscoveredApplication[]>(),
        new Dictionary<string, DiscoveredApplication>(), new Dictionary<string, DiscoveredApplication>(), new());
    private Task? _discoveryTask;
    private DateTimeOffset _nextRefresh;
    private readonly Dictionary<string, Task<DiscoveredApplication[]>> _shellScans = new();
    private readonly object _runningGate = new();
    private RunningApps _runningApps = new(new(StringComparer.OrdinalIgnoreCase), new(StringComparer.OrdinalIgnoreCase));
    private Task? _runningScan;
    private DateTimeOffset _nextRunningScan;
    private static readonly HashSet<string> ExcludedPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.Windows.SecHealthUI", "Microsoft.SecHealthUI", "Microsoft.Windows.StartMenuExperienceHost",
        "Microsoft.Windows.ShellExperienceHost", "Microsoft.Windows.Search", "Microsoft.LockApp", "Microsoft.Windows.LockApp"
    };

    internal ApplicationDiscoveryStatus Discovery => Volatile.Read(ref _registry).Status;

    internal void RequestRefresh(bool force) => _ = ScheduleDiscovery(force);

    internal Task RefreshAsync(bool force, CancellationToken token) => ScheduleDiscovery(force).WaitAsync(token);

    private void RequestRunningRefresh()
    {
        lock (_runningGate)
        {
            if (_runningScan is { IsCompleted: false } || DateTimeOffset.UtcNow < _nextRunningScan) return;
            _nextRunningScan = DateTimeOffset.UtcNow.AddSeconds(4);
            _runningScan = Task.Run(() =>
            {
                try
                {
                    var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    EnumWindows((window, _) =>
                    {
                        if (ResolveApplicationWindow(window) is { } found) ids.Add(found.App.Id);
                        return true;
                    }, 0);
                    var settings = profiles.Current;
                    var paths = settings.Added.Values.Concat(settings.Profiles.Values.Select(profile => profile.Application))
                        .Concat(_encountered.Values).Select(app => app.Path).OfType<string>()
                        .Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    Volatile.Write(ref _runningApps, new(ids, paths));
                }
                catch (Exception ex) { logger.LogWarning(ex, "Could not refresh the running application list"); }
            });
        }
    }

    private Task ScheduleDiscovery(bool force)
    {
        lock (_discoveryGate)
        {
            if (_discoveryTask is { IsCompleted: false } running) return running;
            if (!force && DateTimeOffset.UtcNow < _nextRefresh) return Task.CompletedTask;

            var previous = Volatile.Read(ref _registry);
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _discoveryTask = completion.Task;
            Volatile.Write(ref _registry, previous with { Status = previous.Status with { IsRefreshing = true } });
            try
            {
                var thread = new Thread(() => CompleteDiscovery(previous, completion))
                {
                    IsBackground = true, Name = "Windows application discovery"
                };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not start Windows application discovery");
                PublishDiscovery(previous with { Status = new(CompletedAt: DateTimeOffset.UtcNow,
                    Error: "Windows application discovery could not start.") }, completion);
            }
            return completion.Task;
        }
    }

    private void CompleteDiscovery(ApplicationRegistry previous, TaskCompletionSource completion)
    {
        ApplicationRegistry result;
        try
        {
            var providers = new Dictionary<string, DiscoveredApplication[]>(previous.ProviderApps);
            var failures = new List<string>();
            const string StartMenu = "Start menu and Store apps";
            const string Shortcuts = "Start menu shortcuts";
            var appsFolder = StartShellScan(StartMenu, ReadAppsFolder);
            var shortcuts = StartShellScan(Shortcuts, ReadShortcuts);
            using var shellDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));

            void ReadProvider(string name, Action<List<DiscoveredApplication>> read)
            {
                var apps = new List<DiscoveredApplication>();
                try
                {
                    read(apps);
                }
                catch (Exception ex) when (IsDiscoveryException(ex) || ex is OperationCanceledException)
                {
                    logger.LogWarning(ex, "Could not refresh the {Provider} application source", name);
                    failures.Add(name);
                    apps.AddRange(previous.ProviderApps.GetValueOrDefault(name) ?? []);
                }
                providers[name] = apps.Where(CanConfigure).ToArray();
            }

            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                ReadProvider($"App Paths ({hive}, {view})", apps => ReadRegistry(hive, view, @"App Paths", apps, ReadAppPath));
                ReadProvider($"installed Win32 apps ({hive}, {view})", apps => ReadRegistry(hive, view, @"Uninstall", apps, ReadInstalledProduct));
            }

            Volatile.Write(ref _registry, BuildRegistry(previous.Status with { IsRefreshing = true }));
            ReadProvider(StartMenu, apps => apps.AddRange(appsFolder.WaitAsync(shellDeadline.Token).GetAwaiter().GetResult()));
            ReadProvider(Shortcuts, apps => apps.AddRange(shortcuts.WaitAsync(shellDeadline.Token).GetAwaiter().GetResult()));
            var error = failures.Count == 0 ? null : "Could not refresh " + string.Join(", ", failures) + ".";
            result = BuildRegistry(new(CompletedAt: DateTimeOffset.UtcNow, Error: error));

            ApplicationRegistry BuildRegistry(ApplicationDiscoveryStatus status)
            {
                var saved = SavedIdentities();
                var byIdentity = new Dictionary<string, DiscoveredApplication>(StringComparer.OrdinalIgnoreCase);
                var byId = new Dictionary<string, DiscoveredApplication>(StringComparer.OrdinalIgnoreCase);
                var orderedProviders = providers.OrderBy(provider => provider.Key switch { StartMenu => 0, Shortcuts => 1, _ => 2 });
                foreach (var app in orderedProviders.SelectMany(provider => provider.Value))
                {
                    var entry = UseSavedIdentity(app, saved);
                    if (byIdentity.TryAdd(IdentityKey(entry), entry)) byId.TryAdd(entry.Id, entry);
                }
                return new(new Dictionary<string, DiscoveredApplication[]>(providers), byIdentity, byId, status);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Windows application discovery failed");
            result = Volatile.Read(ref _registry) with { Status = new(CompletedAt: DateTimeOffset.UtcNow,
                Error: "Windows application discovery failed.") };
        }
        PublishDiscovery(result, completion);
    }

    private Task<DiscoveredApplication[]> StartShellScan(string name, Action<List<DiscoveredApplication>> read)
    {
        if (_shellScans.TryGetValue(name, out var pending)) return pending;
        var completion = new TaskCompletionSource<DiscoveredApplication[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var apps = new List<DiscoveredApplication>();
                read(apps);
                completion.SetResult(apps.ToArray());
            }
            catch (Exception ex) { completion.SetException(ex); }
        }) { IsBackground = true, Name = name };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return _shellScans[name] = completion.Task;
    }

    private void PublishDiscovery(ApplicationRegistry result, TaskCompletionSource completion)
    {
        lock (_discoveryGate)
        {
            Volatile.Write(ref _registry, result);
            foreach (var name in _shellScans.Keys.ToArray())
                if (_shellScans[name].IsCompleted) _shellScans.Remove(name);
            _nextRefresh = DateTimeOffset.UtcNow.AddMinutes(2);
            if (_processes.Count > 256) _processes.Clear();
            completion.SetResult();
        }
    }

    private void ReadAppsFolder(List<DiscoveredApplication> apps) => WithShell("Shell.Application", shell =>
    {
        dynamic folder = shell.NameSpace(AppsFolder) ?? throw new InvalidOperationException("Windows AppsFolder is unavailable.");
        try
        {
            dynamic items = folder.Items();
            try
            {
                int count = items.Count;
                for (var index = 0; index < count; index++)
                {
                    object? entry = null;
                    try
                    {
                        entry = items.Item(index);
                        if (entry is null) continue;
                        dynamic item = entry;
                        string? name = item.Name as string;
                        string? path = item.Path as string;
                        var aumid = ReadShellProperty(entry, "System.AppUserModel.ID");
                        var package = PackageId(aumid) ?? PackageId(path);
                        if (package is not null)
                        {
                            var packageFamily = package[..package.IndexOf('!')];
                            apps.Add(new(PackageKey(package), string.IsNullOrWhiteSpace(name) ? packageFamily[..packageFamily.LastIndexOf('_')] : name.Trim(),
                                AppUserModelId: package, Publisher: ReadShellProperty(entry, "System.Company"), Installation: "Windows package"));
                        }
                        else if ((ExecutablePath(ReadShellProperty(entry, "System.Link.TargetParsingPath")) ?? ExecutablePath(path)) is { } exe)
                            apps.Add(FromPath(exe, name, "Start menu"));
                    }
                    catch (Exception ex) when (IsDiscoveryException(ex))
                    {
                        logger.LogWarning(ex, "Could not read AppsFolder item {Index}", index);
                    }
                    finally { ReleaseShellObject(entry); }
                }
            }
            finally { ReleaseShellObject(items); }
        }
        finally { ReleaseShellObject(folder); }
    });

    private void ReadShortcuts(List<DiscoveredApplication> apps) => WithShell("WScript.Shell", shell =>
    {
        foreach (var kind in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
        {
            var root = Environment.GetFolderPath(kind);
            if (!Directory.Exists(root)) continue;
            foreach (var shortcut in Directory.EnumerateFiles(root, "*.lnk",
                new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            {
                object? link = null;
                try
                {
                    link = shell.CreateShortcut(shortcut);
                    string? target = link is null ? null : ((dynamic)link).TargetPath as string;
                    if (ExecutablePath(target) is { } exe)
                        apps.Add(FromPath(exe, Path.GetFileNameWithoutExtension(shortcut), "Start menu shortcut"));
                }
                catch (Exception ex) when (IsDiscoveryException(ex))
                {
                    logger.LogWarning(ex, "Could not read application shortcut {Shortcut}", shortcut);
                }
                finally { ReleaseShellObject(link); }
            }
        }
    });

    private void ReadRegistry(RegistryHive hive, RegistryView view, string name, List<DiscoveredApplication> apps,
        Func<RegistryKey, DiscoveredApplication?> read)
    {
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var registrations = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\" + name);
        if (registrations is null) return;
        foreach (var registration in registrations.GetSubKeyNames())
        {
            try
            {
                using var key = registrations.OpenSubKey(registration);
                if (key is not null && read(key) is { } app) apps.Add(app);
            }
            catch (Exception ex) when (IsDiscoveryException(ex))
            {
                logger.LogWarning(ex, "Could not read application registration {Registration} in {Hive} {View} {Provider}",
                    registration, hive, view, name);
            }
        }
    }

    private static DiscoveredApplication? ReadAppPath(RegistryKey key)
    {
        if (key.GetValue(null) is not string path) return null;
        var exe = ExecutablePath(path) ?? ExecutablePath(path.Trim().Trim('"') + ".exe");
        return exe is null ? null : FromPath(exe, installation: "Registered Win32");
    }

    private static DiscoveredApplication? ReadInstalledProduct(RegistryKey key)
    {
        if (key.GetValue("DisplayName") is not string name || key.GetValue("SystemComponent") is 1 ||
            key.GetValue("DisplayIcon") is not string icon) return null;
        var separator = icon.LastIndexOf(',');
        if (separator >= 0 && int.TryParse(icon[(separator + 1)..], out _)) icon = icon[..separator];
        var exe = ExecutablePath(icon.TrimStart('@'));
        if (exe is null) return null;
        var file = Path.GetFileNameWithoutExtension(exe);
        if (file.StartsWith("unins", StringComparison.OrdinalIgnoreCase) ||
            file.Equals("setup", StringComparison.OrdinalIgnoreCase) || file.Equals("update", StringComparison.OrdinalIgnoreCase)) return null;
        var app = FromPath(exe, name, "Installed desktop app");
        return app with { Publisher = key.GetValue("Publisher") as string ?? app.Publisher };
    }

    private string? ReadShellProperty(object item, string property)
    {
        try { return ((dynamic)item).ExtendedProperty(property) as string; }
        catch (Exception ex) when (IsDiscoveryException(ex))
        {
            logger.LogDebug(ex, "Could not read optional shell property {Property}", property);
            return null;
        }
    }

    private static void WithShell(string programId, Action<dynamic> read)
    {
        var type = Type.GetTypeFromProgID(programId) ?? throw new InvalidOperationException($"{programId} is not registered.");
        var shell = Activator.CreateInstance(type) ?? throw new InvalidOperationException($"{programId} could not be created.");
        try { read(shell); }
        finally { ReleaseShellObject(shell); }
    }

    private static void ReleaseShellObject(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }

    private static string? PackageId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var id = value.Trim();
        if (id.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase) ||
            id.StartsWith(AppsFolder + "\\", StringComparison.OrdinalIgnoreCase) ||
            id.StartsWith(AppsFolder[6..] + "\\", StringComparison.OrdinalIgnoreCase))
            id = id[(id.IndexOf('\\') + 1)..];
        var separator = id.IndexOf('!');
        return separator > 0 && separator < id.Length - 1 && id[..separator].Contains('_') &&
            !id.Contains('\\') && !id.Contains('/') ? id : null;
    }

    private static string? ExecutablePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var path = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
        return IsExecutable(path) ? path : null;
    }

    private static bool IsDiscoveryException(Exception error) => error is COMException or RuntimeBinderException or
        InvalidCastException or ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or
        SecurityException or NotSupportedException or System.ComponentModel.Win32Exception;

    private sealed record ApplicationRegistry(IReadOnlyDictionary<string, DiscoveredApplication[]> ProviderApps,
        IReadOnlyDictionary<string, DiscoveredApplication> ByIdentity, IReadOnlyDictionary<string, DiscoveredApplication> ById,
        ApplicationDiscoveryStatus Status);

    private sealed record RunningApps(HashSet<string> Ids, HashSet<string> Paths);
}
