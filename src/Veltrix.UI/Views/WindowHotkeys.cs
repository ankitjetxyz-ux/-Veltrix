namespace Veltrix.UI.Views;

using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;

internal sealed record WindowHotkeySettings
{
    public bool Enabled { get; init; } = true;
    public string Toggle { get; init; } = "Ctrl+Alt+A";
    public string Dashboard { get; init; } = "Ctrl+Alt+D";
    public string Sidebar { get; init; } = "Ctrl+Alt+S";
}

internal sealed class WindowHotkeys(IntPtr window) : IDisposable
{
    public const int ToggleId = 71;
    public const int DashboardId = 72;
    public const int SidebarId = 73;
    private const uint Alt = 1;
    private const uint Ctrl = 2;
    private const uint Shift = 4;
    private const uint NoRepeat = 0x4000;
    private const int HotkeyAlreadyRegistered = 1409;
    private readonly HashSet<int> _active = [];
    private WindowHotkeySettings? _configured;
    public string Status { get; private set; } = "";

    public bool IsRegistered(int id) => _active.Contains(id);

    public string Apply(WindowHotkeySettings settings, bool retry = false)
    {
        if (!retry && _configured == settings) return Status;
        Dispose();
        _configured = settings;
        if (!settings.Enabled) return Status = "Global shortcuts are disabled.";

        List<string> errors = [];
        HashSet<(uint Modifiers, uint Key)> used = [];
        Register(ToggleId, "Show or hide", settings.Toggle);
        Register(DashboardId, "Dashboard", settings.Dashboard);
        Register(SidebarId, "Sidebar", settings.Sidebar);
        return Status = errors.Count > 0 ? string.Join(Environment.NewLine, errors)
            : _active.Count == 0 ? "No global shortcuts are assigned."
            : $"{_active.Count} global shortcut{(_active.Count == 1 ? "" : "s")} registered.";

        void Register(int id, string name, string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (text.Length > 32 || !TryParse(text, out var combination))
            {
                errors.Add($"{name}: use a shortcut such as Ctrl+Alt+A.");
                return;
            }
            if (!used.Add(combination))
            {
                errors.Add($"{name}: {text} is assigned to another action.");
                return;
            }
            if (!RegisterHotKey(window, id, combination.Modifiers | NoRepeat, combination.Key))
            {
                var code = Marshal.GetLastWin32Error();
                errors.Add(code == HotkeyAlreadyRegistered
                    ? $"{name}: {text} is already registered by Windows or another app."
                    : $"{name}: Windows rejected {text} (error {code}).");
                return;
            }
            _active.Add(id);
        }
    }

    private static bool TryParse(string value, out (uint Modifiers, uint Key) combination)
    {
        combination = default;
        var parts = value.ToUpperInvariant().Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length is < 3 or > 4) return false;

        uint modifiers = 0;
        foreach (var part in parts[..^1])
        {
            var flag = part switch { "ALT" => Alt, "CTRL" or "CONTROL" => Ctrl, "SHIFT" => Shift, _ => 0u };
            if (flag == 0 || (modifiers & flag) != 0) return false;
            modifiers |= flag;
        }
        if ((modifiers & (Alt | Ctrl)) == 0) return false;

        var last = parts[^1];
        uint key;
        if (last.Length == 1 && last[0] is (>= 'A' and <= 'Z') or (>= '0' and <= '9'))
            key = last[0];
        else if (last.StartsWith('F') && uint.TryParse(last.AsSpan(1), NumberStyles.None,
                     CultureInfo.InvariantCulture, out var function) && function is >= 1 and <= 11)
            key = 0x6f + function;
        else
            return false;

        combination = (modifiers, key);
        return true;
    }

    public void Dispose()
    {
        foreach (var id in _active)
            if (!UnregisterHotKey(window, id))
                System.Diagnostics.Debug.WriteLine(new Win32Exception(Marshal.GetLastWin32Error()));
        _active.Clear();
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
}
