namespace Veltrix.Core.Capabilities.Windows;

using System.Runtime.InteropServices;

public sealed class WindowsEnergySaverStatus
{
    private static readonly Guid EnergySaverGuid = new("550e8400-e29b-41d4-a716-446655440000");
    private static readonly Guid BatterySaverGuid = new("e00958c0-c213-4ace-ac77-fecced2eeea5");
    private static readonly Guid PowerSourceGuid = new("5d3e9a59-e9d5-4b00-a6bd-ff34ff516548");
    private static readonly Guid BatteryPercentGuid = new("a7ad8041-b45a-4cae-87a3-eecbb468a9e1");
    private static readonly Guid SessionPresenceGuid = new("3c0f4548-c03f-4c4d-b9f2-237ede686376");
    private static readonly Lazy<WindowsEnergySaverStatus> Instance = new(() => new());
    private const uint DeviceNotifyCallback = 2;
    private const uint PowerSettingChange = 0x8013;
    private const uint ResumeAutomatic = 0x0012;
    private readonly NotificationCallback _callback;
    private int _energySaver = -1;
    private int _batterySaver = -1;
    private event Action? Changed;

    private WindowsEnergySaverStatus()
    {
        // Keep the callback rooted for the process lifetime.
        _callback = Receive;
        var parameters = new SubscribeParameters
        {
            Callback = Marshal.GetFunctionPointerForDelegate(_callback)
        };
        if (IsModernWindows)
            _ = PowerSettingRegisterNotification(EnergySaverGuid, DeviceNotifyCallback, parameters, out _);
        _ = PowerSettingRegisterNotification(BatterySaverGuid, DeviceNotifyCallback, parameters, out _);
        _ = PowerSettingRegisterNotification(PowerSourceGuid, DeviceNotifyCallback, parameters, out _);
        _ = PowerSettingRegisterNotification(BatteryPercentGuid, DeviceNotifyCallback, parameters, out _);
        _ = PowerSettingRegisterNotification(SessionPresenceGuid, DeviceNotifyCallback, parameters, out _);
        _ = PowerRegisterSuspendResumeNotification(DeviceNotifyCallback, parameters, out _);
    }

    public static bool IsModernWindows => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100);

    public static IDisposable Observe(Action changed)
    {
        var monitor = Instance.Value;
        monitor.Changed += changed;
        return new Subscription(monitor, changed);
    }

    public static Task<bool?> ReadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var monitor = Instance.Value;
        bool? observed = ReadModern(monitor) ?? (Volatile.Read(ref monitor._batterySaver) switch
        {
            0 => false,
            1 => true,
            _ => null
        });
        return Task.FromResult(observed);
    }

    internal static bool? ReadSystemState(byte systemStatusFlag) => ReadModern(Instance.Value) ??
        (systemStatusFlag is 0 or 1 ? systemStatusFlag == 1 : null);

    private static bool? ReadModern(WindowsEnergySaverStatus monitor) => Volatile.Read(ref monitor._energySaver) switch
    {
        0 => false,
        1 or 2 => true,
        _ => null
    };

    private uint Receive(IntPtr context, uint type, IntPtr setting)
    {
        if (type == PowerSettingChange && setting != IntPtr.Zero && Marshal.ReadInt32(setting, 16) >= sizeof(int))
        {
            var guid = Marshal.PtrToStructure<Guid>(setting);
            if (guid == EnergySaverGuid) Volatile.Write(ref _energySaver, Marshal.ReadInt32(setting, 20));
            else if (guid == BatterySaverGuid) Volatile.Write(ref _batterySaver, Marshal.ReadInt32(setting, 20));
            PublishChange();
        }
        else if (type == ResumeAutomatic)
            PublishChange();
        return 0;
    }

    private void PublishChange()
    {
        if (Changed is not { } changed) return;
        foreach (Action handler in changed.GetInvocationList())
        {
            try { handler(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }
    }

    private sealed class Subscription(WindowsEnergySaverStatus monitor, Action handler) : IDisposable
    {
        public void Dispose() => monitor.Changed -= handler;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint NotificationCallback(IntPtr context, uint eventType, IntPtr setting);

    [StructLayout(LayoutKind.Sequential)]
    private struct SubscribeParameters
    {
        public IntPtr Callback;
        public IntPtr Context;
    }

    [DllImport("PowrProf.dll")]
    private static extern uint PowerSettingRegisterNotification(in Guid setting, uint flags,
        in SubscribeParameters recipient, out IntPtr registration);

    [DllImport("PowrProf.dll")]
    private static extern uint PowerRegisterSuspendResumeNotification(uint flags,
        in SubscribeParameters recipient, out IntPtr registration);
}
