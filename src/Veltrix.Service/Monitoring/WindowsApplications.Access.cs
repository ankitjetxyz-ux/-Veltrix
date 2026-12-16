namespace Veltrix.Service.Monitoring;

using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;

public sealed partial class WindowsApplications
{
    internal static Point GetAccessPromptAnchor(nint window)
    {
        var monitor = MonitorFromWindow(window, 2); // MONITOR_DEFAULTTONEAREST
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !GetMonitorInfo(monitor, ref info)) return Point.Empty;
        var work = info.Work;
        return new Point(work.Left + (work.Right - work.Left) / 2, work.Top + (work.Bottom - work.Top) / 2);
    }

    internal static ApplicationProcess AccessProcess(Foreground target) => new(target.ProcessId, target.ProcessStart);

    internal static bool IsAccessProcessRunning(ApplicationProcess instance)
    {
        if (!instance.IsKnown) return false;
        try
        {
            using var process = Process.GetProcessById((int)instance.Id);
            return !process.HasExited && process.StartTime.ToFileTimeUtc() == instance.Started;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return false; }
    }

    internal IEnumerable<Foreground> AccessWindows(string appId)
    {
        var windows = new List<Foreground>();
        EnumWindows((window, _) =>
        {
            if (ResolveApplicationWindow(window) is { } target && target.App.Id == appId) windows.Add(target);
            return true;
        }, 0);
        return windows;
    }

    internal bool IsSameAccessWindow(Foreground target) =>
        Resolve(target.Window, includeMinimized: true) is { } actual && actual.App.Id == target.App.Id &&
        AccessProcess(actual) == AccessProcess(target);

    internal bool MinimizeForAccess(Foreground target)
    {
        var window = AccessWindow(target);
        return window != 0 && (IsIconic(window) || ShowWindowAsync(window, 6)); // SW_MINIMIZE
    }

    internal void RestoreAfterAccess(Foreground target)
    {
        var window = AccessWindow(target);
        if (window == 0) return;
        _ = ShowWindowAsync(window, 9); // SW_RESTORE
        _ = SetForegroundWindow(window);
    }

    private nint AccessWindow(Foreground target)
    {
        if (!IsSameAccessWindow(target)) return 0;
        var owner = GetAncestor(target.Window, 3); // GA_ROOTOWNER
        return owner != 0 && owner != target.Window &&
            Resolve(owner, includeMinimized: true)?.App.Id == target.App.Id ? owner : target.Window;
    }

    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);
}
