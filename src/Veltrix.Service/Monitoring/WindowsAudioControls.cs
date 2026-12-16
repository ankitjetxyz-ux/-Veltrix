namespace Veltrix.Service.Monitoring;

using System.Runtime.InteropServices;
using Veltrix.Core.Models;
using static Veltrix.Core.Models.SystemControlIds;

internal sealed class WindowsAudioControls(WindowsApplications applications) : IApplicationControlProvider
{
    private const int Multimedia = 1;
    private const int Active = 1;
    private static readonly Guid SessionManagerId = typeof(IAudioSessionManager2).GUID;
    private static readonly Guid EndpointVolumeId = typeof(IAudioEndpointVolume).GUID;

    public bool Handles(string id) => id.StartsWith("audio.", StringComparison.Ordinal);

    internal IDisposable? ObserveEndpoints(Action changed)
    {
        IMMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = CreateEnumerator();
            var listener = new AudioEndpointListener(changed);
            enumerator.RegisterEndpointNotificationCallback(listener);
            return new EndpointSubscription(enumerator, listener);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or NotSupportedException or ArgumentException)
        { Release(enumerator); return null; }
    }

    public IReadOnlyList<HardwareDevice> Devices()
    {
        var found = new List<HardwareDevice>();
        WithEndpoints(null, (endpoint, flow) =>
            found.Add(new(flow == 0 ? "Audio playback" : "Audio recording", GetName(endpoint), GetId(endpoint))));
        return found;
    }

    public IEnumerable<SystemControl> Describe(DiscoveredApplication? app, WindowsApplications.Foreground? foreground)
    {
        var output = HasDefault(0);
        var input = HasDefault(1);
        if (output)
        {
            foreach (var id in new[] { AppVolume, AppMute })
            {
                var reading = foreground is null ? null : Read(id, foreground, PowerSource.Unknown);
                yield return Descriptor(id, id == AppVolume ? "Application volume" : "Application mute", ControlScope.Application,
                    reading, reading is null ? ControlAvailability.Waiting : ControlAvailability.Available,
                    reading is null ? "Applies when the application creates a playback session." : null);
            }
        }
        if (output)
        {
            yield return Descriptor(SpeakerVolume, "Default playback volume", ControlScope.System);
            yield return Descriptor(SpeakerMute, "Default playback mute", ControlScope.System);
        }
        if (input)
        {
            yield return Descriptor(MicrophoneVolume, "Default microphone volume", ControlScope.System);
            yield return Descriptor(MicrophoneMute, "Default microphone mute", ControlScope.System);
        }
    }

    private static SystemControl Descriptor(string id, string name, ControlScope scope, ControlReading? reading = null,
        ControlAvailability availability = ControlAvailability.Available, string? detail = null)
    {
        var mute = IsMute(id);
        return new(id, name, "Audio and multimedia", mute ? ControlKind.Toggle : ControlKind.Range, scope,
            "Windows Core Audio", "Read the endpoint or audio session after setting it", availability,
            reading?.Value, Minimum: mute ? null : 0, Maximum: mute ? null : 100, Unit: mute ? null : "%",
            Detail: detail, Relevant: scope == ControlScope.Application);
    }

    public ControlReading? Read(string id, WindowsApplications.Foreground target, PowerSource source)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        Visit(id, target, (key, get, _) => values.TryAdd(key, get()));
        if (values.Count == 0) return null;
        var first = values.First().Value;
        return new(values.Values.All(value => value == first) ? first : null, string.Join("|", values.Keys.Order()),
            Samples: values);
    }

    public void Write(string id, string value, ControlReading expected, WindowsApplications.Foreground target,
        PowerSource source, Func<bool> current)
    {
        Visit(id, target, (key, get, set) =>
        {
            if (!current() || expected.Samples?.TryGetValue(key, out var before) != true ||
                before != get() || before == value) return;
            set(value);
        });
    }

    private void Visit(string id, WindowsApplications.Foreground target, Action<string, Func<string>, Action<string>> visit)
    {
        var mute = IsMute(id);
        if (id is AppVolume or AppMute)
        {
            WithEndpoints(0, (device, _) =>
            {
                object? activated = null;
                IAudioSessionEnumerator? sessions = null;
                try
                {
                    device.Activate(SessionManagerId, 23, 0, out activated);
                    ((IAudioSessionManager2)activated).GetSessionEnumerator(out sessions);
                    sessions.GetCount(out var count);
                    for (var index = 0; index < count; index++)
                    {
                        object? sessionObject = null;
                        try
                        {
                            sessions.GetSession(index, out sessionObject);
                            if (sessionObject is not IAudioSessionControl2 session) continue;
                            session.GetState(out var state);
                            if (state == 2 || session.IsSystemSoundsSession() == 0) continue;
                            session.GetProcessId(out var pid);
                            if (!applications.MatchesProcess(target, pid) || session is not ISimpleAudioVolume volume) continue;
                            session.GetSessionInstanceIdentifier(out var instance);
                            visit(GetId(device) + "/" + instance,
                                () => mute ? ReadMute(volume) : ReadVolume(volume),
                                value =>
                                {
                                    if (mute) volume.SetMute(value == "true", Guid.Empty);
                                    else volume.SetMasterVolume(int.Parse(value, System.Globalization.CultureInfo.InvariantCulture) / 100f, Guid.Empty);
                                });
                        }
                        finally { Release(sessionObject); }
                    }
                }
                finally { Release(sessions); Release(activated); }
            });
            return;
        }
        WithDefault(id is MicrophoneVolume or MicrophoneMute ? 1 : 0, device =>
        {
            object? activated = null;
            try
            {
                device.Activate(EndpointVolumeId, 23, 0, out activated);
                var volume = (IAudioEndpointVolume)activated;
                visit(GetId(device), () =>
                {
                    if (mute) { volume.GetMute(out var isMuted); return Boolean(isMuted); }
                    volume.GetMasterVolumeLevelScalar(out var level);
                    return Percentage(level);
                }, value =>
                {
                    if (mute) volume.SetMute(value == "true", Guid.Empty);
                    else volume.SetMasterVolumeLevelScalar(int.Parse(value, System.Globalization.CultureInfo.InvariantCulture) / 100f, Guid.Empty);
                });
            }
            finally { Release(activated); }
        });
    }

    private static bool HasDefault(int flow)
    {
        var available = false;
        WithDefault(flow, _ => available = true);
        return available;
    }

    private static void WithDefault(int flow, Action<IMMDevice> read)
    {
        var enumerator = CreateEnumerator();
        IMMDevice? device = null;
        try
        {
            if (enumerator.GetDefaultAudioEndpoint(flow, Multimedia, out device) >= 0 && device is not null) read(device);
        }
        finally { Release(device); Release(enumerator); }
    }

    private static void WithEndpoints(int? direction, Action<IMMDevice, int> read)
    {
        var enumerator = CreateEnumerator();
        try
        {
            foreach (var flow in direction is int selected ? new[] { selected } : new[] { 0, 1 })
            {
                IMMDeviceCollection? devices = null;
                try
                {
                    enumerator.EnumAudioEndpoints(flow, Active, out devices);
                    devices.GetCount(out var count);
                    for (uint index = 0; index < count; index++)
                    {
                        IMMDevice? device = null;
                        try { devices.Item(index, out device); read(device, flow); }
                        finally { Release(device); }
                    }
                }
                finally { Release(devices); }
            }
        }
        finally { Release(enumerator); }
    }

    private static string GetName(IMMDevice device)
    {
        IPropertyStore? properties = null;
        PropVariant variant = default;
        try
        {
            device.OpenPropertyStore(0, out properties);
            var key = new AudioEndpointPropertyKey(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
            properties.GetValue(key, out variant);
            return variant.Type == 31 ? Marshal.PtrToStringUni(variant.Pointer) ?? GetId(device) : GetId(device);
        }
        finally { PropVariantClear(ref variant); Release(properties); }
    }

    private static IMMDeviceEnumerator CreateEnumerator() => (IMMDeviceEnumerator)Activator.CreateInstance(
        Type.GetTypeFromCLSID(new Guid("bcde0395-e52f-467c-8e3d-c4579291692e"), throwOnError: true)!)!;
    private static string GetId(IMMDevice device) { device.GetId(out var id); return id; }
    private static string ReadMute(ISimpleAudioVolume volume) { volume.GetMute(out var muted); return Boolean(muted); }
    private static string ReadVolume(ISimpleAudioVolume volume) { volume.GetMasterVolume(out var level); return Percentage(level); }
    private static string Boolean(bool value) => value ? "true" : "false";
    private static string Percentage(float value) => ((int)Math.Round(value * 100)).ToString(System.Globalization.CultureInfo.InvariantCulture);
    private static bool IsMute(string id) => id is AppMute or SpeakerMute or MicrophoneMute;
    private static void Release(object? value) { if (value is not null) Marshal.ReleaseComObject(value); }

    private sealed class EndpointSubscription(IMMDeviceEnumerator enumerator, AudioEndpointListener listener) : IDisposable
    {
        public void Dispose()
        {
            try { enumerator.UnregisterEndpointNotificationCallback(listener); }
            catch (COMException) { }
            finally { Release(enumerator); }
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)] private struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public nint Pointer;
    }
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant variant);

    [ComImport, Guid("a95664d2-9614-4f35-a746-de8db63617e6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int flow, int mask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice? device);
        void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        void RegisterEndpointNotificationCallback(IAudioEndpointNotification listener);
        void UnregisterEndpointNotificationCallback(IAudioEndpointNotification listener);
    }

    [ComImport, Guid("0bd7a1be-7a1a-44db-8397-cc5392387b5e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        void GetCount(out uint count);
        void Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("d666063f-1587-4e43-81f1-b948e807363f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        void Activate(in Guid iid, int context, nint activation, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        void OpenPropertyStore(int access, out IPropertyStore store);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out AudioEndpointPropertyKey key);
        void GetValue(in AudioEndpointPropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("77aa99a0-1bd6-484f-8bc7-2c654c9a9b6f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        void GetAudioSessionControl(in Guid sessionId, uint flags, out nint control);
        void GetSimpleAudioVolume(in Guid sessionId, uint flags, out nint volume);
        void GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("e2f5bb11-0570-40ca-acdd-3aa01277dee8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        void GetCount(out int count);
        void GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object control);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        void GetState(out int state);
        void GetDisplayName(out nint name);
        void SetDisplayName(nint name, in Guid context);
        void GetIconPath(out nint path);
        void SetIconPath(nint path, in Guid context);
        void GetGroupingParam(out Guid grouping);
        void SetGroupingParam(in Guid grouping, in Guid context);
        void RegisterAudioSessionNotification(nint notification);
        void UnregisterAudioSessionNotification(nint notification);
        void GetSessionIdentifier(out nint id);
        void GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetProcessId(out uint processId);
        [PreserveSig] int IsSystemSoundsSession();
    }

    [ComImport, Guid("87ce5498-68d6-44e5-9215-6da47ef883d8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        void SetMasterVolume(float level, in Guid context);
        void GetMasterVolume(out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, in Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }

    [ComImport, Guid("5cdf2c82-841e-4546-9722-0cf74078229a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(nint notification);
        void UnregisterControlChangeNotify(nint notification);
        void GetChannelCount(out uint count);
        void SetMasterVolumeLevel(float level, in Guid context);
        void SetMasterVolumeLevelScalar(float level, in Guid context);
        void GetMasterVolumeLevel(out float level);
        void GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel(uint channel, float level, in Guid context);
        void SetChannelVolumeLevelScalar(uint channel, float level, in Guid context);
        void GetChannelVolumeLevel(uint channel, out float level);
        void GetChannelVolumeLevelScalar(uint channel, out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, in Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public readonly record struct AudioEndpointPropertyKey(Guid Format, uint Id);

[ComVisible(true), Guid("7991eec9-7e89-4d85-8390-6c703cec60c0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAudioEndpointNotification
{
    [PreserveSig] int StateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, uint state);
    [PreserveSig] int Added([MarshalAs(UnmanagedType.LPWStr)] string id);
    [PreserveSig] int Removed([MarshalAs(UnmanagedType.LPWStr)] string id);
    [PreserveSig] int DefaultChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string? id);
    [PreserveSig] int PropertyChanged([MarshalAs(UnmanagedType.LPWStr)] string id, AudioEndpointPropertyKey key);
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class AudioEndpointListener(Action changed) : IAudioEndpointNotification
{
    public int StateChanged(string id, uint state) { changed(); return 0; }
    public int Added(string id) { changed(); return 0; }
    public int Removed(string id) { changed(); return 0; }
    public int DefaultChanged(int flow, int role, string? id) { changed(); return 0; }
    public int PropertyChanged(string id, AudioEndpointPropertyKey key) => 0;
}
