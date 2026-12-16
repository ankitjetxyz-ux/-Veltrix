namespace Veltrix.Tests.State;

using Veltrix.Core.Models;
using Xunit;

public sealed class TelemetrySnapshotTests
{
    [Fact]
    public void TelemetrySnapshotsPreserveMeasuredRatesWithoutInventingMissingHistory()
    {
        var legacy = new TelemetrySnapshot { Timestamp = DateTimeOffset.UnixEpoch };
        var current = TelemetrySnapshot.FromSystemState(SystemState.Create() with
        {
            DiskBytesPerSecond = 4096,
            NetworkBytesPerSecond = null
        }, "", ActivityType.Unknown, true);

        Assert.Null(legacy.ReadMetric(nameof(SystemState.DiskBytesPerSecond)));
        Assert.Equal(4096, current.ReadMetric(nameof(SystemState.DiskBytesPerSecond)));
        Assert.Null(current.ReadMetric(nameof(SystemState.NetworkBytesPerSecond)));
    }
}
