namespace Veltrix.Core.Capabilities.Windows;

using System.Runtime.InteropServices;

// Keep one query so rate counters retain their previous sample across monitoring cycles.
internal sealed class WindowsGpuCounter : IDisposable
{
    private const uint MoreData = 0x800007D2;
    private const uint AccessDenied = 0xC0000BDB;
    private const uint FormatDouble = 0x00000200;
    private readonly object _gate = new();
    private IntPtr _query;
    private IntPtr _counter;
    private DateTimeOffset _retryAfter;
    private bool _hasBaseline;
    private bool _disposed;

    public (double? Usage, string Status, int[] VideoDecodeProcesses) Read()
    {
        lock (_gate)
        {
            if (_disposed)
                return (null, "GPU collector stopped.", []);
            if (_query == IntPtr.Zero && DateTimeOffset.UtcNow < _retryAfter)
                return (null, _status, []);
            if (_query == IntPtr.Zero)
            {
                var result = PdhOpenQueryW(null, IntPtr.Zero, out _query);
                if (result == 0)
                    result = PdhAddEnglishCounterW(_query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _counter);
                if (result != 0)
                {
                    CloseQuery();
                    _retryAfter = DateTimeOffset.UtcNow.AddSeconds(30);
                    return (null, _status = DescribeFailure(result), []);
                }
            }

            var collect = PdhCollectQueryData(_query);
            if (collect != 0)
            {
                CloseQuery();
                _retryAfter = DateTimeOffset.UtcNow.AddSeconds(15);
                return (null, _status = DescribeFailure(collect), []);
            }

            if (!_hasBaseline)
            {
                _hasBaseline = true;
                return (null, "Waiting for the next GPU sample.", []);
            }

            uint size = 0;
            var status = PdhGetFormattedCounterArrayW(_counter, FormatDouble, ref size, out _, IntPtr.Zero);
            if (status != MoreData || size is 0 or > 8_388_608)
                return (null, DescribeFailure(status), []);

            var buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                status = PdhGetFormattedCounterArrayW(_counter, FormatDouble, ref size, out var count, buffer);
                if (status != 0)
                    return (null, DescribeFailure(status), []);

                var totals = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                var decoding = new HashSet<int>();
                var stride = Marshal.SizeOf<CounterItem>();
                for (var i = 0; i < count && (long)(i + 1) * stride <= size; i++)
                {
                    var item = Marshal.PtrToStructure<CounterItem>(IntPtr.Add(buffer, i * stride));
                    if (item.Status > 1 || !double.IsFinite(item.Value) || item.Value < 0)
                        continue;

                    var name = Marshal.PtrToStringUni(item.Name);
                    var start = name?.IndexOf("luid_", StringComparison.OrdinalIgnoreCase) ?? -1;
                    if (name is null || start < 0) continue;

                    if (item.Value > 0.1 && name.StartsWith("pid_", StringComparison.OrdinalIgnoreCase) &&
                        name.Contains("engtype_VideoDecode", StringComparison.OrdinalIgnoreCase) &&
                        start > 5 && int.TryParse(name.AsSpan(4, start - 5), out var pid))
                    {
                        decoding.Add(pid);
                    }

                    // Sum process samples for the same adapter and engine, then report the busiest engine.
                    var engine = name[start..];
                    var duplicateSuffix = engine.LastIndexOf('#');
                    if (duplicateSuffix >= 0) engine = engine[..duplicateSuffix];
                    totals[engine] = totals.GetValueOrDefault(engine) + item.Value;
                }

                return totals.Count > 0
                    ? (Math.Clamp(totals.Values.Max(), 0, 100), "Busiest GPU engine", decoding.ToArray())
                    : (null, "Windows has not returned a usable GPU engine sample.", []);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    private string _status = "Waiting for GPU telemetry.";

    private static string DescribeFailure(uint status) => status == 5 || status == AccessDenied
        ? "Windows denied access to GPU performance counters."
        : $"GPU engine counters did not return a sample (0x{status:X8}).";

    private void CloseQuery()
    {
        if (_query != IntPtr.Zero)
            PdhCloseQuery(_query);
        _query = IntPtr.Zero;
        _counter = IntPtr.Zero;
        _hasBaseline = false;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            CloseQuery();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem
    {
        public IntPtr Name;
        public uint Status;
        public double Value;
    }

    [DllImport("pdh.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? source, IntPtr data, out IntPtr query);

    [DllImport("pdh.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr data, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size,
        out uint count, IntPtr buffer);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);
}
