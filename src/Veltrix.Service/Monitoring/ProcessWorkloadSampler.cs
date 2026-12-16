namespace Veltrix.Service.Monitoring;

using System.ComponentModel;
using System.Diagnostics;
using Veltrix.Core.Models;

internal sealed class ProcessWorkloadSampler
{
    private readonly int _sessionId;
    private Dictionary<int, ProcessSample> _previous = new();
    private long? _lastTimestamp;

    public ProcessWorkloadSampler()
    {
        using var process = Process.GetCurrentProcess();
        _sessionId = process.SessionId;
    }

    public IReadOnlyList<ConcurrentWorkload> Sample(int foregroundPid, CancellationToken cancellationToken)
    {
        var timestamp = Stopwatch.GetTimestamp();
        var elapsed = _lastTimestamp is long last ? Stopwatch.GetElapsedTime(last, timestamp).TotalSeconds : 0;
        var current = new Dictionary<int, ProcessSample>();
        var workloads = new List<ConcurrentWorkload>();
        var processes = Process.GetProcesses();
        try
        {
            foreach (var process in processes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (process.Id == Environment.ProcessId || process.SessionId != _sessionId)
                        continue;

                    var start = process.StartTime;
                    var cpu = process.TotalProcessorTime.TotalSeconds;
                    var usage = elapsed > 0 && _previous.TryGetValue(process.Id, out var prior) && prior.Start == start
                        ? Math.Max(0, 100 * (cpu - prior.CpuSeconds) / elapsed)
                        : 0;
                    current.Add(process.Id, new ProcessSample(start, cpu, usage));

                    if (process.Id != foregroundPid && usage >= 25 && priorUsage(process.Id, start) >= 25 &&
                        !process.ProcessName.Equals("Veltrix.UI", StringComparison.OrdinalIgnoreCase))
                        workloads.Add(new ConcurrentWorkload(process.Id, process.ProcessName, usage));
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or UnauthorizedAccessException)
                {
                    // Processes may exit or be protected while sampling.
                }
            }
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }

        _previous = current;
        _lastTimestamp = timestamp;
        return workloads;

        double priorUsage(int pid, DateTime start) =>
            _previous.TryGetValue(pid, out var previous) && previous.Start == start ? previous.Usage : 0;
    }

    private sealed record ProcessSample(DateTime Start, double CpuSeconds, double Usage);
}
