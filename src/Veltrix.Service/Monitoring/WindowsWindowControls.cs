namespace Veltrix.Service.Monitoring;

using System.ComponentModel;
using System.Runtime.InteropServices;
using Veltrix.Core.Models;
using static Veltrix.Core.Models.SystemControlIds;

internal sealed class WindowsWindowControls(WindowsApplications applications) : IApplicationControlProvider
{
    private static readonly ControlOption[] Positions =
    [
        new("left", "Left half"), new("right", "Right half"), new("center", "Centered"), new("maximize", "Maximized")
    ];
    private IReadOnlyList<Monitor> _monitors = [];

    public bool Handles(string id) => id is WindowTopmost or WindowPlacement or WindowMonitor;

    internal void Refresh() => _monitors = Monitors();
    internal IReadOnlyList<HardwareDevice> Devices() => _monitors.Select(m => WindowsDisplayModes.Describe(m.Id,
        $"{m.Bounds.Right - m.Bounds.Left} × {m.Bounds.Bottom - m.Bounds.Top}")).ToArray();

    public IEnumerable<SystemControl> Describe(DiscoveredApplication? app, WindowsApplications.Foreground? foreground)
    {
        if (app is null || !applications.CanConfigure(app)) yield break;
        var availability = foreground is null ? ControlAvailability.Waiting : ControlAvailability.Available;
        yield return new(WindowTopmost, "Always on top", "Window and visibility", ControlKind.Toggle, ControlScope.Window,
            "Windows window manager", "Read the window's topmost style", availability);
        yield return new(WindowPlacement, "Window layout", "Window and visibility", ControlKind.Choice, ControlScope.Window,
            "Windows window manager", "Read window bounds or maximized state", availability, Options: Positions);
        if (_monitors.Count > 1)
            yield return new(WindowMonitor, "Preferred monitor", "Window and visibility", ControlKind.Choice, ControlScope.Window,
                "Windows window manager", "Read the window's monitor", availability,
                Options: _monitors.Select((m, index) => new ControlOption(m.Id, $"Display {index + 1} · {m.Id}")).ToArray());
    }

    public ControlReading? Read(string id, WindowsApplications.Foreground target, PowerSource source)
    {
        if (!Owns(target) || !GetWindowRect(target.Window, out var rect)) return null;
        var window = target.Window;
        var monitor = ReadMonitor(MonitorFromWindow(window, 2));
        var maximum = IsZoomed(window);
        var value = id switch
        {
            WindowTopmost => (GetWindowLongPtr(window, -20).ToInt64() & 8) != 0 ? "true" : "false",
            WindowMonitor => monitor?.Id,
            _ => maximum ? "maximize" : monitor is null ? null : Positions.Where(p => p.Value != "maximize")
                .FirstOrDefault(p => Near(rect, Calculate(p.Value, rect, monitor.Work)))?.Value
        };
        return new(value, $"{window:X}/{target.ProcessStart}", new Placement(rect, maximum, monitor?.Id));
    }

    public void Write(string id, string value, ControlReading expected, WindowsApplications.Foreground target,
        PowerSource source, Func<bool> current)
    {
        var observed = Read(id, target, source);
        if (!current() || observed is null || observed != expected || observed.Native is not Placement placement) return;
        var handle = target.Window;
        if (id == WindowTopmost)
        {
            if (!SetWindowPos(handle, value == "true" ? -1 : -2, 0, 0, 0, 0, 0x0013)) ThrowWindowError();
            return;
        }
        if (id == WindowPlacement && value == "maximize")
        {
            ShowWindowAsync(handle, 3);
            return;
        }
        if (placement.Maximized) ShowWindow(handle, 9);
        var monitor = id == WindowMonitor
            ? _monitors.FirstOrDefault(m => m.Id == value)
            : ReadMonitor(MonitorFromWindow(handle, 2));
        if (monitor is null) throw new InvalidOperationException("The selected monitor is no longer available.");
        var bounds = Calculate(id == WindowMonitor ? "center" : value, placement.Rectangle, monitor.Work);
        if (current() && !SetWindowPos(handle, 0, bounds.Left, bounds.Top, bounds.Right - bounds.Left,
            bounds.Bottom - bounds.Top, 0x0014)) ThrowWindowError();
    }

    internal void Restore(string id, ControlReading original, ControlReading expected,
        WindowsApplications.Foreground target, PowerSource source, Func<bool> current)
    {
        if (id == WindowTopmost && original.Value is { } topmost)
        {
            Write(id, topmost, expected, target, source, current);
            return;
        }

        var observed = Read(id, target, source);
        if (observed != expected || original.Native is not Placement previous || !current()) return;
        var handle = target.Window;
        if (previous.Maximized) { ShowWindowAsync(handle, 3); return; }
        if (MonitorFromRect(previous.Rectangle, 0) == 0) return;
        if (IsZoomed(handle)) ShowWindow(handle, 9);
        var bounds = previous.Rectangle;
        if (!SetWindowPos(handle, 0, bounds.Left, bounds.Top, bounds.Right - bounds.Left,
            bounds.Bottom - bounds.Top, 0x0014)) ThrowWindowError();
    }

    private bool Owns(WindowsApplications.Foreground target)
    {
        if (!IsWindow(target.Window) || IsIconic(target.Window)) return false;
        GetWindowThreadProcessId(target.Window, out var pid);
        // The system owns ApplicationFrameHost windows. Only change windows belonging to the chosen process.
        return pid == target.ProcessId && applications.MatchesProcess(target, pid);
    }

    private static void ThrowWindowError() => throw new Win32Exception(Marshal.GetLastWin32Error());
    private static bool Near(Rect left, Rect right) => Math.Abs(left.Left - right.Left) <= 2 &&
        Math.Abs(left.Top - right.Top) <= 2 && Math.Abs(left.Right - right.Right) <= 2 && Math.Abs(left.Bottom - right.Bottom) <= 2;

    private static Rect Calculate(string layout, Rect actual, Rect work)
    {
        var width = work.Right - work.Left;
        var height = work.Bottom - work.Top;
        if (layout == "left") return work with { Right = work.Left + width / 2 };
        if (layout == "right") return work with { Left = work.Left + width / 2 };
        var windowWidth = Math.Min(width, actual.Right - actual.Left);
        var windowHeight = Math.Min(height, actual.Bottom - actual.Top);
        var x = work.Left + (width - windowWidth) / 2;
        var y = work.Top + (height - windowHeight) / 2;
        return new(x, y, x + windowWidth, y + windowHeight);
    }

    private static IReadOnlyList<Monitor> Monitors()
    {
        var monitors = new List<Monitor>();
        EnumDisplayMonitors(0, 0, (handle, _, _, _) =>
        {
            if (ReadMonitor(handle) is { } monitor) monitors.Add(monitor);
            return true;
        }, 0);
        return monitors;
    }

    private static Monitor? ReadMonitor(nint handle)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return handle != 0 && GetMonitorInfo(handle, ref info) ? new(info.Device, info.Bounds, info.Work) : null;
    }

    private sealed record Placement(Rect Rectangle, bool Maximized, string? Monitor);
    private sealed record Monitor(string Id, Rect Bounds, Rect Work);
    [StructLayout(LayoutKind.Sequential)] private record struct Rect(int Left, int Top, int Right, int Bottom);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Bounds;
        public Rect Work;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    private delegate bool MonitorCallback(nint monitor, nint dc, nint rectangle, nint data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, int options);
    [DllImport("user32.dll")] private static extern nint MonitorFromRect(in Rect rectangle, int options);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rectangle);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}

