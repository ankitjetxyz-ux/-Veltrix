namespace Veltrix.UI.Services;

using System.Diagnostics;
using Veltrix.Core.Models;

public sealed record AgentProcessIdentity(int Id, DateTime StartedUtc);

internal static class AgentLauncher
{
    private const string ExecutableName = "Veltrix.Service.exe";

    internal static bool IsRunning()
    {
        try
        {
            if (!Mutex.TryOpenExisting(AgentProtocol.InstanceMutexName, out var mutex)) return false;
            mutex.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException) { return true; }
    }

    internal static AgentProcessIdentity? Identify(int processId)
    {
        try
        {
            using var current = Process.GetCurrentProcess();
            using var agent = Process.GetProcessById(processId);
            if (agent.SessionId != current.SessionId || agent.HasExited ||
                !string.Equals(agent.ProcessName, Path.GetFileNameWithoutExtension(ExecutableName), StringComparison.OrdinalIgnoreCase))
                return null;
            return new(agent.Id, agent.StartTime.ToUniversalTime());
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    internal static async Task StopConfirmedAgentAsync(AgentProcessIdentity identity)
    {
        if (Identify(identity.Id) != identity) return;
        using var agent = Process.GetProcessById(identity.Id);
        if (agent.StartTime.ToUniversalTime() != identity.StartedUtc || agent.HasExited) return;
        agent.Kill();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        await agent.WaitForExitAsync(deadline.Token);
    }

    internal static bool HasRecentStartupError(DateTime startedUtc)
    {
        try { return File.GetLastWriteTimeUtc(AgentProtocol.StartupErrorPath) >= startedUtc; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static string? FindExecutable()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        var executable = Path.Combine(directory.FullName, ExecutableName);
        if (!File.Exists(executable) && directory is { Name: "UI", Parent: { } deployment })
            executable = Path.Combine(deployment.FullName, "Agent", ExecutableName);
        if (!File.Exists(executable) && directory.Parent is { Name: "Veltrix.UI", Parent: { } output })
            executable = Path.Combine(output.FullName, "Veltrix.Service", directory.Name, ExecutableName);
        if (!File.Exists(executable))
        {
            for (var root = directory.Parent; root is not null; root = root.Parent)
            {
                if (!File.Exists(Path.Combine(root.FullName, "Veltrix.sln"))) continue;
#if DEBUG
                const string configuration = "Debug";
#else
                const string configuration = "Release";
#endif
                executable = Path.Combine(root.FullName, "src", "Veltrix.Service", "bin", configuration,
                    "net10.0-windows10.0.19041.0", "win-x64", ExecutableName);
                break;
            }
        }
        return File.Exists(executable) ? executable : null;
    }

    internal static Process? Start()
    {
        var executable = FindExecutable();
        return executable is null ? null : Start(executable);
    }

    internal static Process? Start(string executable)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.ArgumentList.Add("--background");
        start.ArgumentList.Add("true");
        return Process.Start(start);
    }
}
