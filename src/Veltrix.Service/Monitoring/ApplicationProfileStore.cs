namespace Veltrix.Service.Monitoring;

using Veltrix.Core.Models;
using Veltrix.Service.State;

public sealed class ApplicationProfileStore(SqliteStateStore store)
{
    private readonly object _gate = new();
    private volatile ApplicationSettings? _settings;

    public ApplicationSettings Current
    {
        get
        {
            if (_settings is { } cached) return cached;
            lock (_gate) return _settings ??= store.LoadApplicationSettings();
        }
    }

    public void Update(Func<ApplicationSettings, ApplicationSettings> update)
    {
        lock (_gate)
        {
            var replacement = update(Current);
            store.SaveApplicationSettings(replacement);
            _settings = replacement;
        }
    }

    public ApplicationProfile? Save(string id, ApplicationProfile? profile, DiscoveredApplication application,
        long? expectedVersion = null, DateTimeOffset? expectedModifiedAt = null)
    {
        if (profile is not null && (profile.Brightness is < 10 or > 100 ||
            profile.Power.HasValue && !Enum.IsDefined(profile.Power.Value) ||
            !Enum.IsDefined(profile.Saver) || !Enum.IsDefined(profile.Lock) || profile.LockMinutes is < 1 or > 1440 ||
            profile.Controls.Count > 40 || profile.Controls.Any(entry => entry.Key.Length > 128 ||
                entry.Value is null || entry.Value.Value is null || entry.Value.Value.Length > 256 ||
                !Enum.IsDefined(entry.Value.Timing) || entry.Value.Source is PowerSource.Unknown ||
                entry.Value.Source.HasValue && !Enum.IsDefined(entry.Value.Source.Value))))
            throw new ArgumentException("The profile contains a setting outside the supported range.");

        ApplicationProfile? saved = null;
        Update(settings =>
        {
            var profiles = new Dictionary<string, ApplicationProfile>(settings.Profiles);
            var previous = profiles.GetValueOrDefault(id);
            if (expectedVersion.HasValue && (expectedVersion != (previous?.Version ?? 0) ||
                expectedModifiedAt.HasValue && expectedModifiedAt != previous?.ModifiedAt))
                throw new InvalidOperationException("This configuration changed after the editor opened. Reopen it to edit the latest saved version.");
            if (profile is null) profiles.Remove(id);
            else
            {
                var now = DateTimeOffset.UtcNow;
                saved = profile with
                {
                    Application = application,
                    Version = (previous?.Version ?? 0) + 1,
                    CreatedAt = previous?.CreatedAt ?? now,
                    ModifiedAt = now
                };
                profiles[id] = saved;
            }
            return settings with { Profiles = profiles };
        });
        return saved;
    }
}
