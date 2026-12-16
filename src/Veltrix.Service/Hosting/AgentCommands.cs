namespace Veltrix.Service.Hosting;

using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using Veltrix.Core.Models;
using Veltrix.Service.Ipc;
using Microsoft.Win32.SafeHandles;

internal static class AgentCommands
{
    private const int Incompatible = 3;
    private const int Unavailable = 4;
    private const int Failed = 5;

    internal static async Task<int> RunAsync(string command)
    {
        if (command == "deployment-info")
        {
            Console.WriteLine(JsonSerializer.Serialize(new { Product = "Veltrix", Protocol = AgentProtocol.CurrentVersion, AgentProtocol.ConfigurationSchema }));
            return 0;
        }
        try
        {
            var prefix = Environment.GetEnvironmentVariable("VELTRIX_IpcOptions__PipeName") ??
                Environment.GetEnvironmentVariable("ADAPTIVE_IpcOptions__PipeName") ?? AgentProtocol.DefaultPipeName;
            var endpoint = AgentProtocol.SessionPipeName(prefix);
            AgentHealth health;
            Process agent;
            try
            {
                var (reply, id) = await RequestAsync(endpoint + ".query", new("get_health"));
                health = Deserialize<AgentHealth>(reply);
                if (health.ProcessId != id || health.SessionId != CurrentSession())
                    throw new InvalidDataException("The readiness reply did not match the authenticated pipe server.");
                agent = OpenAgent(id);
            }
            catch (TimeoutException)
            {
                var (legacy, id) = await RequestAsync(prefix, new("get_status"));
                using var payload = JsonDocument.Parse(legacy.Data ?? throw new InvalidDataException(legacy.Error));
                if (!legacy.Success || !payload.RootElement.TryGetProperty("protocolVersion", out var version) || !version.TryGetInt32(out var protocol))
                    throw new InvalidDataException("The legacy pipe did not provide a protocol version.");
                endpoint = prefix;
                agent = OpenAgent(id);
                health = new(protocol, 0, id, agent.SessionId, true, false, null);
            }

            using (agent)
            {
                var executable = agent.MainModule?.FileName ?? throw new InvalidOperationException("Could not read the agent executable path.");
                var compatible = health.Protocol == AgentProtocol.CurrentVersion && health.ConfigurationSchema == AgentProtocol.ConfigurationSchema;
                if (command == "agent-stop")
                {
                    var request = endpoint != prefix ? new IpcRequest("stop_agent", ProtocolVersion: health.Protocol) :
                        new IpcRequest("update_utility", JsonSerializer.Serialize(new UtilityUpdate(Exit: true)));
                    var (reply, _) = await RequestAsync(endpoint, request, agent.Id);
                    if (!reply.Success) throw new InvalidOperationException(reply.Error ?? "The agent rejected the shutdown request.");
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    await agent.WaitForExitAsync(deadline.Token);
                    Console.WriteLine("Agent stopped.");
                    return 0;
                }
                if (command == "update-startup-path")
                {
                    if (!compatible || !health.Ready || health.SafeMode || !string.Equals(executable, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("The agent from this deployment must be ready before updating its existing sign-in shortcut.");
                    AgentStartup.RelinkExisting();
                    return 0;
                }
                if (command == "agent-report" && compatible)
                {
                    var (status, _) = await RequestAsync(endpoint + ".query", new("get_capabilities"), agent.Id);
                    Console.WriteLine(status.Data ?? status.Error ?? "Capability report unavailable.");
                    return status.Success ? 0 : Failed;
                }
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    health.Protocol, health.ConfigurationSchema, health.ProcessId, health.SessionId, health.Ready,
                    health.SafeMode, health.ConfigurationError, Executable = executable
                }));
                return !compatible ? Incompatible : health.Ready ? 0 : Unavailable;
            }
        }
        catch (TimeoutException)
        {
            if (command == "agent-stop")
            {
                if (!Mutex.TryOpenExisting(AgentProtocol.InstanceMutexName, out var instance))
                {
                    Console.WriteLine("Agent is already stopped.");
                    return 0;
                }
                instance.Dispose();
            }
            Console.Error.WriteLine("No agent handshake was received in this Windows session.");
            return Unavailable;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
            ArgumentException or OperationCanceledException or JsonException or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine($"Agent IPC failed. {ex.Message}");
            return Failed;
        }
    }

    private static T Deserialize<T>(IpcResponse response) => response.Success && response.Data is { } data
        ? JsonSerializer.Deserialize<T>(data) ?? throw new InvalidDataException("The agent response is invalid.")
        : throw new InvalidDataException(response.Error ?? "The agent returned no data.");

    private static int CurrentSession()
    {
        using var current = Process.GetCurrentProcess();
        return current.SessionId;
    }

    private static Process OpenAgent(int processId)
    {
        var process = Process.GetProcessById(processId);
        if (process.SessionId == CurrentSession() && string.Equals(process.ProcessName, "Veltrix.Service", StringComparison.OrdinalIgnoreCase))
            return process;
        process.Dispose();
        throw new InvalidDataException("The pipe belongs to a different program or Windows session.");
    }

    private static async Task<(IpcResponse Reply, int ServerId)> RequestAsync(string endpoint, IpcRequest request, int? expectedId = null)
    {
        using var pipe = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(1000);
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var serverId) || serverId > int.MaxValue ||
            expectedId.HasValue && expectedId != (int)serverId)
            throw new InvalidDataException("Could not verify the agent pipe server.");
        using var server = OpenAgent((int)serverId);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(request.Type is "stop_agent" or "update_utility" ? 22 : 3));
        using var reader = new StreamReader(pipe);
        using var writer = new StreamWriter(pipe) { AutoFlush = true };
        var message = request with { ProtocolVersion = request.ProtocolVersion ?? AgentProtocol.CurrentVersion };
        await writer.WriteLineAsync(JsonSerializer.Serialize(message).AsMemory(), deadline.Token);
        var line = await reader.ReadLineAsync(deadline.Token);
        var reply = line is null ? null : JsonSerializer.Deserialize<IpcResponse>(line);
        return (reply ?? throw new InvalidDataException("The agent did not return a valid IPC response."), (int)serverId);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);
}
