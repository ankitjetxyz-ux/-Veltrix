namespace Veltrix.UI.Services;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

/// <summary>
/// Background service for managing optimization decisions and applying them
/// based on detected activity.
/// </summary>
public sealed class DashboardService : BackgroundService
{
    private readonly ITelemetryCapability _telemetry;
    private readonly ActivityDetector _detector;
    private readonly IDecisionEngine _decisionEngine;
    private readonly ICapabilityRegistry _capabilities;
    private readonly IPreferencesService _prefsService;
    private readonly IAuditLogger _auditLogger;
    private readonly INotificationService _notifications;
    private readonly ILogger<DashboardService> _logger;

    private UserPreferences _preferences = UserPreferences.Default;
    private OptimizationAction? _lastAppliedAction;

    public DashboardService(
        ITelemetryCapability telemetry,
        ActivityDetector detector,
        IDecisionEngine decisionEngine,
        ICapabilityRegistry capabilities,
        IPreferencesService prefsService,
        IAuditLogger auditLogger,
        INotificationService notifications,
        ILogger<DashboardService> logger)
    {
        _telemetry = telemetry;
        _detector = detector;
        _decisionEngine = decisionEngine;
        _capabilities = capabilities;
        _prefsService = prefsService;
        _auditLogger = auditLogger;
        _notifications = notifications;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Dashboard optimization service started");

        // Load preferences
        _preferences = await _prefsService.CurrentPreferences;

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await timer.WaitForNextTickAsync(stoppingToken);
                await RunOptimizationCycleAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in optimization cycle");
            }
        }

        _logger.LogInformation("Dashboard optimization service stopped");
    }

    private async Task RunOptimizationCycleAsync(CancellationToken cancellationToken)
    {
        // Collect system state
        var systemState = await _telemetry.CollectAsync(cancellationToken);

        // Detect activity
        var activityContext = await _detector.DetectAsync(cancellationToken);

        // Evaluate decision
        var decision = await _decisionEngine.EvaluateAsync(activityContext, systemState, _preferences, cancellationToken);

        // Log the decision
        var auditEntry = decision.ShouldAct && decision.Action != null
            ? AuditEntry.ForApplied(decision.Action, activityContext, systemState, decision, CapabilityResult.Success, TimeSpan.Zero)
            : AuditEntry.ForSkipped(activityContext, systemState, decision);

        await _auditLogger.LogAsync(auditEntry);

        // Apply action if needed
        if (decision.ShouldAct && decision.Action is { } action)
        {
            await ApplyActionWithFeedbackAsync(action, auditEntry);
        }
    }

    private async Task ApplyActionWithFeedbackAsync(OptimizationAction action, AuditEntry auditEntry)
    {
        try
        {
            // Apply the action via IPC
            var result = await ApplyActionAsync(action);

            if (result == CapabilityResult.Success)
            {
                _logger.LogInformation("Applied optimization: {Action}", action.ActionType);
                _notifications.ShowSuccess("Optimization Applied", $"{action.Description} was applied successfully");
            }
            else
            {
                _logger.LogWarning("Failed to apply optimization: {Result}", result);
                _notifications.ShowError("Optimization Failed", $"Could not apply {action.ActionType}: {result}");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception during optimization action");
            _notifications.ShowError("Optimization Error", ex.Message);
        }
    }

    private async Task<CapabilityResult> ApplyActionAsync(OptimizationAction action)
    {
        // Use IPC client to apply action to background service
        // This will be implemented when IPC is fully set up
        _logger.LogDebug("Apply action: {ActionType}", action.ActionType);
        return CapabilityResult.NotSupported;
    }
}