namespace Veltrix.Service.Monitoring;

using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Veltrix.Core.Capabilities.Windows;
using Veltrix.Core.Models;
using static Veltrix.Core.Models.SystemControlIds;

internal sealed class WindowsPowerControls(WindowsPowerPolicyCapability power) : IApplicationControlProvider
{
    private static readonly Dictionary<string, (string Name, Guid Group, Guid Setting, int Maximum, string Unit)> Settings = new()
    {
        [DisplayTimeout] = ("Display timeout", new("7516b95f-f776-4464-8c53-06167f40cc99"),
            new("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e"), 14400, "s"),
        [SleepTimeout] = ("Sleep timeout", new("238c9fa8-0aad-41ed-83f4-97be242c8f20"),
            new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da"), 14400, "s"),
        [ProcessorEfficiency] = ("Processor energy preference", new("54533251-82be-4824-96c1-47b60b740d00"),
            new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863"), 100, "%")
    };

    private ControlOption[] _schemes = [];
    private PowerSource _source;
    private Guid? _active;
    private Dictionary<string, SystemControl> _settings = new();

    public bool Handles(string id) => id == PowerScheme || Settings.ContainsKey(id);

    internal void Refresh(PowerSource source, bool force)
    {
        var active = power.GetActivePowerScheme();
        if (!force && _source == source && _active == active) return;
        _source = source;
        _active = active;
        _schemes = WindowsPowerPolicyCapability.EnumerateSchemes().Select(id => new ControlOption(id.ToString("D"), Name(id))).ToArray();
        var entries = new Dictionary<string, SystemControl>();
        if (active is Guid scheme && source != PowerSource.Unknown)
        {
            foreach (var (id, setting) in Settings)
            {
                if (ReadIndex(scheme, source, setting.Group, setting.Setting, out var value) != 0) continue;
                entries[id] = new(id, setting.Name, "Power and battery", ControlKind.Range, ControlScope.System,
                    "Windows power plans", "Read the active plan and its AC or battery value after reactivation",
                    Current: Format(value), Minimum: 0, Maximum: Math.Max((int)Math.Min(value, int.MaxValue), setting.Maximum), Unit: setting.Unit,
                    Device: Name(scheme), Detail: id == ProcessorEfficiency ? "Higher values favor energy efficiency." : "0 means never.",
                    Relevant: false);
            }
        }
        _settings = entries;
    }

    public IEnumerable<SystemControl> Describe(DiscoveredApplication? app, WindowsApplications.Foreground? foreground)
    {
        if (_schemes.Length > 0 && _active.HasValue)
            yield return new(PowerScheme, "Windows power plan", "Power and battery", ControlKind.Choice, ControlScope.System,
                "Windows power plans", "Read the active power plan GUID", Current: _active.Value.ToString("D"),
                Options: _schemes, Relevant: false);
        foreach (var setting in _settings.Values) yield return setting;
    }

    public ControlReading? Read(string id, WindowsApplications.Foreground target, PowerSource source)
    {
        if (power.GetActivePowerScheme() is not Guid active) return null;
        if (id == PowerScheme) return new(active.ToString("D"), id);
        if (!Settings.TryGetValue(id, out var setting) || source == PowerSource.Unknown ||
            ReadIndex(active, source, setting.Group, setting.Setting, out var value) != 0) return null;
        return new(Format(value), $"{active:D}/{source}", active);
    }

    public void Write(string id, string value, ControlReading expected, WindowsApplications.Foreground target,
        PowerSource source, Func<bool> current)
    {
        var before = Read(id, target, source);
        if (before != expected || !current()) return;
        if (id == PowerScheme)
        {
            var result = power.SetActiveScheme(Guid.Parse(value), out var code, canWrite: current);
            if (result != CapabilityResult.Success)
                throw new Win32Exception((int)(code ?? 50), $"Windows power plan returned {result}.");
            return;
        }
        var setting = Settings[id];
        var scheme = (Guid)expected.Native!;
        var index = uint.Parse(value, CultureInfo.InvariantCulture);
        Check(source == PowerSource.AC
            ? PowerWriteACValueIndex(0, scheme, setting.Group, setting.Setting, index)
            : PowerWriteDCValueIndex(0, scheme, setting.Group, setting.Setting, index));
        // A change to the active plan takes effect only after reactivation.
        var reload = power.SetActiveScheme(scheme, out var native, canWrite: current);
        if (reload != CapabilityResult.Success)
        {
            if (ReadIndex(scheme, source, setting.Group, setting.Setting, out var written) != 0 || written != index)
                throw new Win32Exception((int)(native ?? 50), "Windows did not reactivate the plan and its value has since changed.");
            var original = uint.Parse(expected.Value!, CultureInfo.InvariantCulture);
            var restored = source == PowerSource.AC
                ? PowerWriteACValueIndex(0, scheme, setting.Group, setting.Setting, original)
                : PowerWriteDCValueIndex(0, scheme, setting.Group, setting.Setting, original);
            throw new Win32Exception((int)(native ?? restored), restored == 0
                ? "Windows did not reactivate the plan. The previous setting was written back."
                : "Windows did not reactivate the plan or restore its previous setting.");
        }
    }

    private static string Format(uint number) => number.ToString(CultureInfo.InvariantCulture);
    private static void Check(uint result) { if (result != 0) throw new Win32Exception((int)result); }

    private static string Name(Guid id)
    {
        uint length = 0;
        PowerReadFriendlyName(0, id, 0, 0, null, ref length);
        if (length is 0 or > 8192) return id.ToString("D");
        var buffer = new byte[(int)length];
        return PowerReadFriendlyName(0, id, 0, 0, buffer, ref length) == 0
            ? Encoding.Unicode.GetString(buffer).TrimEnd('\0') : id.ToString("D");
    }

    private static uint ReadIndex(Guid scheme, PowerSource source, Guid group, Guid setting, out uint value) =>
        source == PowerSource.AC ? PowerReadACValueIndex(0, scheme, group, setting, out value)
            : PowerReadDCValueIndex(0, scheme, group, setting, out value);

    [DllImport("powrprof.dll")] private static extern uint PowerReadFriendlyName(nint root, in Guid scheme,
        nint group, nint setting, [Out] byte[]? buffer, ref uint size);
    [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(nint root, in Guid scheme, in Guid group, in Guid setting, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(nint root, in Guid scheme, in Guid group, in Guid setting, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteACValueIndex(nint root, in Guid scheme, in Guid group, in Guid setting, uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteDCValueIndex(nint root, in Guid scheme, in Guid group, in Guid setting, uint value);
}

