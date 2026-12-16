namespace Veltrix.UI.Services;

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

/// <summary>
/// Hosted service that maintains IPC connection to the background service.
/// </summary>
public sealed class IpcConnectionService : BackgroundService
{
    private readonly IIpcClient _ipcClient;
    private readonly ILogger<IpcConnectionService> _logger;
    private readonly TimeSpan _retryInterval = TimeSpan.FromSeconds(5);

    public IpcConnectionService(IIpcClient ipcClient, ILogger<IpcConnectionService> logger)
    {
        _ipcClient = ipcClient;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("IPC connection service started");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _ipcClient.ConnectAsync(stoppingToken);
                _logger.LogInformation("Successfully connected to background service");

                // Wait for disconnection
                var tcs = new TaskCompletionSource<bool>();
                EventHandler<bool> handler = (_, connected) =>
                {
                    if (!connected) tcs.TrySetResult(true);
                };
                _ipcClient.ConnectionChanged += handler;

                try
                {
                    await tcs.Task.WaitAsync(stoppingToken);
                }
                finally
                {
                    _ipcClient.ConnectionChanged -= handler;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Connection failed, retrying in {Interval}", _retryInterval);
            }

            try
            {
                await Task.Delay(_retryInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        _logger.LogInformation("IPC connection service stopped");
    }
}