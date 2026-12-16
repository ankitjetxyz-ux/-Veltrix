namespace Veltrix.UI.Services;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using Microsoft.Win32.SafeHandles;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;

/// <summary>
/// Named pipe IPC client for communicating with the background service.
/// </summary>
public sealed class IpcClient : IIpcClient, IDisposable
{
    private const PipeOptions AgentPipeOptions = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    private readonly ILogger<IpcClient> _logger;
    private readonly string _pipeName;
    private readonly SemaphoreSlim _lock = new(1, 1);
    public AgentProcessIdentity? CommandAgent { get; private set; }

    public event EventHandler<ServiceStatus>? StatusChanged;
    public event EventHandler<bool>? ConnectionChanged;

    public IpcClient(ILogger<IpcClient> logger, IConfiguration configuration)
    {
        _logger = logger;
        _pipeName = AgentProtocol.SessionPipeName(configuration["IpcOptions:PipeName"]);
    }

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        var reply = await SendQueryAsync(new("get_health"), cancellationToken);
        var health = ReadApplicationResponse<AgentHealth>(reply, "The agent did not complete its handshake.").Value;
        var valid = health is { Ready: true, Protocol: AgentProtocol.CurrentVersion, ConfigurationSchema: AgentProtocol.ConfigurationSchema };
        ConnectionChanged?.Invoke(this, valid);
        if (!valid) throw new IOException(reply.Error ?? "The agent protocol or readiness handshake did not match.");
    }

    private static AgentProcessIdentity VerifyServer(NamedPipeClientStream pipe)
    {
        if (GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var processId) && processId <= int.MaxValue &&
            AgentLauncher.Identify((int)processId) is { } identity) return identity;
        throw new IOException("Windows could not verify the agent in this user session.");
    }

    public async Task<ServiceStatus?> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var response = await SendQueryAsync(new("get_status"), cancellationToken);
        return ReadApplicationResponse<ServiceStatus>(response, "The agent did not return status.").Value;
    }

    public async Task<UserPreferences?> GetPreferencesAsync(CancellationToken cancellationToken = default)
    {
        var response = await SendQueryAsync(new("get_preferences"), cancellationToken);
        return ReadApplicationResponse<UserPreferences>(response, "The agent did not return preferences.").Value;
    }

    public async Task<bool> SetPreferencesAsync(UserPreferences preferences, CancellationToken cancellationToken = default)
    {
        var payload = JsonSerializer.Serialize(preferences, JsonOptions.Default);
        var response = await SendRequestAsync(new IpcRequest("set_preferences", payload), cancellationToken);
        return response.Success;
    }

    public async Task<(UserPreferences? Saved, string? Error)> UpdateSettingsAsync(UtilitySettingsUpdate settings)
    {
        var response = await SendRequestAsync(new("update_settings", JsonSerializer.Serialize(settings, JsonOptions.Default)), CancellationToken.None);
        return ReadApplicationResponse<UserPreferences>(response, "The agent did not confirm the settings update.");
    }

    public async Task<CapabilityResult> ApplyActionAsync(OptimizationAction action, CancellationToken cancellationToken = default)
    {
        var payload = JsonSerializer.Serialize(action, JsonOptions.Default);
        var response = await SendRequestAsync(new IpcRequest("apply_action", payload), cancellationToken);
        if (!response.Success || response.Data == null) return CapabilityResult.UnknownError;

        return Enum.TryParse<CapabilityResult>(response.Data, out var result) ? result : CapabilityResult.UnknownError;
    }

    public async Task<CapabilityResult> RestoreAsync(RestorePoint.SettingCategory category, CancellationToken cancellationToken = default)
    {
        var response = await SendRequestAsync(new IpcRequest("restore", category.ToString()), cancellationToken);
        if (!response.Success || response.Data == null) return CapabilityResult.UnknownError;

        return Enum.TryParse<CapabilityResult>(response.Data, out var result) ? result : CapabilityResult.UnknownError;
    }

    public async Task<IReadOnlyList<AuditEntry>> GetAuditAsync(DateTimeOffset? since = null, int limit = 100,
        CancellationToken cancellationToken = default, ActivityType? activityType = null)
    {
        var response = await SendQueryAsync(new("get_audit", since?.ToUniversalTime().ToString("O"), limit, activityType), cancellationToken);
        var (entries, error) = ReadApplicationResponse<List<AuditEntry>>(response, "The agent did not return activity history.");
        return entries ?? throw new InvalidOperationException(error);
    }

    public async Task<IReadOnlyList<TelemetrySnapshot>> GetTelemetryAsync(DateTimeOffset? since = null, int limit = 500, CancellationToken cancellationToken = default)
    {
        var response = await SendQueryAsync(new("get_telemetry", since?.ToUniversalTime().ToString("O"), limit), cancellationToken);
        var (entries, error) = ReadApplicationResponse<List<TelemetrySnapshot>>(response, "The agent did not return telemetry.");
        return entries ?? throw new InvalidOperationException(error);
    }

    public async Task<CapabilityReport?> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
    {
        var response = await SendQueryAsync(new("get_capabilities"), cancellationToken);
        if (!response.Success || response.Data == null) return null;

        return JsonSerializer.Deserialize<CapabilityReport>(response.Data, JsonOptions.Default);
    }

    public async Task<bool> SetAutomationAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        var response = await SendRequestAsync(new IpcRequest("set_automation", enabled.ToString().ToLower()), cancellationToken);
        return response.Success;
    }

    public async Task<bool> SetEnergySaverAsync(EnergySaverPreferenceUpdate update, CancellationToken cancellationToken = default)
    {
        var response = await SendRequestAsync(new IpcRequest("set_energy_saver",
            JsonSerializer.Serialize(update, JsonOptions.Default)), cancellationToken);
        return response.Success;
    }

    public async Task<(ApplicationCatalog? Catalog, string? Error)> GetApplicationsAsync(bool refresh = false)
    {
        IpcResponse response;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        try
        {
            using var pipe = new NamedPipeClientStream(".", _pipeName + ".catalog", PipeDirection.InOut, AgentPipeOptions);
            await pipe.ConnectAsync(3000, deadline.Token);
            _ = VerifyServer(pipe);
            using var reader = new StreamReader(pipe);
            using var writer = new StreamWriter(pipe) { AutoFlush = true };
            var request = JsonSerializer.Serialize(new IpcRequest("get_applications", refresh ? "true" : null), JsonOptions.Default);
            await writer.WriteLineAsync(request.AsMemory(), deadline.Token);
            var line = await reader.ReadLineAsync(deadline.Token);
            response = line is null ? new() { Error = "The agent closed the application catalog connection." } :
                JsonSerializer.Deserialize<IpcResponse>(line, JsonOptions.Default) ?? new();
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not read the application catalog from the agent");
            return (null, ex is TimeoutException
                ? "Could not connect to the application catalog. Start the agent from the same build as the dashboard."
                : ex is OperationCanceledException ? "The agent did not return the application list in time. Select Refresh to retry."
                : "Could not read the application list from the agent. Select Refresh to retry.");
        }
        var (catalog, error) = ReadApplicationResponse<ApplicationCatalog>(response, "The agent did not return an application list.");
        if (catalog is null || catalog is { Applications: not null, Capabilities: not null, Baseline: not null })
            return (catalog, error);
        _logger.LogWarning("The agent returned an incomplete application catalog");
        return (null, "The agent returned an incomplete application list. Refresh to try again.");
    }

    public async Task<(ApplicationProfileSave? Saved, string? Error)> SaveApplicationAsync(ApplicationProfileUpdate update)
    {
        var response = await SendRequestAsync(new("save_application", JsonSerializer.Serialize(update, JsonOptions.Default)),
            CancellationToken.None);
        return ReadApplicationResponse<ApplicationProfileSave>(response, "The agent did not confirm the save. Refresh before editing again.");
    }

    public Task<string?> AddApplicationAsync(string path) => UpdateApplicationsAsync("add_application", path);

    public Task<string?> SaveApplicationBaselineAsync(ApplicationBaseline baseline) =>
        UpdateApplicationsAsync("save_application_baseline", JsonSerializer.Serialize(baseline, JsonOptions.Default));

    public async Task<(EnergySaverOverrideResult? Result, string? Error)> ChangeEnergySaverOverrideAsync(bool? enabled)
    {
        var request = enabled is bool desired ? new IpcRequest("switch_energy_saver", desired.ToString()) :
            new IpcRequest("resume_energy_saver");
        var response = await SendRequestAsync(request, CancellationToken.None);
        return ReadApplicationResponse<EnergySaverOverrideResult>(response, "The agent did not confirm the Energy Saver change.");
    }

    public async Task<bool?> GetAgentStartupAsync()
    {
        var response = await SendQueryAsync(new("get_agent_startup"), CancellationToken.None);
        return response.Success && bool.TryParse(response.Data, out var enabled) ? enabled : null;
    }

    public Task<string?> SetAgentStartupAsync(bool enabled) => UpdateApplicationsAsync("set_agent_startup", enabled.ToString());

    public async Task<(IReadOnlyList<SystemControl>? Controls, string? Error)> GetApplicationControlsAsync(string applicationId,
        bool includeCurrent = false)
    {
        var command = includeCurrent ? "get_application_controls" : "get_application_control_schema";
        var response = await SendQueryAsync(new(command, applicationId), CancellationToken.None);
        return ReadApplicationResponse<IReadOnlyList<SystemControl>>(response, "The agent did not return the application's capabilities.");
    }

    private (T? Value, string? Error) ReadApplicationResponse<T>(IpcResponse response, string fallback) where T : class
    {
        if (response is not { Success: true, Data: not null }) return (null, response.Error ?? fallback);
        try
        {
            return JsonSerializer.Deserialize<T>(response.Data, JsonOptions.Default) is { } parsed
                ? (parsed, null) : (null, fallback);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            _logger.LogWarning(ex, "The agent returned invalid {ResponseType} data", typeof(T).Name);
            return (null, "The agent returned unreadable data. Restart the dashboard and agent from the same build.");
        }
    }

    public async IAsyncEnumerable<ApplicationLiveStatus> WatchApplicationAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var pipe = new NamedPipeClientStream(".", _pipeName + ".live", PipeDirection.In, AgentPipeOptions);
        await pipe.ConnectAsync(3000, cancellationToken);
        _ = VerifyServer(pipe);
        using var reader = new StreamReader(pipe);
        while (!cancellationToken.IsCancellationRequested)
        {
            using var heartbeat = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            heartbeat.CancelAfter(TimeSpan.FromSeconds(25));
            var line = await reader.ReadLineAsync(heartbeat.Token);
            if (line is null) yield break;
            if (JsonSerializer.Deserialize<ApplicationLiveStatus>(line, JsonOptions.Default) is not { } status ||
                status.AgentInstance == Guid.Empty || status.ProtocolVersion <= 0 || status.Utility is null)
                throw new InvalidDataException("The agent sent an invalid status handshake.");
            yield return status;
        }
    }

    public Task<string?> UpdateUtilityAsync(UtilityUpdate update) =>
        update is { Exit: true, Mode: null, Restoration: null }
            ? UpdateApplicationsAsync("stop_agent", "")
            : UpdateApplicationsAsync("update_utility", JsonSerializer.Serialize(update, JsonOptions.Default));

    public Task<string?> SendCompanionActionAsync(CompanionAction action) =>
        UpdateApplicationsAsync("companion_action", JsonSerializer.Serialize(action, JsonOptions.Default));

    public async Task<(ControlExecution? Result, string? Error)> SetSystemControlAsync(ManualSystemControl change)
    {
        var response = await SendRequestAsync(new("set_system_control", JsonSerializer.Serialize(change, JsonOptions.Default)), CancellationToken.None);
        return ReadApplicationResponse<ControlExecution>(response, "The agent did not report the result.");
    }

    public Task<string?> RefreshHardwareAsync() => UpdateApplicationsAsync("refresh_hardware", "");

    private async Task<string?> UpdateApplicationsAsync(string command, string payload)
    {
        var response = await SendRequestAsync(new(command, payload), CancellationToken.None);
        return response.Success ? null : response.Error ?? "The agent could not save the change.";
    }

    private async Task<IpcResponse> SendQueryAsync(IpcRequest request, CancellationToken cancellationToken)
    {
        using var pipe = new NamedPipeClientStream(".", _pipeName + ".query", PipeDirection.InOut, AgentPipeOptions);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(6));
        try
        {
            await pipe.ConnectAsync(1400, deadline.Token);
            _ = VerifyServer(pipe);
            using var reader = new StreamReader(pipe);
            using var writer = new StreamWriter(pipe) { AutoFlush = true };
            var payload = JsonSerializer.Serialize(request, JsonOptions.Default);
            await writer.WriteLineAsync(payload.AsMemory(), deadline.Token);
            return await reader.ReadLineAsync(deadline.Token) is { } line &&
                JsonSerializer.Deserialize<IpcResponse>(line, JsonOptions.Default) is { } reply
                ? reply : new() { Error = "The agent closed the read connection." };
        }
        catch (TimeoutException)
        {
            return new() { Error = "No responding agent was found in this Windows session." };
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
            ex is OperationCanceledException or IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Agent query {Query} failed", request.Type);
            return new() { Error = ex is OperationCanceledException ? "The agent did not return this reading in time. Try refreshing." : ex.Message };
        }
    }

    private async Task<IpcResponse> SendRequestAsync(IpcRequest request, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            CommandAgent = null;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(request.Type is "stop_agent" or "update_utility" or "refresh_hardware" or
                "switch_energy_saver" or "resume_energy_saver" ? 22 :
                request.Type == "set_system_control" ? 12 : 6));
            using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, AgentPipeOptions);
            await pipe.ConnectAsync(3000, deadline.Token);
            CommandAgent = VerifyServer(pipe);
            using var reader = new StreamReader(pipe);
            using var writer = new StreamWriter(pipe) { AutoFlush = true };
            var requestJson = JsonSerializer.Serialize(request, JsonOptions.Default);
            await writer.WriteLineAsync(requestJson.AsMemory(), deadline.Token);
            var responseLine = await reader.ReadLineAsync(deadline.Token);
            return responseLine is not null && JsonSerializer.Deserialize<IpcResponse>(responseLine, JsonOptions.Default) is { } reply
                ? reply : throw new IOException("The agent closed the command connection without a reply.");
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is
            IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogError(ex, "IPC request {RequestType} failed", request.Type);
            ConnectionChanged?.Invoke(this, false);
            return new IpcResponse { Success = false,
                Error = ex is OperationCanceledException or TimeoutException ? "The agent did not answer in time." : ex.Message };
        }
        finally
        {
            _lock.Release();
        }
    }

    public void Dispose() => _lock.Dispose();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);

    private record IpcRequest(string Type, string? Payload = null, int? Limit = null, ActivityType? ActivityType = null,
        int ProtocolVersion = AgentProtocol.CurrentVersion);
    private record IpcResponse
    {
        public bool Success { get; init; }
        public string? Data { get; init; }
        public string? Error { get; init; }
    }

    private static class JsonOptions
    {
        public static readonly JsonSerializerOptions Default = new()
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = false,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        };
    }
}
