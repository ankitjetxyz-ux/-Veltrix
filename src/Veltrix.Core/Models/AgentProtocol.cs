namespace Veltrix.Core.Models;

public static class AgentProtocol
{
    public const int CurrentVersion = 17;
    public const int ConfigurationSchema = 1;
    public const string DefaultPipeName = "VeltrixIpc";

    public static string SessionPipeName(string? prefix = null)
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        return $"{prefix ?? DefaultPipeName}.{process.SessionId}";
    }

    // Shared with Adaptive Computing so an upgrade cannot run two agents in one session.
    public static string InstanceMutexName => $@"Local\AdaptiveComputing.Agent.{Environment.UserName}";

    public static string StartupErrorPath => Path.Combine(ProductData.DirectoryPath, "agent-startup-error.log");
}

public sealed record AgentHealth(int Protocol, int ConfigurationSchema, int ProcessId, int SessionId,
    bool Ready, bool SafeMode, string? ConfigurationError);
