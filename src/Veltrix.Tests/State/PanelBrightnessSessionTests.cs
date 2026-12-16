namespace Veltrix.Tests.State;

using Veltrix.Core.Interfaces;
using Veltrix.Core.Models;
using Veltrix.Service.Monitoring;
using Veltrix.Service.State;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

public sealed class PanelBrightnessSessionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WritesOnlyAfterSavingBaselineAndRequiresReadBack(bool hardwareChanges)
    {
        var display = new Mock<IPanelBrightnessProvider>();
        var store = new Mock<IStateStore>();
        var audit = new Mock<IAuditLogger>();
        RestorePoint? saved = null;
        byte current = 55;

        display.Setup(p => p.Read(It.IsAny<string?>()))
            .Returns(() => new PanelBrightness("panel", current, new byte[] { 10, 35, 55, 70 }));
        display.Setup(p => p.Write("panel", 35)).Returns(() =>
        {
            Assert.NotNull(saved);
            Assert.Equal(7L, saved!.AuditLogId);
            if (hardwareChanges) current = 35;
            return CapabilityResult.Success;
        });
        store.Setup(p => p.GetRestorePointsAsync(RestorePoint.SettingCategory.PanelBrightness, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<RestorePoint>());
        store.Setup(p => p.SaveRestorePointAsync(It.IsAny<RestorePoint>(), It.IsAny<CancellationToken>()))
            .Callback<RestorePoint, CancellationToken>((point, _) => saved = point)
            .Returns(Task.CompletedTask);
        audit.Setup(p => p.LogAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>())).ReturnsAsync(7L);
        audit.Setup(p => p.UpdateAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var session = new PanelBrightnessSession(display.Object, store.Object, audit.Object, NullLogger<PanelBrightnessSession>.Instance);

        var status = await session.ReconcileAsync(38, CreateContext(), CancellationToken.None);

        Assert.NotNull(status);
        Assert.Contains(hardwareChanges ? "applied and verified at 35%" : "not verified", status!);
        audit.Verify(p => p.UpdateAsync(It.Is<AuditEntry>(entry =>
            entry.Applied == hardwareChanges &&
            entry.ApplyResult == (hardwareChanges ? CapabilityResult.Success : CapabilityResult.UnknownError)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData((byte)35, true)]
    [InlineData((byte)70, false)]
    public async Task RestoresOnDisableWithoutReplacingAUserChange(byte initial, bool shouldRestore)
    {
        var display = new Mock<IPanelBrightnessProvider>();
        var store = new Mock<IStateStore>();
        var audit = new Mock<IAuditLogger>();
        store.Setup(p => p.GetRestorePointsAsync(RestorePoint.SettingCategory.PanelBrightness, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { new RestorePoint
            {
                Id = 8,
                Category = RestorePoint.SettingCategory.PanelBrightness,
                PreviousValueJson = """{"InstanceId":"panel","Previous":55,"Applied":35}""",
                CreatedAt = DateTimeOffset.UtcNow
            } });
        store.Setup(p => p.MarkRestorePointUsedAsync(8, It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var brightness = initial;
        display.Setup(p => p.Read("panel")).Returns(() => new PanelBrightness("panel", brightness, new byte[] { 35, 55, 70 }));
        display.Setup(p => p.Write("panel", 55)).Returns(() =>
        {
            brightness = 55;
            return CapabilityResult.Success;
        });
        audit.Setup(p => p.LogAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>())).ReturnsAsync(9L);
        audit.Setup(p => p.UpdateAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var session = new PanelBrightnessSession(display.Object, store.Object, audit.Object, NullLogger<PanelBrightnessSession>.Instance);

        await session.ReconcileAsync(null, CreateContext(), CancellationToken.None);

        display.Verify(p => p.Write("panel", 55), shouldRestore ? Times.Once() : Times.Never());
        store.Verify(p => p.MarkRestorePointUsedAsync(8, It.IsAny<CancellationToken>()), Times.Once);
    }

    private static AuditEntry CreateContext() => AuditEntry.ForSkipped(
        ActivityContext.ForIdle(TimeSpan.FromMinutes(6)), SystemState.Create(), DecisionResult.NoAction("Idle", []));
}
