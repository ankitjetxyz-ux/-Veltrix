namespace Veltrix.Tests.State;

using System.Drawing;
using Veltrix.Service.Monitoring;
using Xunit;

public sealed class WindowSharingLayoutTests
{
    private static readonly Rectangle Work = new(-1200, 40, 1200, 800);
    private static WindowSharingLayout.Window Tile(int id, int left, int top, int width, int height) =>
        new(id, new(Work.X + left, Work.Y + top, width, height));

    [Fact]
    public void SingleMaximizedWindowAndEmptyDesktopDoNotShare()
    {
        Assert.Empty(WindowSharingLayout.Select(Work, 1, [Tile(1, 0, 0, 1200, 800)]));
        Assert.Empty(WindowSharingLayout.Select(Work, 0, []));
    }

    [Fact]
    public void UnevenTilesKeepTheSameMembersWhenFocusChanges()
    {
        WindowSharingLayout.Window[] windows = [Tile(1, 0, 0, 770, 800), Tile(2, 780, 0, 420, 800)];
        Assert.Equal(windows, WindowSharingLayout.Select(Work, 1, windows));
        Assert.Equal(windows, WindowSharingLayout.Select(Work, 2, windows));
        Assert.Empty(WindowSharingLayout.Select(Work, 1, [windows[0]]));
    }

    [Fact]
    public void StackedTilesAndQuadrantsQualify()
    {
        Assert.Equal(3, WindowSharingLayout.Select(Work, 2,
            [Tile(1, 0, 0, 600, 800), Tile(2, 600, 0, 600, 400), Tile(3, 600, 400, 600, 400)]).Count);
        Assert.Equal(4, WindowSharingLayout.Select(Work, 4,
            [Tile(1, 0, 0, 600, 400), Tile(2, 600, 0, 600, 400), Tile(3, 0, 400, 600, 400), Tile(4, 600, 400, 600, 400)]).Count);
    }

    [Fact]
    public void FloatingAndCrossMonitorWindowsDoNotQualify()
    {
        Assert.Empty(WindowSharingLayout.Select(Work, 2, [Tile(2, 300, 160, 410, 410), Tile(1, 0, 0, 1200, 800)]));
        Assert.Empty(WindowSharingLayout.Select(Work, 1, [Tile(1, 0, 0, 670, 800), Tile(2, 530, 0, 670, 800)]));
        Assert.Empty(WindowSharingLayout.Select(Work, 1, [Tile(1, 0, 0, 600, 800), Tile(2, 1200, 0, 600, 800)]));
    }

    [Fact]
    public void FloatingWindowOverTiledPairCannotBecomeTheActiveLayout()
    {
        Assert.Empty(WindowSharingLayout.Select(Work, 3,
            [Tile(3, 425, 170, 350, 410), Tile(1, 0, 0, 600, 800), Tile(2, 600, 0, 600, 800)]));
    }
}
