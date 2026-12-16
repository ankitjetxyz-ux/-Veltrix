namespace Veltrix.Core.Capabilities.Windows;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

/// <summary>
/// Windows implementation of telemetry collection using Win32.
/// </summary>
public sealed class WindowsTelemetryCapability : ITelemetryCapability, IDisposable
{
    private readonly ILogger<WindowsTelemetryCapability> _logger;
    private readonly WindowsGpuCounter _gpu = new();
    private readonly object _cpuLock = new();
    private (ulong Idle, ulong Total)? _previousCpu;
    private PerformanceCounter? _diskCounter;
    private DateTimeOffset _nextDiskAttempt;
    private (long Timestamp, Dictionary<string, long> Bytes)? _previousNetwork;

    private CapabilityAvailability _availability = CapabilityAvailability.Unknown;

    public string Id => nameof(ITelemetryCapability);
    public string Name => "Windows System Telemetry";
    public CapabilityAvailability Availability => _availability;

    public WindowsTelemetryCapability(ILogger<WindowsTelemetryCapability> logger)
    {
        _logger = logger;


    }

    public Task RefreshAvailabilityAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _availability = GetSystemTimes(out _, out _, out _)
            ? CapabilityAvailability.Supported
            : CapabilityAvailability.Unavailable;
        return Task.CompletedTask;
    }

    public async Task<SystemState> CollectAsync(CancellationToken cancellationToken = default)
    {
        var cpu = await GetCpuUsageAsync(cancellationToken);
        var gpu = _gpu.Read();
        var memory = ReadMemory();
        var battery = await GetBatteryInfoAsync(cancellationToken);
        var thermal = await GetThermalStateAsync(cancellationToken);


        return new SystemState
        {
            CpuUsagePercent = cpu,
            GpuUsagePercent = gpu.Usage,
            GpuStatus = gpu.Status,
            DiskBytesPerSecond = ReadDiskRate(),
            NetworkBytesPerSecond = ReadNetworkRate(),
            VideoDecodeProcesses = gpu.VideoDecodeProcesses,
            MemoryPressurePercent = memory.dwMemoryLoad,
            BatteryPercent = battery.PercentRemaining,
            IsBatteryCharging = battery.IsCharging,
            EnergySaverEnabled = battery.EnergySaverEnabled,
            PowerSource = battery.PowerSource,
            ThermalState = thermal,
            IdleTime = GetIdleTime(),
            Timestamp = DateTimeOffset.UtcNow,
            TotalMemoryBytes = (long)memory.ullTotalPhys,
            AvailableMemoryBytes = (long)memory.ullAvailPhys
        };
    }

    public async Task<double> GetCpuUsageAsync(CancellationToken cancellationToken = default)
    {
        double? ReadUsage()
        {
            lock (_cpuLock)
            {
                if (!GetSystemTimes(out var idle, out var kernel, out var user))
                    return -1;
                var total = kernel + user;
                var prior = _previousCpu;
                _previousCpu = (idle, total);
                if (prior is not { } baseline || total <= baseline.Total || idle < baseline.Idle)
                    return null;

                return Math.Clamp(100 * (1 - (double)(idle - baseline.Idle) / (total - baseline.Total)), 0, 100);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (ReadUsage() is double value) return value;

        await Task.Delay(100, cancellationToken);
        return ReadUsage() ?? -1;
    }

    public Task<double?> GetGpuUsageAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_gpu.Read().Usage);
    }

    public void Dispose()
    {
        _gpu.Dispose();
        _diskCounter?.Dispose();
    }

    private double? ReadDiskRate()
    {
        if (DateTimeOffset.UtcNow < _nextDiskAttempt) return null;
        try
        {
            bool ready = _diskCounter is not null;
            _diskCounter ??= new PerformanceCounter("PhysicalDisk", "Disk Bytes/sec", "_Total", readOnly: true);
            var bytes = _diskCounter.NextValue();
            return ready && float.IsFinite(bytes) && bytes >= 0 ? bytes : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException or ArgumentException)
        {
            _diskCounter?.Dispose();
            _diskCounter = null;
            _nextDiskAttempt = DateTimeOffset.UtcNow.AddMinutes(1);
            _logger.LogDebug(ex, "Disk throughput counter unavailable");
            return null;
        }
    }

    private double? ReadNetworkRate()
    {
        try
        {
            var samples = new Dictionary<string, long>();
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;
                var stats = adapter.GetIPStatistics();
                samples[adapter.Id] = stats.BytesReceived + stats.BytesSent;
            }
            var now = Stopwatch.GetTimestamp();
            var previous = _previousNetwork;
            _previousNetwork = (now, samples);
            if (previous is not { } prior || samples.Count == 0 || samples.Count != prior.Bytes.Count) return null;
            long delta = 0;
            foreach (var (id, bytes) in samples)
            {
                if (!prior.Bytes.TryGetValue(id, out var last) || bytes < last) return null;
                delta += bytes - last;
            }
            var elapsed = Stopwatch.GetElapsedTime(prior.Timestamp, now).TotalSeconds;
            return elapsed > 0 ? delta / elapsed : null;
        }
        catch (NetworkInformationException)
        {
            _previousNetwork = null;
            return null;
        }
    }

    public Task<double> GetMemoryPressureAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<double>(ReadMemory().dwMemoryLoad);

    public Task<BatteryInfo> GetBatteryInfoAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!GetSystemPowerStatus(out var status))
            return Task.FromResult(new BatteryInfo(-1, PowerSource.Unknown, false, null, null, null));

        var source = status.ACLineStatus switch
        {
            0 => PowerSource.Battery,
            1 => PowerSource.AC,
            _ => PowerSource.Unknown
        };
        return Task.FromResult(new BatteryInfo(
            status.BatteryLifePercent <= 100 ? status.BatteryLifePercent : -1,
            source,
            status.BatteryFlag != byte.MaxValue && (status.BatteryFlag & 8) != 0,
            status.BatteryLifeTime == uint.MaxValue ? null : TimeSpan.FromSeconds(status.BatteryLifeTime),
            null, null,
            EnergySaverEnabled: WindowsEnergySaverStatus.ReadSystemState(status.SystemStatusFlag)));
    }

    public Task<ThermalState> GetThermalStateAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(ThermalState.Unknown);

    public Task<ForegroundInfo> GetForegroundInfoAsync(CancellationToken cancellationToken = default) =>
        GetForegroundInfoAsync(UserPreferences.Default.Privacy, cancellationToken);

    public async Task<ForegroundInfo> GetForegroundInfoAsync(PrivacyPreferences privacy, CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero)
            {
                return new ForegroundInfo(0, "Unknown", "", null, null, DateTimeOffset.UtcNow);
            }

            GetWindowThreadProcessId(hwnd, out var pid);
            using var process = Process.GetProcessById((int)pid);

            string? windowTitle = null;
            if (privacy.CollectWindowTitles)
            {
                var sb = new System.Text.StringBuilder(256);
                GetWindowText(hwnd, sb, sb.Capacity);
                windowTitle = sb.ToString();
            }

            string? commandLine = null;
            if (privacy.CollectCommandLines)
            {
                commandLine = GetProcessCommandLine(process);
            }

            return new ForegroundInfo(
                ProcessId: process.Id,
                ProcessName: process.ProcessName,
                ExecutablePath: "",
                WindowTitle: windowTitle,
                CommandLine: commandLine,
                StartTime: process.StartTime
            );
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to get foreground info");
            return new ForegroundInfo(0, "Unknown", "", null, null, DateTimeOffset.UtcNow);
        }
    }

    public static TimeSpan GetIdleTime()
    {
        try
        {
            var li = new LASTINPUTINFO { cbSize = checked((uint)Marshal.SizeOf<LASTINPUTINFO>()) };
            if (GetLastInputInfo(ref li))
            {
                var idleMs = unchecked((uint)Environment.TickCount - li.dwTime);
                return TimeSpan.FromMilliseconds(idleMs);
            }
        }
        catch { }
        return TimeSpan.Zero;
    }

    private static MEMORYSTATUSEX ReadMemory()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return GlobalMemoryStatusEx(ref status) ? status : default;
    }



    private string? GetProcessCommandLine(Process process)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                $"SELECT CommandLine FROM Win32_Process WHERE ProcessId = {process.Id}");
            foreach (ManagementObject obj in searcher.Get())
            {
                return obj["CommandLine"]?.ToString();
            }
        }
        catch { }
        return null;
    }

    public CapabilityReport GetReport()
    {
        return new CapabilityReport(
            Id, Name, _availability,
            "Win32 system and session telemetry",
            new Dictionary<string, object>
            {
                ["cpu_timing"] = _availability == CapabilityAvailability.Supported,
                ["gpu_counter_source"] = "Windows GPU Engine performance counters",
                ["system_power_status"] = true,
                ["thermal_sensor"] = false,
                ["foreground_detection"] = true
            });
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    // P/Invoke declarations
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
    private static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder lpString, int nMaxCount);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto, SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Auto)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

}
