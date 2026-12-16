namespace Veltrix.Core.Models;

public enum ApplicationSaver
{
    Unchanged, Enable, Disable, FollowGlobal
}

public enum ApplicationLock
{
    Disabled, EveryActivation, OnLaunch, AfterInactivity, AfterWindowsLock, RememberFor
}

public sealed record DiscoveredApplication(string Id, string Name, string? Path = null,
    string? AppUserModelId = null, string? Publisher = null, string? Installation = null, string? Kind = null);

public sealed record ApplicationProfile(DiscoveredApplication Application)
{
    public bool Enabled { get; init; } = true;
    public int? Brightness { get; init; }
    public PowerPolicy? Power { get; init; }
    public string? OemProfile { get; init; }
    public ApplicationSaver Saver { get; init; }
    public ApplicationLock Lock { get; init; }
    public int LockMinutes { get; init; } = 15;
    public Dictionary<string, ProfileControl> Controls { get; init; } = new();
    public bool CompanionPanel { get; init; }
    public long Version { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset ModifiedAt { get; init; }

    public IReadOnlyDictionary<string, ProfileControl> GetControls()
    {
        var values = new Dictionary<string, ProfileControl>(Controls);
        if (Brightness is int brightness)
            values.TryAdd(SystemControlIds.Brightness, new(brightness.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        if (Power is PowerPolicy power) values.TryAdd(SystemControlIds.PowerMode, new(power.ToString()));
        if (Saver != ApplicationSaver.Unchanged) values.TryAdd(SystemControlIds.EnergySaver, new(Saver.ToString()));
        if (Lock != ApplicationLock.Disabled) values.TryAdd(SystemControlIds.WindowsHello, new(Lock.ToString()));
        if (CompanionPanel) values.TryAdd(SystemControlIds.Companion, new("true"));
        return values;
    }
}

public sealed record ApplicationBaseline(bool Enabled = false, int? Brightness = null,
    PowerPolicy? Power = null, bool? EnergySaver = null);

public sealed record ApplicationSettings
{
    public Dictionary<string, ApplicationProfile> Profiles { get; init; } = new();
    public Dictionary<string, DiscoveredApplication> Added { get; init; } = new();
    public ApplicationBaseline Baseline { get; init; } = new();
    public UtilityMode? Mode { get; init; }
    public UtilityRestoration Restoration { get; init; }
}

public sealed record ApplicationExecution(
    long SessionId, DiscoveredApplication Application, DateTimeOffset ActivatedAt, long ProfileVersion,
    string Status, int? Brightness = null, string? Power = null, bool? EnergySaver = null,
    bool BrightnessOverride = false, bool PowerOverride = false, bool SaverOverride = false,
    string? BrightnessResult = null, string? PowerResult = null, string? SaverResult = null,
    string? Authentication = null, IReadOnlyList<ControlExecution>? ControlResults = null,
    bool CompanionPanel = false, CompanionMedia? Media = null,
    IReadOnlyList<DiscoveredApplication>? TiledWindows = null);

public sealed record ApplicationListing(DiscoveredApplication Application, bool Available, bool Running,
    ApplicationProfile? Profile, ApplicationExecution? LastExecution);

public sealed record ApplicationCapabilities(IReadOnlyList<PowerPolicy> PowerModes, int? Brightness,
    int? MinBrightness, int? MaxBrightness, bool? EnergySaver, PowerPolicy? Power,
    bool WindowsHello, string? PowerLabel = null, bool CanControlSaver = false);

public sealed record ApplicationCatalog(IReadOnlyList<ApplicationListing> Applications,
    ApplicationCapabilities Capabilities, ApplicationBaseline Baseline,
    HardwareInventory? Hardware = null, UtilityState? Utility = null, ApplicationDiscoveryStatus? Discovery = null);

public sealed record ApplicationDiscoveryStatus(bool IsRefreshing = false, DateTimeOffset? CompletedAt = null, string? Error = null);

public sealed record ApplicationProfileUpdate(string Id, ApplicationProfile? Profile, long? ExpectedVersion = null,
    DateTimeOffset? ExpectedModifiedAt = null);

public sealed record ApplicationProfileSave(ApplicationProfile? Profile);

public sealed record ApplicationLiveStatus(Guid AgentInstance, long Revision, int ProtocolVersion,
    ApplicationExecution? Application, UtilityState Utility, bool? EnergySaver, string? EnergySaverDetail,
    int? Brightness = null, string? PowerMode = null, bool CanControlSaver = false, bool SafeMode = false,
    bool EnergySaverOverride = false);

public sealed record EnergySaverOverrideResult(bool? Actual, bool Verified, bool OverrideActive, string Detail);
