namespace Veltrix.Service.Monitoring;

using System.Drawing;

internal static class WindowSharingLayout
{
    internal sealed record Window(nint Handle, Rectangle Bounds);

    // Window order is front to back. All bounds are in the same screen coordinate space.
    internal static IReadOnlyList<Window> Select(Rectangle work, nint foreground, IReadOnlyList<Window> visible)
    {
        if (work.Width <= 0 || work.Height <= 0) return [];
        var area = Area(work);
        var tolerance = Math.Clamp(Math.Min(work.Width, work.Height) / 40, 8, 42);
        var windows = visible.Select(window => window with { Bounds = Rectangle.Intersect(window.Bounds, work) }).ToArray();
        var anchor = Array.FindIndex(windows, window => window.Handle == foreground);
        if (anchor < 0 || Area(windows[anchor].Bounds) < area * .11 || Area(windows[anchor].Bounds) > area * .89)
            return [];

        var chosen = new List<int> { anchor };
        for (int pass = 0; pass < 4; pass++)
        {
            var count = chosen.Count;
            for (int i = 0; i < windows.Length && chosen.Count < 6; i++)
            {
                var bounds = windows[i].Bounds;
                if (chosen.Contains(i) || Area(bounds) < area * .11 ||
                    chosen.Any(j => Overlap(bounds, windows[j].Bounds)) ||
                    !chosen.Any(j => Adjacent(bounds, windows[j].Bounds, tolerance))) continue;
                chosen.Add(i);
            }
            if (count == chosen.Count) break;
        }
        if (chosen.Count < 2) return [];
        var coverage = chosen.Sum(i => Area(windows[i].Bounds));
        for (int i = 0; i < chosen.Count; i++)
            for (int j = 0; j < i; j++)
                coverage -= Area(Rectangle.Intersect(windows[chosen[i]].Bounds, windows[chosen[j]].Bounds));
        if (coverage < area * .76) return [];

        foreach (int index in chosen)
        {
            var tile = windows[index].Bounds;
            for (int i = 0; i < index; i++)
                if (!chosen.Contains(i) && Area(Rectangle.Intersect(tile, windows[i].Bounds)) > Area(tile) * .12)
                    return [];
        }
        return chosen.Order().Select(i => windows[i]).ToArray();
    }

    private static long Area(Rectangle rect) => (long)rect.Width * rect.Height;
    private static bool Overlap(Rectangle a, Rectangle b) =>
        Area(Rectangle.Intersect(a, b)) > Math.Min(Area(a), Area(b)) * .025;
    private static bool Adjacent(Rectangle a, Rectangle b, int margin) =>
        (Math.Abs(a.Right - b.Left) <= margin || Math.Abs(b.Right - a.Left) <= margin) &&
        Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top) >= Math.Min(a.Height, b.Height) * .55 ||
        (Math.Abs(a.Bottom - b.Top) <= margin || Math.Abs(b.Bottom - a.Top) <= margin) &&
        Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left) >= Math.Min(a.Width, b.Width) * .55;
}
