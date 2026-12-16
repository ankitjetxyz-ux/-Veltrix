namespace Veltrix.Service.Monitoring;

using System.Runtime.InteropServices;
using Veltrix.Core.Models;

internal static class WindowsDisplayModes
{
    internal static HardwareDevice Describe(string device, string bounds)
    {
        var current = Mode.Create();
        var active = EnumDisplaySettings(device, -1, ref current)
            ? $"{current.Width} × {current.Height} · {current.RefreshRate} Hz" : bounds;
        var modes = new Dictionary<(uint Width, uint Height), SortedSet<uint>>();
        for (var index = 0; index < 1024; index++)
        {
            var mode = Mode.Create();
            if (!EnumDisplaySettings(device, index, ref mode)) break;
            if (mode.BitsPerPel != 32 || mode.RefreshRate < 10) continue;
            if (!modes.TryGetValue((mode.Width, mode.Height), out var frequencies))
                modes[(mode.Width, mode.Height)] = frequencies = [];
            frequencies.Add(mode.RefreshRate);
        }
        var supported = modes.OrderByDescending(mode => (long)mode.Key.Width * mode.Key.Height)
            .Select(mode => $"{mode.Key.Width} × {mode.Key.Height} at {string.Join("/", mode.Value)} Hz");
        return new("Display", device, modes.Count == 0 ? active : $"{active}. Supported modes: {string.Join(", ", supported)}.");
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Mode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public ushort Spec, DriverVersion, Size, DriverExtra;
        public uint Fields;
        public int X, Y;
        public uint Orientation, FixedOutput;
        public short Color, Duplex, YResolution, Option, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Form;
        public ushort LogPixels;
        public uint BitsPerPel, Width, Height, Flags, RefreshRate, IcmMethod, IcmIntent, MediaType, DitherType,
            Reserved1, Reserved2, PanningWidth, PanningHeight;

        public static Mode Create() => new() { Size = (ushort)Marshal.SizeOf<Mode>(), DeviceName = "", Form = "" };
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string device, int mode, ref Mode displayMode);
}

