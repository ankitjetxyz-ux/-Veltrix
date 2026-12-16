namespace Veltrix.Service.Monitoring;

using System.Runtime.InteropServices;

internal static class ProcessTree
{
    public static IReadOnlySet<int> DescendantsOf(int processId)
    {
        var descendants = new HashSet<int>();
        if (processId <= 0) return descendants;

        var snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot == new IntPtr(-1)) return descendants;

        try
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>(), Executable = "" };
            if (!Process32FirstW(snapshot, ref entry)) return descendants;

            var children = new Dictionary<int, List<int>>();
            do
            {
                if (!children.TryGetValue(entry.ParentId, out var group))
                    children.Add(entry.ParentId, group = new List<int>());
                group.Add(entry.ProcessId);
            } while (Process32NextW(snapshot, ref entry));

            var queue = new Queue<int>();
            queue.Enqueue(processId);
            while (queue.TryDequeue(out var parent))
            {
                if (!children.TryGetValue(parent, out var group)) continue;
                foreach (var child in group)
                    if (child != processId && descendants.Add(child)) queue.Enqueue(child);
            }
            return descendants;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public int ProcessId;
        public UIntPtr Heap;
        public uint Module;
        public uint ThreadCount;
        public int ParentId;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Executable;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
