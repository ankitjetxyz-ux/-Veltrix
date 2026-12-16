namespace Veltrix.UI.Views;

using System.Runtime.InteropServices;
using Windows.Graphics;

internal sealed class CompactWindowChrome : IDisposable
{
    private const uint GetMinMaxInfo = 0x0024;
    private const uint Destroy = 0x0082;
    private const uint EnterSizeMove = 0x0231;
    private const uint ExitSizeMove = 0x0232;
    private const uint HotkeyMessage = 0x0312;
    private const uint NoZOrderOrActivation = 0x0014;
    private readonly IntPtr _window;
    private readonly WindowSubclass _callback;
    private bool _attached;

    public CompactWindowChrome(IntPtr window)
    {
        _window = window;
        _callback = ProcessMessage;
        _attached = SetWindowSubclass(window, _callback, 1, 0);
    }

    public bool Enabled { get; set; }
    public bool IsMovingOrSizing { get; private set; }
    public int MinimumWidth { get; set; }
    public int MinimumHeight { get; set; }
    public bool IsAttached => _attached;
    public event Action<int>? HotkeyPressed;

    public bool MoveAndResize(int x, int y, int width, int height) =>
        SetWindowPos(_window, IntPtr.Zero, x, y, width, height, flags: NoZOrderOrActivation);

    public static bool TryGetCursorPosition(out PointInt32 position)
    {
        var found = GetCursorPos(out var point);
        position = new PointInt32(point.X, point.Y);
        return found;
    }

    public bool TryClientToScreen(int x, int y, out PointInt32 position)
    {
        var point = new NativePoint { X = x, Y = y };
        var converted = ClientToScreen(_window, ref point);
        position = new PointInt32(point.X, point.Y);
        return converted;
    }

    private IntPtr ProcessMessage(IntPtr window, uint message, nuint wParam, IntPtr lParam, nuint id, nuint data)
    {
        if (message == Destroy) Dispose();
        if (message == EnterSizeMove) IsMovingOrSizing = true;
        if (message == ExitSizeMove) IsMovingOrSizing = false;
        if (message == HotkeyMessage && HotkeyPressed is { } handler)
        {
            handler((int)wParam);
            return IntPtr.Zero;
        }
        var result = DefSubclassProc(window, message, wParam, lParam);
        if (!Enabled) return result;

        if (message == GetMinMaxInfo && lParam != IntPtr.Zero)
        {
            var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
            var scale = GetDpiForWindow(window) / 96d;
            info.MinimumTrackingSize.X = (int)Math.Round(MinimumWidth * scale);
            info.MinimumTrackingSize.Y = (int)Math.Round(MinimumHeight * scale);
            Marshal.StructureToPtr(info, lParam, fDeleteOld: false);
        }
        return result;
    }

    public void SetRoundedCorners(bool compact)
    {
        var preference = compact ? 3 : 2;
        _ = DwmSetWindowAttribute(_window, 33, in preference, sizeof(int));
    }

    public void Dispose()
    {
        if (!_attached) return;
        RemoveWindowSubclass(_window, _callback, 1);
        _attached = false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved, MaximizedSize, MaximizedPosition, MinimumTrackingSize, MaximumTrackingSize;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr WindowSubclass(IntPtr window, uint message, nuint wParam, IntPtr lParam, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(IntPtr window, WindowSubclass callback, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(IntPtr window, WindowSubclass callback, nuint id);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr window, uint message, nuint wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr window, ref NativePoint point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter,
        int x, int y, int width, int height, uint flags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, in int value, int size);
}
