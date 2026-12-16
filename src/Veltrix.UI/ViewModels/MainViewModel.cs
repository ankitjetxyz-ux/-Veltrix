namespace Veltrix.UI.ViewModels;

using Veltrix.Core.Models;
using Veltrix.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

public sealed partial class MainViewModel(
    IIpcClient ipcClient,
    INotificationService notifications,
    ILogger<MainViewModel> logger) : ObservableObject
{
    private bool? _lastObservedEnergySaver;
    private bool _lastEnergySaverReadingWasNative;
    private long _energySaverReadVersion;
    private ApplicationLiveStatus? _liveStatus;
    private bool _liveConnected;
    private bool _automaticStartAttempted;
    private bool _automaticRecoveryAttempted;
    private readonly bool _managedAgent = Environment.GetCommandLineArgs().Contains("--managed-agent", StringComparer.OrdinalIgnoreCase);
    private AgentProcessIdentity? _replacementAgent;
    internal bool CanReplaceAgent => _replacementAgent is not null;
    private DateTimeOffset? _lastContact;
    private int _agentVersion;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectionStatus), nameof(EngineHeadline))]
    private string _connectionPhase = "Connecting";
    [ObservableProperty]
    private string _agentDetails = "Waiting for the agent handshake.";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectionStatus), nameof(EngineHeadline), nameof(EngineDetail), nameof(HomeConfigurationStatus), nameof(AppliedControls), nameof(RecoveryVisibility), nameof(UtilityLabel))]
    [NotifyPropertyChangedFor(nameof(CanSwitchEnergySaver), nameof(CanResumeEnergySaver), nameof(CanChangeUtility), nameof(EnergySaverFeedback))]
    [NotifyPropertyChangedFor(nameof(ConnectedVisibility))]
    private bool _isConnected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EngineHeadline), nameof(EngineDetail), nameof(CanSwitchEnergySaver))]
    private bool _automationEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CpuUsage), nameof(GpuUsage), nameof(MemoryPressure), nameof(BatteryPercent))]
    [NotifyPropertyChangedFor(nameof(CpuLabel), nameof(GpuLabel), nameof(MemoryLabel), nameof(BatteryLabel), nameof(BatteryHeading), nameof(GpuDetail), nameof(EnergySaverStatus))]
    [NotifyPropertyChangedFor(nameof(BatteryGaugeVisibility))]
    [NotifyPropertyChangedFor(nameof(CpuMeterVisibility), nameof(GpuMeterVisibility), nameof(MemoryMeterVisibility))]
    [NotifyPropertyChangedFor(nameof(ThermalReading), nameof(CoolingVisibility))]
    [NotifyPropertyChangedFor(nameof(EnergySaverSwitchLabel), nameof(CanSwitchEnergySaver), nameof(EnergySaverFeedback))]
    private SystemState? _sample;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EngineDetail))]
    private AuditEntry? _decision;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EngineHeadline), nameof(HomeConfigurationStatus), nameof(AppliedControls))]
    private ApplicationExecution? _application;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UtilityLabel), nameof(EngineHeadline), nameof(HomeConfigurationStatus), nameof(EngineDetail), nameof(ConnectionStatus))]
    [NotifyPropertyChangedFor(nameof(CanSwitchEnergySaver), nameof(CanResumeEnergySaver), nameof(EnergySaverFeedback))]
    private UtilityState _utility = new(UtilityMode.Paused, UtilityRestoration.Preserve, false);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EngineDetail))]
    private string? _statusError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EngineDetail), nameof(CanSwitchEnergySaver), nameof(CanResumeEnergySaver), nameof(CanChangeUtility), nameof(EnergySaverFeedback))]
    private bool _agentOutdated;

    [ObservableProperty]
    private string _powerStatus = "Windows power: Unavailable";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayReading))]
    private string? _brightnessStatus;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EnergySaverFeedback))]
    private string? _energySaverDetail;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSwitchEnergySaver), nameof(CanResumeEnergySaver), nameof(EnergySaverSwitchLabel))]
    private bool _changingEnergySaver;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EnergySaverStatus), nameof(EnergySaverSwitchLabel), nameof(CanSwitchEnergySaver), nameof(EnergySaverFeedback), nameof(AppliedControls))]
    private bool? _actualEnergySaver;
    [ObservableProperty]
    private string? _energySaverRule;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EnergySaverFeedback))]
    private string? _energySaverCommandStatus;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanResumeEnergySaver), nameof(EnergySaverOverrideVisibility))]
    private bool _energySaverOverrideActive;
    [ObservableProperty]
    private string? _modeSwitchStatus;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectionStatus), nameof(UtilityLabel), nameof(EngineHeadline))]
    [NotifyPropertyChangedFor(nameof(CanSwitchEnergySaver), nameof(CanResumeEnergySaver), nameof(CanChangeUtility), nameof(EnergySaverFeedback))]
    private bool _agentSafeMode;

    public bool CanChangeUtility => IsConnected && !AgentSafeMode && !AgentOutdated;
    public string ConnectionStatus => IsConnected
        ? AgentSafeMode ? "Connected · Safe Mode" : "Connected"
        : $"Agent · {ConnectionPhase}";
    public Microsoft.UI.Xaml.Visibility RecoveryVisibility => IsConnected ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
    public Microsoft.UI.Xaml.Visibility ConnectedVisibility => IsConnected ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public string UtilityLabel => IsConnected ? AgentSafeMode ? "Automation · Safe Mode" : $"Automation · {Utility.Mode}" : "Automation unavailable";
    public string EngineHeadline => !IsConnected ? ConnectionStatus : Utility.Mode == UtilityMode.Disabled
        ? AgentSafeMode ? "Safe mode" : "Utility disabled" : Application?.Application.Name ?? "Waiting for a foreground app";

    public string? HomeConfigurationStatus => !IsConnected ? null : Application?.Status switch
    {
        "Not configured" => "Not Configured",
        "Preparing configuration" or "Applying configuration" => "Applying…",
        "Application configuration active" => "Applied",
        { } status => status,
        _ => null
    };
    public IReadOnlyList<AppliedControlRow> AppliedControls
    {
        get
        {
            if (!IsConnected) return [];
            var controls = Application is { } active ? (active.ControlResults ?? [])
                .Where(result => result.ActivationId == active.SessionId && result.ApplicationId == active.Application.Id &&
                    result.Actual is not null && result.Id is not (SystemControlIds.PowerMode or SystemControlIds.PowerScheme or SystemControlIds.EnergySaver))
                .ToArray() : [];
            var rows = controls.Select(control =>
            {
                var actual = DisplayValue(control.Id, control.Actual);
                var outcome = control.Outcome switch
                {
                    ControlOutcome.Verified or ControlOutcome.AlreadyApplied => null,
                    ControlOutcome.Overridden => "Manual override",
                    ControlOutcome.Pending => "Applying…",
                    ControlOutcome.Waiting => "Waiting",
                    ControlOutcome.PermissionRequired => "Permission required",
                    _ => control.Outcome.ToString()
                };
                var value = outcome is null ? actual : control.Actual is null ? outcome : $"{actual} · {outcome}";
                return new AppliedControlRow(ControlGlyph(control.Id), control.Name, value);
            }).ToList();
            if (_liveStatus?.Brightness is int brightness && controls.All(result => result.Id != SystemControlIds.Brightness))
                rows.Add(new(ControlGlyph(SystemControlIds.Brightness), "Brightness", $"{brightness}%"));
            return rows;
        }
    }

    private static string ControlGlyph(string id) => id.Split('.')[0] switch
    {
        "display" => "\uE706",
        "audio" => "\uE767",
        "power" => "\uE8BE",
        "window" => "\uE737",
        _ => "\uE945"
    };

    private static string DisplayValue(string id, string? value) => value switch
    {
        "true" or "True" or "Enable" => "On",
        "false" or "False" or "Disable" => "Off",
        "FollowGlobal" => "Global policy",
        null => "—",
        { } actual when id is SystemControlIds.Brightness or SystemControlIds.AppVolume or
            SystemControlIds.SpeakerVolume or SystemControlIds.MicrophoneVolume or SystemControlIds.ProcessorEfficiency => $"{actual}%",
        { } actual when id is SystemControlIds.DisplayTimeout or SystemControlIds.SleepTimeout => $"{actual} s",
        "HighPerformance" => "Performance",
        "UltimatePerformance" => "Ultimate performance",
        "PowerSaver" => "Efficiency",
        { } actual => actual
    };

    public string EngineDetail => StatusError ?? (!IsConnected
        ? "Start the Veltrix agent in this Windows session."
        : AgentOutdated ? "An older agent is connected. Stop it and start the rebuilt Veltrix agent."
        : !AutomationEnabled && Decision?.Reason.HumanReadableExplanation.StartsWith("Restored", StringComparison.Ordinal) != true ? "Telemetry continues while adaptive changes are paused."
        : Decision?.Reason.HumanReadableExplanation ?? "The agent is collecting its first sample.");

    private double? CpuValue => Sample?.CpuUsagePercent;
    private double? GpuValue => Sample?.GpuUsagePercent;
    private double? MemoryValue => Sample is { TotalMemoryBytes: > 0 } snapshot ? snapshot.MemoryPressurePercent : null;
    private double? BatteryValue => Sample is { BatteryPercent: >= 0 and <= 100 } sample ? sample.BatteryPercent : null;

    public double CpuUsage => BarValue(CpuValue);
    public double GpuUsage => BarValue(GpuValue);
    public double MemoryPressure => BarValue(MemoryValue);
    public Microsoft.UI.Xaml.Visibility CpuMeterVisibility => MeterVisibility(CpuValue);
    public Microsoft.UI.Xaml.Visibility GpuMeterVisibility => MeterVisibility(GpuValue);
    public Microsoft.UI.Xaml.Visibility MemoryMeterVisibility => MeterVisibility(MemoryValue);
    private static Microsoft.UI.Xaml.Visibility MeterVisibility(double? value) => value is >= 0 and <= 100
        ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public double BatteryPercent => BarValue(BatteryValue);
    public string CpuLabel => FormatPercent(CpuValue);
    public string GpuLabel => FormatPercent(GpuValue);
    public string EnergySaverStatus => ActualEnergySaver switch
    {
        true => "Energy Saver · On",
        false => "Energy Saver · Off",
        null => "Energy Saver · Unavailable"
    };
    public string EnergySaverSwitchLabel => ChangingEnergySaver ? "Applying…" :
        ActualEnergySaver == true ? "Turn Energy Saver off" : "Turn Energy Saver on";
    private string? EnergySaverBlockReason => !IsConnected || AgentOutdated ? "Connect the agent to change Energy Saver." :
        AgentSafeMode ? "Start normal operation to change Energy Saver." :
        Utility.Mode == UtilityMode.Disabled ? "Choose Paused or Active in Settings to enable manual controls." :
        !ActualEnergySaver.HasValue || Sample?.PowerSource is not (PowerSource.AC or PowerSource.Battery)
            ? "Waiting for a Windows Energy Saver and power-source reading." :
        ActualEnergySaver == true && Sample is { PowerSource: PowerSource.Battery, BatteryPercent: >= 0 and < 20 }
            ? "Energy Saver stays on below 20% battery." : null;
    public bool CanSwitchEnergySaver => !ChangingEnergySaver && EnergySaverBlockReason is null;
    public string? EnergySaverFeedback => EnergySaverBlockReason ?? EnergySaverCommandStatus ?? EnergySaverDetail;
    public bool CanResumeEnergySaver => CanChangeUtility && Utility.Mode != UtilityMode.Disabled &&
        EnergySaverOverrideActive && !ChangingEnergySaver;
    public Microsoft.UI.Xaml.Visibility EnergySaverOverrideVisibility => EnergySaverOverrideActive
        ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    [RelayCommand]
    private Task SwitchEnergySaverAsync() => CanSwitchEnergySaver
        ? ChangeEnergySaverAsync(ActualEnergySaver != true) : Task.CompletedTask;

    [RelayCommand]
    private Task ResumeEnergySaverAsync() => CanResumeEnergySaver ? ChangeEnergySaverAsync(null) : Task.CompletedTask;

    private async Task ChangeEnergySaverAsync(bool? enabled)
    {
        ChangingEnergySaver = true;
        EnergySaverCommandStatus = !enabled.HasValue ? "Resuming the saved policy…" :
            Sample?.PowerSource == PowerSource.AC ? "Waiting for Windows. If Quick Settings stays closed, open it now." :
            "Waiting for Windows to confirm the change…";
        try
        {
            var (result, error) = await ipcClient.ChangeEnergySaverOverrideAsync(enabled);
            EnergySaverCommandStatus = result?.Verified == true ? null : result?.Detail ?? error;
            if (result is not null && IsConnected)
            {
                if (result.Actual.HasValue) ActualEnergySaver = result.Actual;
                EnergySaverOverrideActive = result.OverrideActive;
            }
            if (result?.Verified != true && EnergySaverCommandStatus is { } message)
                notifications.ShowWarning("Energy Saver", message);
            await RefreshWindowsEnergySaverAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not update Energy Saver");
            EnergySaverCommandStatus = "The agent could not complete the Energy Saver change.";
        }
        finally
        {
            ChangingEnergySaver = false;
        }
    }

    public string GpuDetail => Sample?.GpuStatus ?? "No GPU sample received from the agent.";
    public string MemoryLabel => Sample is { TotalMemoryBytes: > 0 } memory
        ? $"{Math.Max(0, memory.TotalMemoryBytes - memory.AvailableMemoryBytes) / 1073741824d:F1} / {memory.TotalMemoryBytes / 1073741824d:F1} GiB"
        : "—";
    public string DisplayReading => BrightnessStatus is { Length: > 0 } message ? message : "Managed brightness · Unavailable";
    public Microsoft.UI.Xaml.Visibility CoolingVisibility => Sample?.ThermalState is
        ThermalState.Cool or ThermalState.Warm or ThermalState.Hot or ThermalState.Critical
        ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    public string ThermalReading => Sample?.ThermalState switch
    {
        ThermalState.Cool => "Thermal state · Cool",
        ThermalState.Warm => "Thermal state · Warm",
        ThermalState.Hot => "Thermal state · Hot",
        ThermalState.Critical => "Thermal state · Critical",
        _ => "Thermal state · Unavailable"
    };
    public string BatteryLabel => FormatPercent(BatteryValue);
    public Microsoft.UI.Xaml.Visibility BatteryGaugeVisibility => BatteryValue.HasValue ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public string BatteryHeading => Sample switch
    {
        { IsBatteryCharging: true } => "Battery · Charging",
        { PowerSource: PowerSource.AC, BatteryPercent: >= 0 } => "Battery · Plugged in",
        { PowerSource: PowerSource.Battery, BatteryPercent: >= 0 } => "Battery · Discharging",
        _ => "Battery"
    };

    public async Task SetAutomationEnabledAsync(bool enabled)
    {
        if (CanChangeUtility && enabled != AutomationEnabled)
            await SetUtilityAsync(new(enabled ? UtilityMode.Active : UtilityMode.Paused));
    }

    public async Task<bool> SetUtilityAsync(UtilityUpdate update)
    {
        if (await ipcClient.UpdateUtilityAsync(update) is { } error)
        {
            notifications.ShowWarning("Veltrix", error);
            return false;
        }
        if (!update.Exit) await RefreshAsync();
        return true;
    }

    public async Task SendCompanionActionAsync(CompanionAction action)
    {
        if (await ipcClient.SendCompanionActionAsync(action) is { } error)
            notifications.ShowWarning("Companion controls", error);
    }

    internal async Task WatchLiveStatusAsync(CancellationToken token)
    {
        var failures = 0;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await foreach (var snapshot in ipcClient.WatchApplicationAsync(token))
                {
                    if (token.IsCancellationRequested) return;
                    _liveConnected = true;
                    failures = 0;
                    ApplyLiveStatus(snapshot);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex) { logger.LogDebug(ex, "Live application status disconnected"); }
            finally { _liveConnected = false; }

            if (token.IsCancellationRequested) return;
            if (!_managedAgent && _lastContact is null && !_automaticStartAttempted && !ReconnectAgentCommand.IsRunning)
            {
                _automaticStartAttempted = !AgentLauncher.IsRunning();
                if (_automaticStartAttempted) TryStartAgent();
                else if (!IsConnected && ConnectionPhase != "Error")
                {
                    ConnectionPhase = "Error";
                    AgentDetails = "A background agent is already running. Use Restart Agent in Diagnostics to replace an older or unresponsive agent.";
                }
            }
            else if (!_managedAgent && _lastContact is { } contact && DateTimeOffset.UtcNow - contact > TimeSpan.FromSeconds(20) &&
                !_automaticRecoveryAttempted && Utility.Mode != UtilityMode.Disabled && !AgentSafeMode && !StartNormalOperationCommand.IsRunning &&
                !AgentOutdated && !ReconnectAgentCommand.IsRunning && !RestartAgentCommand.IsRunning)
            {
                _automaticRecoveryAttempted = true;
                TryStartAgent();
            }
            if (IsConnected && _lastContact is { } last && DateTimeOffset.UtcNow - last > TimeSpan.FromSeconds(25))
                ClearConnection();
            failures = Math.Min(failures + 1, 4);
            if (!IsConnected && failures >= 4 && ConnectionPhase == "Starting")
            {
                ConnectionPhase = "Error";
                AgentDetails = "The agent did not complete its startup handshake.";
            }
            if (!IsConnected && ConnectionPhase is not ("Starting" or "Error"))
                ConnectionPhase = failures < 4 ? "Reconnecting" : "Disconnected";
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Min(15, 1 << failures)), token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        }
    }

    private void ApplyLiveStatus(ApplicationLiveStatus snapshot)
    {
        _lastContact = DateTimeOffset.UtcNow;
        _agentVersion = snapshot.ProtocolVersion;
        AgentOutdated = snapshot.ProtocolVersion != AgentProtocol.CurrentVersion;
        if (!AgentOutdated) Utility = snapshot.Utility;
        AgentSafeMode = !AgentOutdated && snapshot.SafeMode;
        IsConnected = !AgentOutdated;
        ConnectionPhase = AgentOutdated ? "Error" : "Connected";
        AgentDetails = AgentOutdated ? $"Agent protocol {_agentVersion}. This dashboard requires {AgentProtocol.CurrentVersion}." :
            AgentSafeMode ? snapshot.EnergySaverDetail ?? "Safe mode" :
            $"Protocol {_agentVersion} · Last contact {_lastContact.Value.ToLocalTime():T}";
        if (AgentOutdated) { Sample = null; Application = null; return; }
        _replacementAgent = null;
        if (_liveStatus is { } previous && snapshot.AgentInstance == previous.AgentInstance &&
            snapshot.Revision <= previous.Revision) return;
        var previousSaver = _liveStatus?.EnergySaver;
        _liveStatus = snapshot;
        EnergySaverOverrideActive = snapshot.EnergySaverOverride;
        AutomationEnabled = snapshot.Utility.Mode == UtilityMode.Active;
        Application = snapshot.Application;
        BrightnessStatus = snapshot.Brightness is int brightness ? $"Brightness · {brightness}%" : "Brightness · Unavailable";
        PowerStatus = $"Windows power · {snapshot.PowerMode ?? "Unavailable"}";
        EnergySaverDetail = snapshot.EnergySaverDetail ?? snapshot.Application?.SaverResult;
        OnPropertyChanged(nameof(AppliedControls));
        if (snapshot.EnergySaver != previousSaver)
            _ = RefreshWindowsEnergySaverAsync();
    }

    private void ClearConnection()
    {
        IsConnected = false;
        AgentSafeMode = false;
        EnergySaverOverrideActive = false;
        Sample = null;
        Application = null;
        Decision = null;
        _liveStatus = null;
    }

    private bool TryStartAgent()
    {
        if (_managedAgent || AgentSafeMode)
        {
            ConnectionPhase = "Stopped";
            AgentDetails = "Start or restart this deployment with the Veltrix recovery script.";
            return false;
        }
        try
        {
            if (AgentLauncher.IsRunning())
            {
                ConnectionPhase = "Error";
                AgentDetails = "A background agent already owns this Windows session. Use Restart Agent in Diagnostics.";
                return false;
            }
            var startedUtc = DateTime.UtcNow;
            var process = AgentLauncher.Start();
            if (process is null)
            {
                ConnectionPhase = "Disconnected";
                AgentDetails = "The matching agent executable could not be found. Build the whole solution.";
                return false;
            }
            ConnectionPhase = "Starting";
            AgentDetails = "Waiting for the background agent to respond.";
            _ = ObserveAgentStartupAsync(process, startedUtc);
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Could not start the background agent");
            ConnectionPhase = "Error";
            AgentDetails = "Agent startup failed. Run the matching agent in PowerShell for the startup error.";
            return false;
        }
    }

    private async Task ObserveAgentStartupAsync(System.Diagnostics.Process process, DateTime startedUtc)
    {
        using (process)
        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25)))
        {
            try
            {
                await process.WaitForExitAsync(deadline.Token);
                if (IsConnected || ConnectionPhase is not ("Starting" or "Reconnecting")) return;
                ConnectionPhase = "Error";
                AgentDetails = process.ExitCode == 2 && AgentLauncher.IsRunning()
                    ? "An older agent acquired the session first. Use Restart Agent in Diagnostics."
                    : AgentLauncher.HasRecentStartupError(startedUtc)
                        ? $"The agent exited with code {process.ExitCode}. Details are in the local agent startup log."
                        : $"The agent exited with code {process.ExitCode} before connecting.";
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            { logger.LogDebug(ex, "Could not observe the agent startup process"); }
        }
    }

    [RelayCommand]
    private async Task StartNormalOperationAsync()
    {
        if (!IsConnected || !AgentSafeMode) return;
        ModeSwitchStatus = "Restarting the agent in normal mode…";
        _automaticStartAttempted = true;
        try
        {
            var executable = AgentLauncher.FindExecutable();
            if (executable is null)
            {
                ModeSwitchStatus = "The matching agent executable is missing. Rebuild the deployment.";
                return;
            }
            var error = await ipcClient.UpdateUtilityAsync(new(Exit: true));
            if (error is not null)
            {
                ModeSwitchStatus = error;
                return;
            }

            for (var attempt = 0; attempt < 24 && AgentLauncher.IsRunning(); attempt++)
                await Task.Delay(250);
            if (AgentLauncher.IsRunning())
            {
                ModeSwitchStatus = "The Safe Mode agent did not exit. Use Stop and Start in PowerShell.";
                return;
            }

            ClearConnection();
            ConnectionPhase = "Starting";
            AgentDetails = "Waiting for the normal-mode agent to respond.";
            var startedUtc = DateTime.UtcNow;
            var process = AgentLauncher.Start(executable) ?? throw new InvalidOperationException("Windows did not start the agent.");
            _ = ObserveAgentStartupAsync(process, startedUtc);

            for (var attempt = 0; attempt < 8 && (!IsConnected || AgentSafeMode) && ConnectionPhase != "Error"; attempt++)
            {
                await Task.Delay(350);
                await RefreshAsync();
            }
            if (!IsConnected && ConnectionPhase != "Error")
            {
                ConnectionPhase = "Error";
                AgentDetails = "The normal-mode agent did not complete startup. Open Diagnostics for details.";
            }
            ModeSwitchStatus = AgentSafeMode ? "Another Safe Mode agent is running. Use Stop and Start in PowerShell." : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Could not restart the agent in normal mode");
            ModeSwitchStatus = "Windows could not start the agent. Open Diagnostics for details.";
            if (!IsConnected)
            {
                ConnectionPhase = "Error";
                AgentDetails = ex.Message;
            }
        }
    }

    [RelayCommand]
    private async Task ReconnectAgentAsync()
    {
        if (StartNormalOperationCommand.IsRunning) return;
        _automaticStartAttempted = true;
        ConnectionPhase = "Connecting";
        await RefreshAsync();
        if (IsConnected) return;
        if (!AgentLauncher.IsRunning()) AgentOutdated = false;
        if (!TryStartAgent()) return;
        for (int retry = 0; retry < 3 && !IsConnected && !AgentOutdated; retry++)
        {
            await Task.Delay(TimeSpan.FromSeconds(1 << retry));
            await RefreshAsync();
        }
        if (!IsConnected && !AgentOutdated && ConnectionPhase != "Error")
        {
            ConnectionPhase = "Error";
            AgentDetails = "The agent started without completing its handshake. Run the agent in PowerShell to see its startup error.";
        }
    }

    [RelayCommand]
    private async Task RestartAgentAsync()
    {
        if (ReconnectAgentCommand.IsRunning || StartNormalOperationCommand.IsRunning) return;
        if (_managedAgent || AgentSafeMode)
        {
            AgentDetails = "Use Stop and Start in the Veltrix recovery script to restart this deployment.";
            return;
        }
        _replacementAgent = null;
        if (IsConnected || AgentOutdated || AgentLauncher.IsRunning())
        {
            var error = await ipcClient.UpdateUtilityAsync(new(Exit: true));
            if (error is null)
            {
                for (var attempt = 0; attempt < 20 && AgentLauncher.IsRunning(); attempt++) await Task.Delay(250);
                if (AgentLauncher.IsRunning()) error = "The agent did not exit after acknowledging the restart.";
            }
            if (error is not null && AgentLauncher.IsRunning())
            {
                _replacementAgent = ipcClient.CommandAgent;
                ConnectionPhase = "Error";
                AgentDetails = _replacementAgent is not null
                    ? $"The running agent could not shut down normally. {error}"
                    : "Windows could not verify the running agent process. Exit it from its dashboard or Task Manager, then reconnect.";
                return;
            }
            ClearConnection();
            AgentOutdated = false;
        }
        await ReconnectAgentCommand.ExecuteAsync(null);
    }

    internal async Task ReplaceConfirmedAgentAsync()
    {
        if (_replacementAgent is not { } previous) return;
        _replacementAgent = null;
        try
        {
            await AgentLauncher.StopConfirmedAgentAsync(previous);
            ClearConnection();
            AgentOutdated = false;
            await ReconnectAgentCommand.ExecuteAsync(null);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException or OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not stop the verified agent process {AgentId}", previous.Id);
            ConnectionPhase = "Error";
            AgentDetails = "The agent could not be stopped. Close it in Task Manager in the same Windows session, then reconnect.";
        }
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        ServiceStatus? status = null;
        try
        {
            status = await ipcClient.GetStatusAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not refresh dashboard status");
        }

        if (status?.ProtocolVersion == AgentProtocol.CurrentVersion) Sample = status.SystemState;
        else if (!_liveConnected) Sample = null;
        Decision = status?.LatestDecision;
        if (status?.Live is { } live && (!_liveConnected || _liveStatus?.AgentInstance == live.AgentInstance))
            ApplyLiveStatus(live);
        else if (!_liveConnected)
        {
            if (status is not null) AgentOutdated = status.ProtocolVersion != AgentProtocol.CurrentVersion;
            ClearConnection();
            if (AgentOutdated && status is not null) AgentDetails = $"Agent protocol {status.ProtocolVersion}. This dashboard requires {AgentProtocol.CurrentVersion}.";
            else if (ConnectionPhase is "Connected" or "Connecting") ConnectionPhase = "Disconnected";
        }
        if (!_liveConnected && status?.Live is null)
        {
            BrightnessStatus = status?.BrightnessStatus;
            PowerStatus = $"Windows power · {status?.ActivePower ?? "Unavailable"}";
        }
        if (!_liveConnected && status?.Live is null)
            EnergySaverDetail = status?.EnergySaverResult is { } detail
                ? $"{DescribePreference(status.EnergySaverPreference)} · {detail}" : null;
        EnergySaverRule = status?.EnergySaverRule;
        await RefreshWindowsEnergySaverAsync();
    }

    public async Task RefreshWindowsEnergySaverAsync()
    {
        var version = ++_energySaverReadVersion;
        var native = await Veltrix.Core.Capabilities.Windows.WindowsEnergySaverStatus.ReadAsync(CancellationToken.None);
        if (version != _energySaverReadVersion) return;
        var fallback = IsConnected ? _liveStatus?.EnergySaver ?? Sample?.EnergySaverEnabled : null;
        ObserveEnergySaver(native ?? fallback, native.HasValue);
    }

    private void ObserveEnergySaver(bool? actual, bool native)
    {
        ActualEnergySaver = actual;
        if (actual is bool observed)
        {
            if (_lastObservedEnergySaver is bool previous && observed != previous && native == _lastEnergySaverReadingWasNative)
                notifications.ShowSuccess("Energy Saver", observed ? "Windows turned Energy Saver on." : "Windows turned Energy Saver off.");
            _lastObservedEnergySaver = observed;
            _lastEnergySaverReadingWasNative = native;
        }

    }

    private static string DescribePreference(EnergySaverPreference preference) => preference switch
    {
        EnergySaverPreference.AlwaysOn => "Always on",
        EnergySaverPreference.AlwaysOff => "Always off",
        EnergySaverPreference.Automatic => "Automatic",
        _ => "Windows managed"
    };

    private static double BarValue(double? value) => value is >= 0 and <= 100 ? value.Value : 0;
    private static string FormatPercent(double? value) => value is >= 0 and <= 100 ? $"{value:F0}%" : "—";
}

public sealed record AppliedControlRow(string Glyph, string Name, string Value);
