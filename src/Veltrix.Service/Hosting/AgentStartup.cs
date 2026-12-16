namespace Veltrix.Service.Hosting;

using System.Runtime.InteropServices;
using Veltrix.Core.Models;

internal static class AgentStartup
{
    private static string ShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Veltrix Agent.lnk");
    private static string Executable => Path.Combine(AppContext.BaseDirectory, "Veltrix.Service.exe");

    internal static void WriteStartupError(Exception error)
    {
        LocalDiagnosticLog.Write("agent-startup-error.log", "Agent startup", error);
    }

    internal static void RelinkExisting()
    {
        if (!File.Exists(ShortcutPath)) return;
        var target = UseShortcut(link => string.Equals(Path.GetFileName((string)link.TargetPath),
            Path.GetFileName(Executable), StringComparison.OrdinalIgnoreCase));
        if (target && !IsEnabled()) SetEnabled(true);
    }

    internal static bool IsEnabled() => File.Exists(ShortcutPath) &&
        UseShortcut(link => string.Equals((string)link.TargetPath, Executable, StringComparison.OrdinalIgnoreCase));

    internal static void SetEnabled(bool enabled)
    {
        if (!enabled)
        {
            File.Delete(ShortcutPath);
            return;
        }
        if (!File.Exists(Executable))
            throw new InvalidOperationException("Start the agent executable before enabling sign-in startup.");
        Directory.CreateDirectory(Path.GetDirectoryName(ShortcutPath)!);
        UseShortcut(link =>
        {
            link.TargetPath = Executable;
            link.Arguments = "--background true";
            link.WorkingDirectory = AppContext.BaseDirectory;
            link.WindowStyle = 7;
            link.Save();
            return true;
        });
    }

    private static bool UseShortcut(Func<dynamic, bool> operation)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("Windows could not access the sign-in startup folder.");
        dynamic shell = Activator.CreateInstance(shellType)!;
        try
        {
            dynamic link = shell.CreateShortcut(ShortcutPath);
            try { return operation(link); }
            finally { Marshal.FinalReleaseComObject(link); }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    [DllImport("kernel32.dll")]
    internal static extern bool FreeConsole();
}
