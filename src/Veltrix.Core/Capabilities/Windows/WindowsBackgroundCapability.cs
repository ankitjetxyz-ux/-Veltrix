namespace Veltrix.Core.Capabilities.Windows;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;

/// <summary>
/// Windows implementation of background process management.
/// </summary>
public sealed class WindowsBackgroundCapability : IBackgroundCapability
{
    private readonly ILogger<WindowsBackgroundCapability> _logger;
    private CapabilityAvailability _availability = CapabilityAvailability.Unknown;
    private bool _throttlingSupported = false;

    public string Id => nameof(IBackgroundCapability);
    public string Name => "Windows Background Process Management";
    public CapabilityAvailability Availability => _availability;
    public bool IsProcessThrottlingSupported => _throttlingSupported;

    public WindowsBackgroundCapability(ILogger<WindowsBackgroundCapability> logger)
    {
        _logger = logger;
    }

    public async Task RefreshAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        try
        {
            // Check if power throttling is supported (Windows 10 1903+)
            _throttlingSupported = CheckPowerThrottlingSupport();
            _availability = CapabilityAvailability.Supported;
            _logger.LogInformation("Background capability available, throttling: {Throttling}", _throttlingSupported);
        }
        catch (Exception ex)
        {
            _availability = CapabilityAvailability.Unavailable;
            _logger.LogWarning(ex, "Background capability unavailable");
        }
    }

    private bool CheckPowerThrottlingSupport()
    {
        // Power throttling requires Windows 10 1903+ (build 18362+)
        var version = Environment.OSVersion.Version;
        return version.Major > 10 || (version.Major == 10 && version.Build >= 18362);
    }

    public async Task<BackgroundPolicy> GetCurrentPolicyAsync(CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        // No system-wide background policy in Windows; we track our own
        return BackgroundPolicy.Normal;
    }

    public async Task<CapabilityResult> SetPolicyAsync(
        BackgroundPolicy policy,
        IReadOnlyList<int>? targetProcessIds = null,
        CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        if (!IsPolicySupported(policy))
        {
            return CapabilityResult.NotSupported;
        }

        try
        {
            var processes = targetProcessIds?.Any() == true
                ? targetProcessIds.Select(id => Process.GetProcessById(id)).Where(p => p != null).ToList()
                : await GetCandidateProcessesAsync(cancellationToken);

            foreach (var process in processes)
            {
                if (IsSystemCritical(process))
                {
                    _logger.LogDebug("Skipping system-critical process {Name} ({Id})", process.ProcessName, process.Id);
                    continue;
                }

                var result = policy switch
                {
                    BackgroundPolicy.Reduce => EnableThrottling(process),
                    BackgroundPolicy.Minimal => EnableThrottling(process),
                    BackgroundPolicy.Normal => DisableThrottling(process),
                    _ => CapabilityResult.InvalidParameter
                };

                if (result != CapabilityResult.Success)
                {
                    _logger.LogWarning("Failed to set throttling for {Name}: {Result}", process.ProcessName, result);
                }
            }

            return CapabilityResult.Success;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to set background policy {Policy}", policy);
            return CapabilityResult.UnknownError;
        }
    }

    public async Task<IReadOnlyList<BackgroundProcessInfo>> GetResourceHeavyProcessesAsync(
        double cpuThreshold = 5.0,
        double memoryThresholdMb = 100,
        CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        var result = new List<BackgroundProcessInfo>();

        try
        {
            var processes = Process.GetProcesses();
            foreach (var process in processes)
            {
                try
                {
                    if (process.Id <= 4) continue; // Skip system processes (0, 4)

                    var cpu = GetProcessCpuUsage(process);
                    var memoryMb = process.WorkingSet64 / (1024.0 * 1024.0);

                    if (cpu >= cpuThreshold || memoryMb >= memoryThresholdMb)
                    {
                        result.Add(new BackgroundProcessInfo(
                            ProcessId: process.Id,
                            ProcessName: process.ProcessName,
                            ExecutablePath: process.MainModule?.FileName,
                            CpuUsagePercent: cpu,
                            MemoryUsageBytes: process.WorkingSet64,
                            IsPowerThrottled: IsThrottled(process),
                            IsSystemCritical: IsSystemCritical(process)
                        ));
                    }
                }
                catch
                {
                    // Access denied or process exited
                }
                finally
                {
                    process.Dispose();
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to get resource-heavy processes");
        }

        return result.OrderByDescending(p => p.CpuUsagePercent).ToList();
    }

    public async Task<CapabilityResult> SetProcessThrottlingAsync(
        IReadOnlyList<int> processIds,
        bool enable,
        CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        if (!_throttlingSupported)
        {
            return CapabilityResult.NotSupported;
        }

        try
        {
            foreach (var pid in processIds)
            {
                try
                {
                    var process = Process.GetProcessById(pid);
                    if (IsSystemCritical(process))
                    {
                        _logger.LogWarning("Refusing to throttle system-critical process {Name}", process.ProcessName);
                        continue;
                    }

                    var result = enable ? EnableThrottling(process) : DisableThrottling(process);
                    if (result != CapabilityResult.Success)
                    {
                        return result;
                    }
                }
                catch (ArgumentException)
                {
                    // Process not found
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Failed to set throttling for PID {Pid}", pid);
                }
            }

            return CapabilityResult.Success;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to set process throttling");
            return CapabilityResult.UnknownError;
        }
    }

    public bool IsPolicySupported(BackgroundPolicy policy)
    {
        return policy switch
        {
            BackgroundPolicy.Normal => true,
            BackgroundPolicy.Reduce => _throttlingSupported,
            BackgroundPolicy.Minimal => _throttlingSupported,
            _ => false
        };
    }

    private CapabilityResult EnableThrottling(Process process)
    {
        if (!_throttlingSupported) return CapabilityResult.NotSupported;

        try
        {
            // Use PROCESS_POWER_THROTTLING_STATE via P/Invoke
            var state = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                StateMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED
            };

            var result = SetProcessInformation(
                process.Handle,
                PROCESS_INFORMATION_CLASS.ProcessPowerThrottling,
                ref state,
                Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());

            return result ? CapabilityResult.Success : CapabilityResult.UnknownError;
        }
        catch { return CapabilityResult.UnknownError; }
    }

    private CapabilityResult DisableThrottling(Process process)
    {
        if (!_throttlingSupported) return CapabilityResult.NotSupported;

        try
        {
            var state = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                StateMask = 0 // Disable throttling
            };

            var result = SetProcessInformation(
                process.Handle,
                PROCESS_INFORMATION_CLASS.ProcessPowerThrottling,
                ref state,
                Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());

            return result ? CapabilityResult.Success : CapabilityResult.UnknownError;
        }
        catch { return CapabilityResult.UnknownError; }
    }

    private bool IsThrottled(Process process)
    {
        if (!_throttlingSupported) return false;

        try
        {
            var state = new PROCESS_POWER_THROTTLING_STATE();
            uint returnLength = 0;
            var result = GetProcessInformation(
                process.Handle,
                PROCESS_INFORMATION_CLASS.ProcessPowerThrottling,
                ref state,
                (uint)Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>(),
                out returnLength);

            return result && (state.StateMask & PROCESS_POWER_THROTTLING_EXECUTION_SPEED) != 0;
        }
        catch { return false; }
    }

    private double GetProcessCpuUsage(Process process)
    {
        try
        {
            return process.TotalProcessorTime.TotalMilliseconds / Environment.ProcessorCount;
        }
        catch { return 0; }
    }

    private bool IsSystemCritical(Process process)
    {
        var criticalNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "system", "registry", "smss", "csrss", "wininit", "services",
            "lsass", "lsm", "svchost", "dwm", "explorer", "sihost",
            "taskhostw", "fontdrvhost", "memory compression"
        };
        return criticalNames.Contains(process.ProcessName);
    }

    private Task<List<Process>> GetCandidateProcessesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var candidates = new List<Process>();
        var processes = Process.GetProcesses();

        foreach (var process in processes)
        {
            try
            {
                if (process.Id <= 4) continue;
                if (IsSystemCritical(process)) continue;
                if (process.SessionId != Process.GetCurrentProcess().SessionId) continue;

                candidates.Add(process);
            }
            catch
            {
                process.Dispose();
            }
        }

        return Task.FromResult(candidates);
    }

    public CapabilityReport GetReport()
    {
        return new CapabilityReport(
            Id, Name, _availability,
            "Windows Process Power Throttling (Windows 10 1903+)",
            new Dictionary<string, object>
            {
                ["throttling_supported"] = _throttlingSupported,
                ["os_version"] = Environment.OSVersion.Version.ToString()
            });
    }

    // P/Invoke for Power Throttling
    private const int PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
    private const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;

    private enum PROCESS_INFORMATION_CLASS
    {
        ProcessPowerThrottling = 63
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(
        IntPtr hProcess,
        PROCESS_INFORMATION_CLASS processInformationClass,
        ref PROCESS_POWER_THROTTLING_STATE processInformation,
        int processInformationSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessInformation(
        IntPtr hProcess,
        PROCESS_INFORMATION_CLASS processInformationClass,
        ref PROCESS_POWER_THROTTLING_STATE processInformation,
        uint processInformationSize,
        out uint returnLength);
}