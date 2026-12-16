namespace Veltrix.Service.Hosting;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Veltrix.Service.Monitoring;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

/// <summary>
/// Initializes and periodically refreshes all capabilities.
/// </summary>
public sealed class CapabilityInitializationService : BackgroundService
{
    private readonly ICapabilityRegistry _registry;
    private readonly ILogger<CapabilityInitializationService> _logger;
    private readonly ApplicationAutomation _automation;
    private readonly TimeSpan _refreshInterval = TimeSpan.FromMinutes(5);

    public CapabilityInitializationService(ICapabilityRegistry registry, ApplicationAutomation automation,
        ILogger<CapabilityInitializationService> logger)
    {
        _registry = registry;
        _logger = logger;
        _automation = automation;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        _logger.LogInformation("Capability initialization service started");

        using var timer = new PeriodicTimer(_refreshInterval);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (_automation.Utility.Mode != UtilityMode.Disabled)
                {
                    await _registry.RefreshAllAsync(stoppingToken);
                    LogCapabilityReport();
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error refreshing capabilities");
            }
            if (!await timer.WaitForNextTickAsync(stoppingToken)) break;
        }

        _logger.LogInformation("Capability initialization service stopped");
    }

    private void LogCapabilityReport()
    {
        var report = _registry.GenerateReport();
        _logger.LogDebug("Capability report: {Summary}", report.Summary);
        foreach (var cap in report.Capabilities)
        {
            _logger.LogDebug("  {Name}: {Availability} - {Details}", cap.Name, cap.Availability, cap.Details);
        }
    }
}
