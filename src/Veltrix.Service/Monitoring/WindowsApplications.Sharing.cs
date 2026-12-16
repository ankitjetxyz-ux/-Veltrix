namespace Veltrix.Service.Monitoring;

using System.Drawing;
using System.Runtime.InteropServices;
using Veltrix.Core.Models;

public sealed partial class WindowsApplications
{
    internal static readonly DiscoveredApplication Sharing = new("windows:sharing", "Window Sharing", Kind: "sharing");
    internal sealed record TiledEnvironment(nint Monitor, IReadOnlyList<DiscoveredApplication> Windows);

    internal TiledEnvironment? DetectSharing(Foreground? foreground)
    {
        if (foreground is null || foreground.App.Id == Desktop.Id || IsZoomed(foreground.Window)) return null;
        var dpiContext = SetThreadDpiAwarenessContext(new nint(-4)); // Per-monitor aware v2.
        try { return ReadSharingLayout(foreground); }
        finally { if (dpiContext != 0) _ = SetThreadDpiAwarenessContext(dpiContext); }
    }

    private TiledEnvironment? ReadSharingLayout(Foreground foreground)
    {
        var monitor = MonitorFromWindow(foreground.Window, 0);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !GetMonitorInfo(monitor, ref info)) return null;
        var candidates = new List<WindowSharingLayout.Window>();
        EnumWindows((window, _) =>
        {
            if (!IsPresentable(window) || MonitorFromWindow(window, 0) != monitor ||
                GetWindow(window, 4) != 0 || ((long)GetWindowLongPtr(window, -20) & 0x08000080) != 0 ||
                window == GetShellWindow() || IsTransientWindow(window)) return true;
            if (DwmGetWindowAttribute(window, 9, out ScreenRect bounds, Marshal.SizeOf<ScreenRect>()) != 0 &&
                !GetWindowRect(window, out bounds)) return true;
            if (bounds.Right <= bounds.Left || bounds.Bottom <= bounds.Top) return true;
            candidates.Add(new(window, bounds.Rectangle));
            return candidates.Count < 32;
        }, 0);
        var selected = WindowSharingLayout.Select(info.Work.Rectangle, foreground.Window, candidates);
        if (selected.Count == 0) return null;
        var participants = selected.Select(window => window.Handle == foreground.Window ? foreground : Resolve(window.Handle))
            .Where(app => app is not null && CanConfigure(app.App)).Select(app => app!.App).ToArray();
        return participants.Length == selected.Count ? new(monitor, participants) : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenRect
    {
        public int Left, Top, Right, Bottom;
        public readonly Rectangle Rectangle => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public ScreenRect Monitor, Work; public int Flags; }
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint window);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint value);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out ScreenRect rect);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out ScreenRect value, int size);
}
