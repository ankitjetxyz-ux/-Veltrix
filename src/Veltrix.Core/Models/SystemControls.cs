namespace Veltrix.Core.Models;

public enum UtilityMode { Active, Paused, Disabled }
public enum UtilityRestoration { Preserve, Baseline, Previous }
public enum ControlKind { Toggle, Range, Choice }
public enum ControlScope { System, Application, Window }
public enum ControlAvailability { Available, Waiting, ReadOnly, AuthorizationRequired, ManufacturerIntegrationRequired, Unsupported, Unverified }
public enum ControlOutcome { Verified, AlreadyApplied, Pending, Waiting, PermissionRequired, Unsupported, Failed, Overridden, Cancelled }
public enum ControlTiming { OnActivation, WhenAvailable }

public static class SystemControlIds
{
    public const string Brightness = "display.brightness";
    public const string PowerMode = "power.mode";
    public const string PowerScheme = "power.scheme";
    public const string EnergySaver = "power.energySaver";
    public const string DisplayTimeout = "power.displayTimeout";
    public const string SleepTimeout = "power.sleepTimeout";
    public const string ProcessorEfficiency = "power.processorEfficiency";
    public const string ProcessPriority = "process.priority";
    public const string ProcessEfficiency = "process.ecoqos";
    public const string AppVolume = "audio.app.volume";
    public const string AppMute = "audio.app.mute";
    public const string SpeakerVolume = "audio.output.volume";
    public const string SpeakerMute = "audio.output.mute";
    public const string MicrophoneVolume = "audio.input.volume";
    public const string MicrophoneMute = "audio.input.mute";
    public const string WindowTopmost = "window.topmost";
    public const string WindowPlacement = "window.placement";
    public const string WindowMonitor = "window.monitor";
    public const string WindowsHello = "privacy.hello";
    public const string Companion = "media.companion";
}

public sealed record ControlOption(string Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record SystemControl(
    string Id, string Name, string Category, ControlKind Kind, ControlScope Scope,
    string Provider, string Verification, ControlAvailability Availability = ControlAvailability.Available,
    string? Current = null, IReadOnlyList<ControlOption>? Options = null, int? Minimum = null, int? Maximum = null,
    string? Unit = null, string? Device = null, string? Detail = null, bool Relevant = true,
    bool Readable = true, bool Writable = true, string Permission = "Current Windows user", bool RestartRequired = false,
    DateTimeOffset DiscoveredAt = default)
{
    public bool CanConfigure => Writable && Availability is ControlAvailability.Available or ControlAvailability.Waiting;

    public bool Accepts(string value) => Kind switch
    {
        ControlKind.Toggle => value is "true" or "false",
        ControlKind.Range => int.TryParse(value, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var number) && number >= Minimum && number <= Maximum,
        ControlKind.Choice => Options?.Any(option => option.Value == value) == true,
        _ => false
    };
}

public sealed record ProfileControl(string Value, bool Enabled = true, PowerSource? Source = null,
    ControlTiming Timing = ControlTiming.WhenAvailable, bool RespectManualOverride = true, bool Restore = true);

public sealed record ControlExecution(string ApplicationId, long ActivationId, string Id, string Name,
    string? Previous, string Requested, string? Actual, string Provider, ControlOutcome Outcome, long DurationMs,
    string? Detail = null, string? Saved = null)
{
    public bool IsVerified => Outcome is ControlOutcome.Verified or ControlOutcome.AlreadyApplied;
}

public sealed record HardwareDevice(string Category, string Name, string? Detail = null);
public sealed record HardwareInventory(DateTimeOffset ScannedAt, IReadOnlyList<HardwareDevice> Devices,
    IReadOnlyList<SystemControl> Controls);
public sealed record UtilityState(UtilityMode Mode, UtilityRestoration Restoration, bool ApplicationLocking);
public sealed record UtilityUpdate(UtilityMode? Mode = null, UtilityRestoration? Restoration = null, bool Exit = false);
public sealed record CompanionAction(string ApplicationId, long ActivationId, string Control, string Value);
public sealed record ManualSystemControl(string Id, string Value);
public sealed record CompanionMedia(string? Title, string? Artist, bool CanPlayPause, bool CanPrevious, bool CanNext,
    bool IsPlaying, string? Volume, string? Muted);

