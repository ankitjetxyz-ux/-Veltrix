namespace Veltrix.Core.Interfaces;

using Veltrix.Core.Models;

/// <summary>
/// Capability for managing background process behavior.
/// </summary>
public interface IBackgroundCapability : ICapability
{
    /// <summary>Gets the current background policy.</summary>
    Task<BackgroundPolicy> GetCurrentPolicyAsync(CancellationToken cancellationToken = default);

    /// <summary>Sets the background policy.</summary>
    Task<CapabilityResult> SetPolicyAsync(
        BackgroundPolicy policy,
        IReadOnlyList<int>? targetProcessIds = null,
        CancellationToken cancellationToken = default);

    /// <summary>Identifies resource-heavy background processes.</summary>
    Task<IReadOnlyList<BackgroundProcessInfo>> GetResourceHeavyProcessesAsync(
        double cpuThreshold = 5.0,
        double memoryThresholdMb = 100,
        CancellationToken cancellationToken = default);

    /// <summary>Enables or disables power throttling for specific processes.</summary>
    Task<CapabilityResult> SetProcessThrottlingAsync(
        IReadOnlyList<int> processIds,
        bool enable,
        CancellationToken cancellationToken = default);

    /// <summary>Checks if a background policy is supported.</summary>
    bool IsPolicySupported(BackgroundPolicy policy);

    /// <summary>Checks if per-process power throttling is supported.</summary>
    bool IsProcessThrottlingSupported { get; }
}

/// <summary>
/// Information about a background process.
/// </summary>
public sealed record BackgroundProcessInfo(
    int ProcessId,
    string ProcessName,
    string? ExecutablePath,
    double CpuUsagePercent,
    long MemoryUsageBytes,
    bool IsPowerThrottled,
    bool IsSystemCritical
);