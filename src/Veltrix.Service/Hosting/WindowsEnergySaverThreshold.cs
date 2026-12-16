namespace Veltrix.Service.Hosting;

using System.Runtime.InteropServices;
using Veltrix.Core.Models;

internal static class WindowsEnergySaverThreshold
{
    private static readonly Guid Subgroup = new("de830923-a562-41af-a086-e3a2c6bad2da");
    private static readonly Guid Threshold = new("e69653ca-cf7f-4f05-aa73-cb833fa90ad4");

    public static uint Read(Guid scheme, PowerSource source, out uint value) => source == PowerSource.AC
        ? PowerReadACValueIndex(IntPtr.Zero, scheme, Subgroup, Threshold, out value)
        : PowerReadDCValueIndex(IntPtr.Zero, scheme, Subgroup, Threshold, out value);

    public static uint Write(Guid scheme, PowerSource source, uint value) => source == PowerSource.AC
        ? PowerWriteACValueIndex(IntPtr.Zero, scheme, Subgroup, Threshold, value)
        : PowerWriteDCValueIndex(IntPtr.Zero, scheme, Subgroup, Threshold, value);

    [DllImport("PowrProf.dll")]
    private static extern uint PowerReadACValueIndex(IntPtr root, in Guid scheme, in Guid subgroup, in Guid setting, out uint value);
    [DllImport("PowrProf.dll")]
    private static extern uint PowerReadDCValueIndex(IntPtr root, in Guid scheme, in Guid subgroup, in Guid setting, out uint value);
    [DllImport("PowrProf.dll")]
    private static extern uint PowerWriteACValueIndex(IntPtr root, in Guid scheme, in Guid subgroup, in Guid setting, uint value);
    [DllImport("PowrProf.dll")]
    private static extern uint PowerWriteDCValueIndex(IntPtr root, in Guid scheme, in Guid subgroup, in Guid setting, uint value);
}

internal interface IBatteryEnergySaverSettings
{
    Guid? GetActiveScheme();
    uint Read(Guid scheme, out uint value);
    string? Write(Guid scheme, uint value);
}

internal sealed class WindowsBatteryEnergySaverSettings(
    Veltrix.Core.Capabilities.Windows.WindowsPowerPolicyCapability power) : IBatteryEnergySaverSettings
{
    public Guid? GetActiveScheme() => power.GetActivePowerScheme();

    public uint Read(Guid scheme, out uint value) => WindowsEnergySaverThreshold.Read(scheme, PowerSource.Battery, out value);

    public string? Write(Guid scheme, uint value)
    {
        var error = WindowsEnergySaverThreshold.Write(scheme, PowerSource.Battery, value);
        if (error == 5) return "Access denied by the Windows battery threshold policy (error 5).";
        if (error != 0) return $"Windows rejected the battery threshold (error {error}).";
        if (GetActiveScheme() == scheme && power.SetActiveScheme(scheme, out var activateCode) != CapabilityResult.Success)
        {
            if (activateCode == 5) return "Access denied when reloading the Windows power plan (error 5).";
            return $"Windows could not reload the power plan (error {activateCode?.ToString() ?? "unavailable"}).";
        }

        var read = Read(scheme, out var current);
        return read == 0 && current == value ? null : $"Windows did not confirm the battery threshold (error {read}).";
    }
}
