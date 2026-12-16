namespace Veltrix.Core.Models;

public enum EnergySaverOverrideMode
{
    UntilConditionChanges,
    Timed,
    UntilResumed
}

public sealed record EnergySaverRules
{
    public bool UseBatteryBreakpoints { get; init; }
    public int EnableAtPercent { get; init; } = 30;
    public int DisableAtPercent { get; init; } = 45;
    public bool EnableWhenUnplugged { get; init; }
    public bool FollowActivities { get; init; } = true;
    public bool EnableWhenIdle { get; init; } = true;
    public bool DisableForIntensiveWork { get; init; } = true;
    public EnergySaverOverrideMode OverrideMode { get; init; }
    public int OverrideMinutes { get; init; } = 30;
    public Guid ResumeRequest { get; init; }

    public bool IsValid => EnableAtPercent is >= 1 and < 100 &&
        DisableAtPercent > EnableAtPercent && DisableAtPercent <= 100 &&
        Enum.IsDefined(OverrideMode) && OverrideMinutes is >= 1 and <= 1440;
}

public sealed record EnergySaverPreferenceUpdate(EnergySaverPreference Preference, EnergySaverRules? Rules = null);
