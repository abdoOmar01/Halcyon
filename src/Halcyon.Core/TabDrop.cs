namespace Halcyon.Core;

/// <summary>A rectangle or a point on screen (a point has no size).</summary>
public readonly record struct Box(double Left, double Top, double Width = 0, double Height = 0)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
}

/// <summary>Where a tab goes while you drag it out of its window: the arithmetic, without any windows.</summary>
public static class TabDrop
{
    /// <summary>How far you pull a tab before it lifts out, about its own height...</summary>
    public const double LiftAt = 30;
    /// <summary>...and how near it has to come to drop back in. Less, so it doesn't flicker between the two.</summary>
    public const double ReturnAt = 8;

    /// <summary>Is a tab at this point out of its own place (the tab strip, or the Tab Overview)?</summary>
    /// <param name="lifted">It's out already.</param>
    public static bool IsOut(Box home, double x, double y, bool lifted)
    {
        var dx = Math.Max(0, Math.Max(home.Left - x, x - home.Right));
        var dy = Math.Max(0, Math.Max(home.Top - y, y - home.Bottom));
        return Math.Max(dx, dy) > (lifted ? ReturnAt : LiftAt);
    }

    /// <summary>The place among a window's tabs for one dropped at <paramref name="x"/>. Pinned tabs stay together, first.</summary>
    public static int Index(IReadOnlyList<(double Left, double Width, bool Pinned)> tabs, double x, bool pinned)
    {
        var before = tabs.Count(t => t.Left + t.Width / 2 < x);
        var pins = tabs.Count(t => t.Pinned);
        return pinned ? Math.Min(before, pins) : Math.Max(before, pins);
    }

    /// <summary>A new window for a dropped tab: at the pointer, moved and shrunk only as far as it takes to be all on the screen.</summary>
    /// <param name="screen">The screen without its taskbar.</param>
    /// <param name="grabX">Where in the window the pointer should be.</param>
    public static Box Place(Box screen, double x, double y, double grabX, double grabY, double width, double height)
    {
        width = Math.Min(width, screen.Width);
        height = Math.Min(height, screen.Height);
        return new Box(Math.Clamp(x - grabX, screen.Left, screen.Right - width), Math.Clamp(y - grabY, screen.Top, screen.Bottom - height), width, height);
    }
}
