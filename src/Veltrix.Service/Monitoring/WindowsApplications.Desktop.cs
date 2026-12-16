namespace Veltrix.Service.Monitoring;

using System.Runtime.InteropServices;
using System.Text;
using Veltrix.Core.Models;

public sealed partial class WindowsApplications
{
    internal static readonly DiscoveredApplication Desktop = new("windows:desktop", "Windows Desktop", Kind: "desktop");

    private static readonly HashSet<string> TransientProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Veltrix.UI", "AdaptiveComputing.UI", "CredentialUIBroker", "BioEnrollmentHost", "AccountsControlHost", "Consent",
        "LogonUI", "LockApp", "StartMenuExperienceHost",
        "SearchHost", "SearchApp", "TextInputHost"
    };

    internal Foreground? ResolveDesktop(nint window, Foreground? previous)
    {
        var shell = GetShellWindow();
        if (shell == 0) return null;
        GetWindowThreadProcessId(shell, out var shellProcess);
        var windowClass = WindowClass(window);
        GetWindowThreadProcessId(window, out var foregroundProcess);
        var shellOwned = foregroundProcess != 0 && foregroundProcess == shellProcess;
        if (window == shell || window == GetDesktopWindow() || shellOwned && windowClass is "Progman" or "WorkerW")
            return new(Desktop, shell, shellProcess, 0);

        // Show Desktop can leave focus on the taskbar or briefly report no foreground HWND.
        // Keep focus on the previous environment while its window is still visible.
        var taskbar = shellOwned && windowClass is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
        if ((!taskbar && window != 0) || previous?.App.Id == Desktop.Id ||
            previous is not null && IsPresentable(previous.Window) || !IsPresentable(shell)) return null;

        bool visibleApplication = false;
        EnumWindows((candidate, _) =>
        {
            const int ExtendedStyle = -20;
            const long ToolWindow = 0x80;
            if (!IsPresentable(candidate) || GetWindow(candidate, 4) != 0 ||
                ((long)GetWindowLongPtr(candidate, ExtendedStyle) & ToolWindow) != 0 || Resolve(candidate) is null)
                return true;
            visibleApplication = true;
            return false;
        }, 0);
        return visibleApplication ? null : new(Desktop, shell, shellProcess, 0);
    }

    internal bool KeepsEnvironment(nint window, Foreground? previous) =>
        (window == 0 || IsTransientWindow(window) ||
            previous is not null && GetWindow(window, 4) != 0 &&
            ((long)GetWindowLongPtr(window, -20) & 0x40000) == 0) &&
        (previous is null || previous.App.Id == Desktop.Id || IsPresentable(previous.Window));

    internal static bool IsPresentable(nint window)
    {
        const int Cloaked = 14;
        return window != 0 && IsWindowVisible(window) && !IsIconic(window) &&
            (DwmGetWindowAttribute(window, Cloaked, out int flags, sizeof(int)) != 0 || flags == 0);
    }

    private static string WindowClass(nint window)
    {
        if (window == 0) return "";
        var name = new StringBuilder(96);
        GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    [DllImport("user32.dll")] private static extern nint GetDesktopWindow();
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
}
