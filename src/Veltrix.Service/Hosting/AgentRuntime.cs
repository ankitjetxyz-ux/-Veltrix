namespace Veltrix.Service.Hosting;

public sealed class AgentRuntime(bool safeMode)
{
    public bool SafeMode { get; } = safeMode;
    public string? ConfigurationError { get; internal set; }
}
