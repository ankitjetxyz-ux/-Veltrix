namespace Veltrix.Service.Ipc;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Veltrix.Service.State;
using Veltrix.Service.Monitoring;
using Veltrix.Service.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading.Channels;

/// <summary>
/// Named pipe IPC server for UI-to-Service communication.
/// </summary>
public sealed class IpcServerService : BackgroundService
{
    private readonly ILogger<IpcServerService> _logger;
    private readonly IpcOptions _options;
    private readonly IServiceProvider _services;
    private readonly AgentRuntime _runtime;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly Guid _recoveryInstance = Guid.NewGuid();
    private readonly string _pipeName;
    private bool _stopAfterReply;
    private DatabaseStats? _cachedStats;
    private DateTimeOffset _statsExpires;
    private Task<DatabaseStats>? _statsRefresh;
    private readonly object _statsGate = new();

    public IpcServerService(
        ILogger<IpcServerService> logger,
        IOptions<IpcOptions> options,
        IServiceProvider services,
        AgentRuntime runtime,
        IHostApplicationLifetime lifetime)
    {
        _logger = logger;
        _options = options.Value;
        _services = services;
        _runtime = runtime;
        _lifetime = lifetime;
        _pipeName = AgentProtocol.SessionPipeName(_options.PipeName);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(
        ListenForRequestsAsync(stoppingToken, RequestChannel.Commands), ListenForRequestsAsync(stoppingToken, RequestChannel.Catalog),
        ListenForRequestsAsync(stoppingToken, RequestChannel.Queries), ListenForRequestsAsync(stoppingToken, RequestChannel.Queries),
        ListenForLiveStatusAsync(stoppingToken), ListenForLiveStatusAsync(stoppingToken));

    private enum RequestChannel { Commands, Catalog, Queries }

    private async Task ListenForRequestsAsync(CancellationToken stoppingToken, RequestChannel channel)
    {
        var pipeName = channel switch { RequestChannel.Catalog => _pipeName + ".catalog", RequestChannel.Queries => _pipeName + ".query", _ => _pipeName };
        _logger.LogInformation("IPC server started on pipe: {PipeName}", pipeName);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ListenAsync(pipeName, channel, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "IPC server error, restarting in 5s");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }

        _logger.LogInformation("IPC server stopped");
    }

    private async Task ListenForLiveStatusAsync(CancellationToken token)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = _lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        await started.Task.WaitAsync(token);
        var automation = _runtime.ConfigurationError is null ? _services.GetRequiredService<ApplicationAutomation>() : null;
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(_pipeName + ".live", PipeDirection.Out, 2,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token);
                using var writer = new StreamWriter(pipe) { AutoFlush = true };
                var signals = Channel.CreateBounded<byte>(new BoundedChannelOptions(1)
                {
                    SingleReader = true,
                    FullMode = BoundedChannelFullMode.DropOldest
                });
                void Changed() => signals.Writer.TryWrite(0);
                if (automation is not null) automation.LiveChanged += Changed;
                try
                {
                    while (!token.IsCancellationRequested)
                    {
                        var snapshot = JsonSerializer.Serialize(ReadLiveStatus(automation), JsonOptions.Default);
                        await writer.WriteLineAsync(snapshot.AsMemory(), token);
                        using var heartbeat = CancellationTokenSource.CreateLinkedTokenSource(token);
                        heartbeat.CancelAfter(TimeSpan.FromSeconds(10));
                        try { await signals.Reader.ReadAsync(heartbeat.Token); }
                        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
                    }
                }
                finally { if (automation is not null) automation.LiveChanged -= Changed; }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (IOException ex) { _logger.LogDebug(ex, "Live status client disconnected"); }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Live status connection failed");
                await Task.Delay(TimeSpan.FromSeconds(2), token);
            }
        }
    }

    private async Task ListenAsync(string pipeName, RequestChannel channel, CancellationToken cancellationToken)
    {
        using var server = new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            channel == RequestChannel.Queries ? 2 : _options.MaxInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
            _options.InBufferSize,
            _options.OutBufferSize);

        _logger.LogDebug("Waiting for client connection...");
        await server.WaitForConnectionAsync(cancellationToken);
        _logger.LogDebug("Client connected");

        try
        {
            using var reader = new StreamReader(server);
            using var writer = new StreamWriter(server) { AutoFlush = true };
            using var readDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            readDeadline.CancelAfter(TimeSpan.FromSeconds(6));
            var line = await reader.ReadLineAsync(readDeadline.Token);
            if (line is not null)
            {
                var response = await HandleRequestAsync(line, cancellationToken, channel);
                try { await writer.WriteLineAsync(response.AsMemory(), cancellationToken); }
                finally
                {
                    if (channel == RequestChannel.Commands && _stopAfterReply) _services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug("IPC request timed out");
        }
        catch (IOException ex)
        {
            // Closing a short-lived client can race StreamWriter's final flush.
            _logger.LogDebug(ex, "IPC client closed its connection");
        }

        _logger.LogDebug("Client disconnected");
    }

    private async Task<string> HandleRequestAsync(string requestJson, CancellationToken cancellationToken, RequestChannel channel)
    {
        IpcRequest? request = null;
        try
        {
            if (requestJson.Length > 65536)
                return JsonSerializer.Serialize(new IpcResponse { Error = "Request exceeds the maximum size." });
            request = JsonSerializer.Deserialize<IpcRequest>(requestJson, JsonOptions.Default);
            if (request == null) return JsonSerializer.Serialize(new IpcResponse { Success = false, Error = "Invalid request" });
            if (request.Type != "get_health" && request.ProtocolVersion != AgentProtocol.CurrentVersion)
                return JsonSerializer.Serialize(new IpcResponse { Error = $"Agent protocol {AgentProtocol.CurrentVersion} is required." });
            if (channel == RequestChannel.Catalog && request.Type != "get_applications" ||
                channel == RequestChannel.Queries && request.Type is not ("get_status" or "get_preferences" or "get_telemetry" or
                "get_audit" or "get_capabilities" or "get_agent_startup" or "get_application_controls" or "get_application_control_schema" or "get_health"))
                return JsonSerializer.Serialize(new IpcResponse { Success = false, Error = "This channel only supports its read requests." }, JsonOptions.Default);

            if (_runtime.SafeMode && _runtime.ConfigurationError is null && request.Type == "update_utility" &&
                request.Payload is { } safePayload &&
                JsonSerializer.Deserialize<UtilityUpdate>(safePayload, JsonOptions.Default) is { Mode: UtilityMode.Disabled, Exit: false })
            {
                _services.GetRequiredService<ApplicationProfileStore>().Update(settings => settings with { Mode = UtilityMode.Disabled });
                return JsonSerializer.Serialize(new IpcResponse { Success = true }, JsonOptions.Default);
            }

            if (_runtime.SafeMode && request.Type is not ("get_health" or "stop_agent" or "get_status" or
                "get_preferences" or "get_telemetry" or "get_audit" or "get_capabilities" or "get_agent_startup" or
                "get_applications" or "get_application_controls" or "get_application_control_schema"))
                return JsonSerializer.Serialize(new IpcResponse { Error = "Safe mode allows inspection only. System changes are disabled." }, JsonOptions.Default);
            if (_runtime.ConfigurationError is not null && request.Type is not ("get_health" or "stop_agent" or "get_status"))
                return JsonSerializer.Serialize(new IpcResponse { Error = _runtime.ConfigurationError }, JsonOptions.Default);

            return request.Type switch
            {
                "get_health" => GetHealth(),
                "stop_agent" => await StopAgentAsync(cancellationToken),
                "get_status" => await HandleGetStatusAsync(cancellationToken),
                "get_preferences" => await HandleGetPreferencesAsync(cancellationToken),
                "set_preferences" => await HandleSetPreferencesAsync(request, cancellationToken),
                "update_settings" => await HandleUpdateSettingsAsync(request, cancellationToken),
                "apply_action" or "restore" => JsonSerializer.Serialize(new IpcResponse { Data = nameof(CapabilityResult.NotSupported) }, JsonOptions.Default),
                "get_audit" => await HandleGetAuditAsync(request, cancellationToken),
                "get_telemetry" => await HandleGetTelemetryAsync(request, cancellationToken),
                "get_capabilities" => await HandleGetCapabilitiesAsync(cancellationToken),
                "set_automation" => await HandleSetAutomationAsync(request, cancellationToken),
                "set_energy_saver" => await HandleSetEnergySaverAsync(request, cancellationToken),
                "get_applications" or "save_application" or "add_application" or "save_application_baseline" or
                    "switch_energy_saver" or "resume_energy_saver" or "get_application_controls" or "get_application_control_schema" or
                    "update_utility" or "companion_action" or "set_system_control" or "refresh_hardware" =>
                    await HandleApplicationsAsync(request, cancellationToken),
                "get_agent_startup" => JsonSerializer.Serialize(new IpcResponse { Success = true, Data = AgentStartup.IsEnabled().ToString() }, JsonOptions.Default),
                "set_agent_startup" => HandleAgentStartup(request),
                _ => JsonSerializer.Serialize(new IpcResponse { Success = false, Error = $"Unknown request type: {request.Type}" })
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "IPC request {RequestType} failed", request?.Type);
            return JsonSerializer.Serialize(new IpcResponse { Success = false, Error = ex.Message });
        }
    }

    private string GetHealth()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        var started = _lifetime.ApplicationStarted.IsCancellationRequested && !_lifetime.ApplicationStopping.IsCancellationRequested && !_stopAfterReply;
        var health = new AgentHealth(AgentProtocol.CurrentVersion, AgentProtocol.ConfigurationSchema,
            process.Id, process.SessionId, started, _runtime.SafeMode, _runtime.ConfigurationError);
        return JsonSerializer.Serialize(new IpcResponse { Success = true, Data = JsonSerializer.Serialize(health) });
    }

    private async Task<string> StopAgentAsync(CancellationToken token)
    {
        if (!_runtime.SafeMode)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(15));
            await _services.GetRequiredService<ApplicationAutomation>().UpdateUtilityAsync(new(Exit: true), deadline.Token);
        }
        _stopAfterReply = true;
        return JsonSerializer.Serialize(new IpcResponse { Success = true });
    }

    private ApplicationLiveStatus ReadLiveStatus(ApplicationAutomation? automation)
    {
        if (_runtime.SafeMode)
            return new(_recoveryInstance, 1, AgentProtocol.CurrentVersion, null,
                new(UtilityMode.Disabled, UtilityRestoration.Preserve, false),
                null, _runtime.ConfigurationError ?? "Safe mode", null, null, false, SafeMode: true);
        return automation!.ReadLiveStatus();
    }

    private static string HandleAgentStartup(IpcRequest request)
    {
        AgentStartup.SetEnabled(bool.Parse(request.Payload!));
        return JsonSerializer.Serialize(new IpcResponse { Success = true }, JsonOptions.Default);
    }

    private async Task<string> HandleGetStatusAsync(CancellationToken cancellationToken)
    {
        if (_runtime.SafeMode)
        {
            var liveStatus = ReadLiveStatus(null);
            SystemState? readOnlySample = null;
            if (_services.GetService<ITelemetryCapability>() is { } telemetry)
            {
                try { readOnlySample = await telemetry.CollectAsync(cancellationToken); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                { _logger.LogDebug(ex, "Safe mode telemetry is unavailable"); }
            }
            return JsonSerializer.Serialize(new IpcResponse
            {
                Success = true,
                Data = JsonSerializer.Serialize(new { protocolVersion = AgentProtocol.CurrentVersion, live = liveStatus,
                    utility = liveStatus.Utility, systemState = readOnlySample }, JsonOptions.Default)
            });
        }
        using var scope = _services.CreateScope();
        var sample = scope.ServiceProvider.GetRequiredService<MonitoringService>().Latest;
        var automation = scope.ServiceProvider.GetRequiredService<ApplicationAutomation>();
        var live = automation.ReadLiveStatus();
        var application = live.Application;
        var actual = automation.Capabilities;
        var registry = scope.ServiceProvider.GetRequiredService<ICapabilityRegistry>();
        var report = registry.GenerateReport();

        DatabaseStats? stats;
        lock (_statsGate)
        {
            if (_statsRefresh is { IsCompleted: true } finished)
            {
                if (finished.IsCompletedSuccessfully) _cachedStats = finished.Result;
                else if (finished.Exception is { } error) _logger.LogDebug(error, "Database statistics are unavailable");
                _statsRefresh = null;
                _statsExpires = DateTimeOffset.UtcNow.AddSeconds(30);
            }
            if (_statsRefresh is null && DateTimeOffset.UtcNow >= _statsExpires)
            {
                var store = _services.GetRequiredService<IStateStore>();
                _statsRefresh = Task.Run(() => store.GetStatsAsync(cancellationToken), cancellationToken);
            }
            stats = _cachedStats;
        }

        return JsonSerializer.Serialize(new IpcResponse
        {
            Success = true,
            Data = JsonSerializer.Serialize(new
            {
                protocolVersion = AgentProtocol.CurrentVersion,
                systemState = sample?.State,
                latestDecision = sample?.Decision,
                application,
                live,
                activePower = actual.PowerLabel,
                brightnessStatus = actual.Brightness is int brightness ? $"Brightness · {brightness}%" : null,
                energySaverPreference = sample?.EnergySaverPreference ?? EnergySaverPreference.WindowsManaged,
                energySaverResult = automation.ManualSaverResult ?? application?.SaverResult,
                energySaverRule = automation.EnergySaverRule,
                capabilities = report,
                database = stats,
                automationEnabled = live.Utility.Mode == UtilityMode.Active,
                utility = live.Utility
            }, JsonOptions.Default)
        }, JsonOptions.Default);
    }

    private async Task<string> HandleApplicationsAsync(IpcRequest request, CancellationToken token)
    {
        var automation = _services.GetRequiredService<ApplicationAutomation>();
        var payload = request.Payload;
        string? data = null;
        switch (request.Type)
        {
            case "get_applications":
                var catalog = automation.GetCatalog(payload == "true");
                data = JsonSerializer.Serialize(catalog, JsonOptions.Default);
                break;
            case "save_application":
                var saved = automation.SaveProfile(JsonSerializer.Deserialize<ApplicationProfileUpdate>(payload!, JsonOptions.Default)
                    ?? throw new ArgumentException("Missing application profile."));
                data = JsonSerializer.Serialize(new ApplicationProfileSave(saved), JsonOptions.Default);
                break;
            case "add_application":
                _services.GetRequiredService<WindowsApplications>().Add(payload ?? "");
                break;
            case "save_application_baseline":
                automation.SaveBaseline(JsonSerializer.Deserialize<ApplicationBaseline>(payload!, JsonOptions.Default)
                    ?? throw new ArgumentException("Missing baseline settings."));
                break;
            case "switch_energy_saver":
            case "resume_energy_saver":
                var saverResult = await automation.ChangeSaverOverrideAsync(
                    request.Type == "resume_energy_saver" ? null : bool.Parse(payload!), token);
                data = JsonSerializer.Serialize(saverResult, JsonOptions.Default);
                break;
            case "get_application_controls":
            case "get_application_control_schema":
                data = JsonSerializer.Serialize(automation.GetApplicationControls(payload ?? "",
                    includeCurrent: request.Type == "get_application_controls"), JsonOptions.Default);
                break;
            case "update_utility":
                var update = JsonSerializer.Deserialize<UtilityUpdate>(payload!, JsonOptions.Default)
                    ?? throw new ArgumentException("Missing utility settings.");
                await automation.UpdateUtilityAsync(update, token);
                _services.GetRequiredService<MonitoringService>().RequestRefresh();
                _stopAfterReply = update.Exit;
                break;
            case "companion_action":
                automation.RequestCompanionAction(JsonSerializer.Deserialize<CompanionAction>(payload!, JsonOptions.Default)
                    ?? throw new ArgumentException("Missing companion action."));
                break;
            case "set_system_control":
                var change = JsonSerializer.Deserialize<ManualSystemControl>(payload!, JsonOptions.Default)
                    ?? throw new ArgumentException("Missing system control.");
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    deadline.CancelAfter(TimeSpan.FromSeconds(10));
                    data = JsonSerializer.Serialize(await automation.RequestSystemControlAsync(change, deadline.Token), JsonOptions.Default);
                }
                break;
            case "refresh_hardware":
                await automation.RefreshHardwareAsync(token);
                break;
        }
        return JsonSerializer.Serialize(new IpcResponse { Success = true, Data = data }, JsonOptions.Default);
    }

    private async Task<string> HandleGetPreferencesAsync(CancellationToken cancellationToken)
    {
        using var scope = _services.CreateScope();
        var stateStore = scope.ServiceProvider.GetRequiredService<IStateStore>();
        var prefs = await stateStore.LoadPreferencesAsync(cancellationToken) ?? UserPreferences.FirstRun;
        return JsonSerializer.Serialize(new IpcResponse { Success = true, Data = JsonSerializer.Serialize(prefs, JsonOptions.Default) }, JsonOptions.Default);
    }

    private async Task<string> HandleSetPreferencesAsync(IpcRequest request, CancellationToken cancellationToken)
    {
        using var scope = _services.CreateScope();
        var stateStore = scope.ServiceProvider.GetRequiredService<IStateStore>();
        var prefs = JsonSerializer.Deserialize<UserPreferences>(request.Payload!, JsonOptions.Default);
        if (prefs is null || !Enum.IsDefined(prefs.EnergySaver) || prefs.EnergySaverRules is not { IsValid: true })
            return JsonSerializer.Serialize(new IpcResponse { Success = false, Error = "Invalid preferences" });

        await stateStore.SavePreferencesAsync(prefs, cancellationToken);
        scope.ServiceProvider.GetRequiredService<MonitoringService>().RequestRefresh();
        return JsonSerializer.Serialize(new IpcResponse { Success = true });
    }

    private async Task<string> HandleSetEnergySaverAsync(IpcRequest request, CancellationToken cancellationToken)
    {
        var update = request.Payload is { } payload
            ? JsonSerializer.Deserialize<EnergySaverPreferenceUpdate>(payload, JsonOptions.Default) : null;
        if (update is null || !Enum.IsDefined(update.Preference) || update.Rules is { IsValid: false })
            return JsonSerializer.Serialize(new IpcResponse { Success = false, Error = "Invalid Energy Saver settings." });

        using var scope = _services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IStateStore>();
        var previous = await store.LoadPreferencesAsync(cancellationToken) ?? UserPreferences.FirstRun;
        await store.SavePreferencesAsync(previous with
        {
            EnergySaver = update.Preference,
            EnergySaverRules = update.Rules ?? previous.EnergySaverRules
        }, cancellationToken);
        scope.ServiceProvider.GetRequiredService<MonitoringService>().RequestRefresh();
        return JsonSerializer.Serialize(new IpcResponse { Success = true });
    }

    private async Task<string> HandleUpdateSettingsAsync(IpcRequest request, CancellationToken token)
    {
        var change = request.Payload is { } payload ? JsonSerializer.Deserialize<UtilitySettingsUpdate>(payload, JsonOptions.Default) : null;
        if (change is null || change.MinBatteryForPerformance is < 5 or > 100 ||
            change.MaxThermalForPerformance is not (ThermalState.Cool or ThermalState.Warm or ThermalState.Hot or ThermalState.Critical) ||
            change.AuditRetentionDays is < 1 or > 365 || change.TelemetryRetentionDays is < 1 or > 365 ||
            change.TelemetryIntervalSeconds is < 5 or > 600)
            throw new ArgumentException("One or more settings are outside the supported range.");

        var store = _services.GetRequiredService<IStateStore>();
        var previous = await store.LoadPreferencesAsync(token) ?? UserPreferences.FirstRun;
        var saved = previous with
        {
            AllowHighPerformanceOnBattery = change.AllowHighPerformanceOnBattery,
            MinBatteryForPerformance = change.MinBatteryForPerformance,
            MaxThermalForPerformance = change.MaxThermalForPerformance,
            Privacy = previous.Privacy with { AuditRetention = TimeSpan.FromDays(change.AuditRetentionDays),
                TelemetryRetention = TimeSpan.FromDays(change.TelemetryRetentionDays) },
            Advanced = previous.Advanced with { TelemetryInterval = TimeSpan.FromSeconds(change.TelemetryIntervalSeconds) }
        };
        await store.SavePreferencesAsync(saved, token);
        _services.GetRequiredService<MonitoringService>().RequestRefresh();
        return JsonSerializer.Serialize(new IpcResponse { Success = true, Data = JsonSerializer.Serialize(saved, JsonOptions.Default) }, JsonOptions.Default);
    }

    private async Task<string> HandleGetAuditAsync(IpcRequest request, CancellationToken cancellationToken)
    {
        using var scope = _services.CreateScope();
        var audit = scope.ServiceProvider.GetRequiredService<IAuditLogger>();
        var since = ParseHistoryDate(request.Payload);
        if (request.ActivityType is { } type && !Enum.IsDefined(type)) throw new ArgumentException("Invalid activity type.");
        var entries = await audit.QueryAsync(since: since, activityType: request.ActivityType, limit: Math.Clamp(request.Limit ?? 100, 1, 500),
            cancellationToken: cancellationToken);

        return JsonSerializer.Serialize(new IpcResponse { Success = true, Data = JsonSerializer.Serialize(entries, JsonOptions.Default) }, JsonOptions.Default);
    }

    private async Task<string> HandleGetTelemetryAsync(IpcRequest request, CancellationToken cancellationToken)
    {
        using var scope = _services.CreateScope();
        var stateStore = scope.ServiceProvider.GetRequiredService<IStateStore>();

        var since = ParseHistoryDate(request.Payload);
        var entries = await stateStore.GetTelemetryHistoryAsync(since, Math.Clamp(request.Limit ?? 500, 1, 1000), cancellationToken,
            sampleAcrossRange: true);

        return JsonSerializer.Serialize(new IpcResponse { Success = true, Data = JsonSerializer.Serialize(entries, JsonOptions.Default) }, JsonOptions.Default);
    }

    private static DateTimeOffset? ParseHistoryDate(string? value) => string.IsNullOrWhiteSpace(value) ? null :
        DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture).ToUniversalTime();

    private Task<string> HandleGetCapabilitiesAsync(CancellationToken cancellationToken)
    {
        using var scope = _services.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<ICapabilityRegistry>();
        var report = registry.GenerateReport();
        return Task.FromResult(JsonSerializer.Serialize(new IpcResponse { Success = true, Data = JsonSerializer.Serialize(report, JsonOptions.Default) }, JsonOptions.Default));
    }

    private async Task<string> HandleSetAutomationAsync(IpcRequest request, CancellationToken cancellationToken)
    {
        using var scope = _services.CreateScope();
        var stateStore = scope.ServiceProvider.GetRequiredService<IStateStore>();
        var prefs = await stateStore.LoadPreferencesAsync(cancellationToken) ?? UserPreferences.FirstRun;

        if (bool.TryParse(request.Payload, out var enabled))
        {
            var automation = scope.ServiceProvider.GetRequiredService<ApplicationAutomation>();
            if (automation.Utility.Mode == UtilityMode.Disabled && !enabled)
                return JsonSerializer.Serialize(new IpcResponse { Success = false, Error = "Enable the utility before pausing it." });
            await automation.UpdateUtilityAsync(new(enabled ? UtilityMode.Active : UtilityMode.Paused), cancellationToken);
            prefs = prefs with { AutomationEnabled = enabled };
            await stateStore.SavePreferencesAsync(prefs, cancellationToken);
            scope.ServiceProvider.GetRequiredService<MonitoringService>().RequestRefresh();
            return JsonSerializer.Serialize(new IpcResponse { Success = true });
        }

        return JsonSerializer.Serialize(new IpcResponse { Success = false, Error = "Invalid boolean value" });
    }

    private static class JsonOptions
    {
        public static readonly JsonSerializerOptions Default = new()
        {
            WriteIndented = false,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        };
    }
}

/// <summary>
/// IPC request message.
/// </summary>
internal sealed record IpcRequest(string Type, string? Payload = null, int? Limit = null, ActivityType? ActivityType = null,
    int? ProtocolVersion = null);

/// <summary>
/// IPC response message.
/// </summary>
internal sealed record IpcResponse
{
    public bool Success { get; init; }
    public string? Data { get; init; }
    public string? Error { get; init; }
}

/// <summary>
/// IPC configuration options.
/// </summary>
public sealed class IpcOptions
{
    public string PipeName { get; set; } = AgentProtocol.DefaultPipeName;
    public int MaxInstances { get; set; } = 1;
    public int InBufferSize { get; set; } = 4096;
    public int OutBufferSize { get; set; } = 4096;
}
