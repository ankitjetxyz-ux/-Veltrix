namespace Veltrix.Service.Monitoring;

using Veltrix.Core.Models;

internal sealed class ActivityStabilizer
{
    private static readonly TimeSpan ConfirmationDelay = TimeSpan.FromSeconds(3);
    private ActivityContext? _confirmed;
    private ActivityContext? _candidate;
    private DateTimeOffset _seenAt;

    public ActivityContext Observe(ActivityContext observation, DateTimeOffset now)
    {
        if (_confirmed is not { } confirmed)
            return _confirmed = observation;

        if (SameActivity(confirmed, observation))
        {
            _candidate = null;
            return _confirmed = observation with
            {
                DetectedAt = confirmed.DetectedAt,
                Duration = now > confirmed.DetectedAt ? now - confirmed.DetectedAt : TimeSpan.Zero
            };
        }

        if (_candidate is null || !SameActivity(_candidate, observation) || now < _seenAt)
        {
            _candidate = observation;
            _seenAt = now;
        }
        else if (now - _seenAt >= ConfirmationDelay)
        {
            _candidate = null;
            return _confirmed = observation with { PreviousType = confirmed.Type };
        }

        // Keep the foreground policy stable without using stale workload protection.
        return confirmed with
        {
            Duration = now > confirmed.DetectedAt ? now - confirmed.DetectedAt : TimeSpan.Zero,
            ConcurrentWorkloads = observation.ConcurrentWorkloads
        };
    }

    private static bool SameActivity(ActivityContext left, ActivityContext right) =>
        left.Type == right.Type &&
        string.Equals(left.ForegroundProcessName, right.ForegroundProcessName, StringComparison.OrdinalIgnoreCase);
}
