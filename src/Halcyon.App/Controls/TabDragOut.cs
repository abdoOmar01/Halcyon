using System.Windows;
using Halcyon.App.Browser;
using Halcyon.Core;

namespace Halcyon.App.Controls;

/// <summary>
/// The part of a tab drag outside its own place (see <see cref="TabDragReorder"/>): the card that follows the mouse, the marker
/// where the tab would join another window, and the drop. The page itself only moves once, when you let go.
/// </summary>
/// <param name="home">Where the tabs are at home: the title bar, or the whole Tab Overview.</param>
internal sealed class TabDragOut(FrameworkElement home)
{
    private DragCard? _card;
    private MainWindow? _marked;

    public bool IsOut(Point screen, bool lifted)
    {
        var at = home.PointFromScreen(screen);
        return TabDrop.IsOut(new Box(0, 0, home.ActualWidth, home.ActualHeight), at.X, at.Y, lifted);
    }

    public void Lift(BrowserTab tab)
    {
        _ = tab.CapturePreviewAsync(); // as the page looks now, if it's the one showing
        _card = new DragCard(tab);
    }

    public void MoveTo(BrowserTab tab, Point screen)
    {
        var spot = SpotAt(tab, screen);
        var mark = spot.Refusal is null ? spot.Window : null;
        if (_marked != mark) _marked?.HideDropMarker();
        _marked = mark;
        mark?.ShowDropMarker(spot.Index);
        _card?.Follow(screen, spot.Refusal);
    }

    /// <summary>Lets go of the tab. False if it stays where it was.</summary>
    /// <param name="grab">Where on the tab the mouse holds it.</param>
    public bool Drop(BrowserTab tab, Point screen, Vector grab)
    {
        var spot = SpotAt(tab, screen);
        PutAway();
        if (spot.Refusal is not null || spot.Stays) return false;
        if (spot.Window is { } window) return WindowManager.MoveTab(tab, window, spot.Index);
        return WindowManager.MoveToNewWindow(tab, screen, grab);
    }

    public void PutAway()
    {
        _marked?.HideDropMarker();
        _marked = null;
        _card?.Close();
        _card = null;
    }

    /// <param name="Window">The window it would join, at <paramref name="Index"/>; null for a window of its own.</param>
    /// <param name="Refusal">Why it can't join the window there.</param>
    /// <param name="Stays">Let go here, it stays in its window.</param>
    private readonly record struct Spot(MainWindow? Window, int Index, string? Refusal, bool Stays);

    private Spot SpotAt(BrowserTab tab, Point screen)
    {
        var own = System.Windows.Window.GetWindow(home) as MainWindow;
        if (WindowManager.WindowAt(screen) is not { } window) return default;
        // A card held over its own window's bar. A tab from the strip is different: over its own page, it wants a window.
        if (window == own) return new Spot(null, 0, null, Stays: home is TabOverview);
        if (window.DropIndexAt(tab, screen) is not { } index) return default;
        if (window.IsPrivate == tab.IsPrivate) return new Spot(window, index, null, false);
        return new Spot(null, 0, tab.IsPrivate ? "Private tabs stay in private windows" : "This is a private window", false);
    }
}
