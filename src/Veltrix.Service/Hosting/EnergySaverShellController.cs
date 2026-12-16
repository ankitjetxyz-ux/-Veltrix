namespace Veltrix.Service.Hosting;

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using Veltrix.Core.Capabilities.Windows;
using Veltrix.Core.Models;

internal sealed record EnergySaverObservation(bool? Enabled, PowerSource Source, int BatteryPercent);

internal sealed record EnergySaverShellCapability(bool CanSwitch, string Detail);

internal sealed record EnergySaverShellResult(DateTimeOffset Started, bool Requested, bool? Initial, bool? Actual,
    string Provider, string Status, double Milliseconds, int RetryCount, string? Detail)
{
    public bool VerifiedTransition => Status == "Applied and verified";
}

internal sealed class EnergySaverShellController(WindowsTelemetryCapability telemetry)
{
    private const string Provider = "Windows Quick Settings UI Automation";
    private const string TileId = "Microsoft.QuickAction.BatterySaver";
    private const string TrayButtonId = "ControlCenterButton";
    private readonly SemaphoreSlim _operation = new(1, 1);

    public Task<EnergySaverShellCapability> InspectAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (tile, detail, _) = FindTile();
        if (tile is null) return new EnergySaverShellCapability(false, detail);
        var pattern = tile.TryGetCurrentPattern(TogglePattern.Pattern, out _) ? "TogglePattern"
            : tile.TryGetCurrentPattern(InvokePattern.Pattern, out _) ? "InvokePattern" : null;
        return pattern is null
            ? new EnergySaverShellCapability(false, "The tile exposes neither TogglePattern nor InvokePattern.")
            : new EnergySaverShellCapability(true, $"{TileId} exposes {pattern}.");
    }, cancellationToken);

    public async Task<EnergySaverObservation> ReadAsync()
    {
        var battery = await telemetry.GetBatteryInfoAsync();
        return new EnergySaverObservation(battery.EnergySaverEnabled, battery.PowerSource, battery.PercentRemaining);
    }

    public async Task<EnergySaverShellResult> SetEnergySaverAsync(bool enabled, bool expected, PowerSource source,
        CancellationToken cancellationToken, Func<bool>? isCurrent = null, bool waitForPanel = false)
    {
        var started = DateTimeOffset.UtcNow;
        var elapsed = Stopwatch.StartNew();
        EnergySaverObservation? initial = null;
        AutomationElement? openedBy = null;
        IntPtr openedPanel = IntPtr.Zero;
        uint? inputAtOpen = null;
        var locked = await _operation.WaitAsync(TimeSpan.FromSeconds(2), cancellationToken);
        if (!locked) return Result(null, "Deferred", "Another Energy Saver operation is in progress.");
        try
        {
            initial = await ReadAsync();
            if (initial.Source != source || initial.Enabled != expected)
                return Result(initial.Enabled, "Deferred", "Windows state changed since the previous observation.");
            if (initial.Enabled == enabled) return Result(initial.Enabled, "Already applied");
            if (!enabled && initial.Source == PowerSource.Battery && initial.BatteryPercent is < 20)
                return Result(initial.Enabled, "Deferred", "Battery charge is too low to disable Energy Saver.");
            if (!SupportsQuickSettings())
                return Result(initial.Enabled, "Unavailable", "Quick Settings automation requires an interactive Windows 11 24H2 or later session.");

            // Use the accessibility control to open the panel only when Windows has not already shown it.
            var lookup = await Task.Run(FindTile, cancellationToken);
            if (lookup.Tile is null && FindPanelWindows().Count == 0 && isCurrent?.Invoke() != false)
            {
                inputAtOpen = ReadLastInput();
                openedBy = await Task.Run(() => TryOpenControlCenter(isCurrent, cancellationToken, inputAtOpen), cancellationToken);
                if (openedBy is not null)
                {
                    var opening = Stopwatch.StartNew();
                    do
                    {
                        lookup = await Task.Run(FindTile, CancellationToken.None);
                        var foreground = GetForegroundWindow();
                        if (lookup.Panel == foreground) openedPanel = foreground;
                        if (lookup.Tile is not null || cancellationToken.IsCancellationRequested || isCurrent?.Invoke() == false) break;
                        await Task.Delay(40);
                    }
                    while (opening.Elapsed < TimeSpan.FromMilliseconds(650));
                }
            }

            if (waitForPanel && lookup.Tile is null)
            {
                var wait = Stopwatch.StartNew();
                while (lookup.Tile is null && wait.Elapsed < TimeSpan.FromSeconds(6) && isCurrent?.Invoke() != false)
                {
                    await Task.Delay(250, cancellationToken);
                    lookup = await Task.Run(FindTile, cancellationToken);
                    if (openedBy is not null && lookup.Panel == GetForegroundWindow()) openedPanel = lookup.Panel;
                }
            }

            if (lookup.Tile is not { } tile)
                return Result((await ReadAsync()).Enabled, "Unavailable", lookup.Detail);

            // The power source, critical charge or toggle can change while Quick Settings opens.
            var ready = await ReadAsync();
            if (ready.Enabled == enabled && ready.Source == source) return Result(ready.Enabled, "Already applied");
            if (ready.Enabled != expected || ready.Source != source ||
                (!enabled && ready.Source == PowerSource.Battery && ready.BatteryPercent < 20))
                return Result(ready.Enabled, "Deferred", "Windows power conditions changed before execution.");

            var intervention = await Task.Run(() =>
            {
                if (tile.TryGetCurrentPattern(TogglePattern.Pattern, out var toggleObject) && toggleObject is TogglePattern toggle)
                {
                    var state = toggle.Current.ToggleState;
                    if (state == ToggleState.Indeterminate || (state == ToggleState.On) != expected)
                        return "The tile's state disagrees with the independent Windows power status.";
                    cancellationToken.ThrowIfCancellationRequested();
                    if (isCurrent?.Invoke() == false) return "The foreground application changed.";
                    toggle.Toggle();
                    return null;
                }
                if (tile.TryGetCurrentPattern(InvokePattern.Pattern, out var invokeObject) && invokeObject is InvokePattern invoke)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (isCurrent?.Invoke() == false) return "The foreground application changed.";
                    invoke.Invoke();
                    return null;
                }
                return "The tile exposes neither TogglePattern nor InvokePattern.";
            }, cancellationToken);

            if (intervention is not null)
                return Result((await ReadAsync()).Enabled, "Unavailable", intervention);

            // Once dispatched, observe the result even if the caller cancels. The caller needs it for restoration.
            var verification = Stopwatch.StartNew();
            var observed = await ReadAsync();
            while (observed.Source == source && observed.Enabled != enabled &&
                   !cancellationToken.IsCancellationRequested && isCurrent?.Invoke() != false &&
                   verification.Elapsed < TimeSpan.FromSeconds(2))
            {
                await Task.Delay(50);
                observed = await ReadAsync();
            }
            return observed.Source == source && observed.Enabled == enabled
                ? Result(observed.Enabled, "Applied and verified")
                : Result(observed.Enabled, "Unverified", "Windows did not confirm the requested state on the same power source.");
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or ElementNotEnabledException or COMException or
                                   UnauthorizedAccessException or InvalidOperationException)
        {
            var detail = ex is UnauthorizedAccessException || ex.HResult == unchecked((int)0x80070005)
                ? "Access denied by Windows Quick Settings."
                : $"UI Automation error 0x{ex.HResult:X8}: {ex.Message}";
            return Result((await ReadAsync()).Enabled, "Unavailable", detail);
        }
        finally
        {
            try
            {
                if (openedBy is { } button && openedPanel != IntPtr.Zero && inputAtOpen is uint unchanged)
                    await Task.Run(() => CloseOpenedPanel(button, openedPanel, unchanged));
            }
            finally { _operation.Release(); }
        }

        EnergySaverShellResult Result(bool? actual, string status, string? detail = null) =>
            new(started, enabled, initial?.Enabled, actual, Provider, status, elapsed.Elapsed.TotalMilliseconds, 0, detail);
    }

    private static (AutomationElement? Tile, string Detail, IntPtr Panel) FindTile()
    {
        if (!SupportsQuickSettings())
            return (null, "This provider requires an interactive Windows 11 24H2 or later session.", IntPtr.Zero);
        using var client = Process.GetCurrentProcess();
        var tileId = new PropertyCondition(AutomationElement.AutomationIdProperty, TileId);
        AutomationElement? match = null;
        IntPtr matchingPanel = IntPtr.Zero;
        IntPtr visiblePanel = IntPtr.Zero;
        foreach (var handle in FindPanelWindows())
        {
            try
            {
                GetWindowThreadProcessId(handle, out var processId);
                if (!IsWindowsShell((int)processId, client.SessionId))
                    continue;
                if (visiblePanel == IntPtr.Zero || handle == GetForegroundWindow()) visiblePanel = handle;
                foreach (var host in FindInputSites(handle).Append(handle))
                {
                    var site = AutomationElement.FromHandle(host);
                    var foundInHost = false;
                    foreach (AutomationElement tile in site.FindAll(TreeScope.Descendants, tileId))
                    {
                        if (!tile.Current.IsEnabled || tile.Current.IsOffscreen)
                            continue;
                        if (match is not null && !Automation.Compare(match, tile))
                            return (null, "More than one actionable Energy Saver tile was found.", IntPtr.Zero);
                        match = tile;
                        matchingPanel = handle;
                        foundInHost = true;
                    }
                    if (foundInHost) break;
                }
            }
            catch (ElementNotAvailableException)
            {
                // Explorer may have closed or replaced the window while it was being read.
            }
        }
        return (match, visiblePanel != IntPtr.Zero
            ? "The visible shell window did not expose an enabled, visible Energy Saver tile."
            : "Windows did not expose an accessible Quick Settings panel.", match is not null ? matchingPanel : visiblePanel);
    }

    private static bool SupportsQuickSettings() => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) &&
        Environment.UserInteractive;

    private static AutomationElement? TryOpenControlCenter(Func<bool>? isCurrent, CancellationToken token, uint? lastInput)
    {
        var tray = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null);
        if (tray == IntPtr.Zero) return null;
        GetWindowThreadProcessId(tray, out var processId);
        if (!IsExplorer((int)processId)) return null;
        var condition = new PropertyCondition(AutomationElement.AutomationIdProperty, TrayButtonId);
        foreach (var handle in FindInputSites(tray).Prepend(tray))
        {
            var root = AutomationElement.FromHandle(handle);
            var button = root.FindFirst(TreeScope.Descendants, condition);
            if (button is null || !button.Current.IsEnabled || button.Current.IsOffscreen) continue;
            token.ThrowIfCancellationRequested();
            if (isCurrent?.Invoke() == false || FindPanelWindows().Count > 0 || ReadLastInput() != lastInput) return null;
            if (button.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var expansion) &&
                expansion is ExpandCollapsePattern expander && expander.Current.ExpandCollapseState == ExpandCollapseState.Collapsed)
            {
                expander.Expand();
                return button;
            }
            if (button.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle) && toggle is TogglePattern switcher &&
                switcher.Current.ToggleState == ToggleState.Off)
            {
                switcher.Toggle();
                return button;
            }
            if (button.TryGetCurrentPattern(InvokePattern.Pattern, out var invocation) && invocation is InvokePattern invoker)
            {
                invoker.Invoke();
                return button;
            }
        }
        return null;
    }

    private static void CloseOpenedPanel(AutomationElement button, IntPtr handle, uint lastInput)
    {
        if (GetForegroundWindow() != handle || !IsWindowVisible(handle) || ReadLastInput() != lastInput) return;
        try
        {
            if (button.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var expansion) &&
                expansion is ExpandCollapsePattern expander && expander.Current.ExpandCollapseState == ExpandCollapseState.Expanded)
                expander.Collapse();
            else if (button.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle) && toggle is TogglePattern switcher &&
                     switcher.Current.ToggleState == ToggleState.On)
                switcher.Toggle();
            else if (AutomationElement.FromHandle(handle).TryGetCurrentPattern(WindowPattern.Pattern, out var window) &&
                     window is WindowPattern panel)
                panel.Close();
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or ElementNotEnabledException or COMException or
                                   UnauthorizedAccessException or InvalidOperationException)
        {
            Debug.WriteLine(ex);
        }
    }

    private static uint? ReadLastInput()
    {
        var value = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        return GetLastInputInfo(ref value) ? value.Tick : null;
    }

    private static List<IntPtr> FindInputSites(IntPtr panel)
    {
        // The top-level ControlCenterWindow has an empty UIA subtree on 25H2.
        // The actual tiles are exposed by its XAML input-site window.
        var sites = new List<IntPtr>();
        var className = new StringBuilder(96);
        EnumChildWindows(panel, (handle, _) =>
        {
            if (GetClassName(handle, className, className.Capacity) > 0 &&
                className.ToString() == "Windows.UI.Input.InputSite.WindowClass")
                sites.Add(handle);
            return true;
        }, IntPtr.Zero);
        return sites;
    }

    private static HashSet<IntPtr> FindPanelWindows()
    {
        var handles = new HashSet<IntPtr>();
        var className = new StringBuilder(64);
        var foreground = GetForegroundWindow();
        if (foreground != IntPtr.Zero && GetClassName(foreground, className, className.Capacity) > 0 &&
            className.ToString() == "ControlCenterWindow")
            handles.Add(foreground);

        var handle = IntPtr.Zero;
        while ((handle = FindWindowEx(IntPtr.Zero, handle, "ControlCenterWindow", null)) != IntPtr.Zero)
        {
            if (IsWindowVisible(handle))
                handles.Add(handle);
        }
        return handles;
    }

    private static bool IsWindowsShell(int processId, int sessionId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            var modulePath = process.MainModule?.FileName;
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            return process.SessionId == sessionId && modulePath is not null &&
                (modulePath.Equals(Path.Combine(windows, "System32", "ShellHost.exe"), StringComparison.OrdinalIgnoreCase) ||
                 modulePath.Equals(Path.Combine(windows, "SystemApps", "ShellExperienceHost_cw5n1h2txyewy",
                     "ShellExperienceHost.exe"), StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    private static bool IsExplorer(int processId)
    {
        try
        {
            using var shell = Process.GetProcessById(processId);
            using var client = Process.GetCurrentProcess();
            return shell.SessionId == client.SessionId &&
                string.Equals(shell.MainModule?.FileName,
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                    StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Tick;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInputInfo input);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder className, int capacity);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string className, string? title);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    private delegate bool EnumWindowCallback(IntPtr window, IntPtr state);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(IntPtr parent, EnumWindowCallback callback, IntPtr state);
}
