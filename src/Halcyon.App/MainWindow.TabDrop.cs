using System.Windows;
using System.Windows.Controls;
using Halcyon.App.Browser;
using Halcyon.App.Interop;
using Halcyon.Core;

namespace Halcyon.App;

/// <summary>Taking in tabs dragged here from another window (see Controls/TabDragOut.cs), and opening where one was dropped.</summary>
public partial class MainWindow
{
    /// <summary>Where a tab dropped at this point would go among the tabs. Null if it isn't over them: the title bar, or the compact layout's one bar.</summary>
    internal int? DropIndexAt(BrowserTab tab, Point screen)
    {
        if (_beforeFullScreen is not null || !IsLoaded) return null;
        FrameworkElement zone = _vm.IsCompactLayout ? Toolbar : TitleBar;
        if (!new Rect(zone.RenderSize).Contains(zone.PointFromScreen(screen))) return null;
        if (_vm.IsCompactLayout) return tab.IsPinned ? _vm.Tabs.Count(t => t.IsPinned) : _vm.Tabs.Count;
        return TabDrop.Index([.. StripTabs().Select(t => (t.At.Left, t.At.Width, t.Tab.IsPinned))], TabStrip.PointFromScreen(screen).X, tab.IsPinned);
    }

    internal void ShowDropMarker(int index)
    {
        if (_vm.IsCompactLayout) { BarDropMarker.Visibility = Visibility.Visible; return; }
        var tabs = StripTabs().ToList();
        var x = tabs.Count == 0 ? 0 : index < tabs.Count ? tabs[index].At.Left : tabs[^1].At.Right;
        StripDropMarker.Margin = new Thickness(Math.Max(0, x - StripDropMarker.Width / 2), 0, 0, 2);
        StripDropMarker.Visibility = Visibility.Visible;
    }

    internal void HideDropMarker() => StripDropMarker.Visibility = BarDropMarker.Visibility = Visibility.Collapsed;

    private IEnumerable<(BrowserTab Tab, Rect At)> StripTabs()
    {
        foreach (var t in _vm.Tabs)
            if (TabStrip.ItemContainerGenerator.ContainerFromItem(t) is FrameworkElement c)
                yield return (t, new Rect(c.TranslatePoint(default, TabStrip), c.RenderSize));
    }

    /// <summary>Puts this window at the pointer, as big as <paramref name="like"/>, so that its first tab is under it.</summary>
    internal void PlaceUnder(Point screen, Vector grab, MainWindow like)
    {
        var size = like.WindowState == WindowState.Normal ? new Size(like.ActualWidth, like.ActualHeight) : like.RestoreBounds.Size;
        // In the compact layout, the free part of the bar: that's what you'd hold to move the window on.
        var hold = _vm.IsCompactLayout ? new Vector(130, 14)
            : (Vector)like.TabStrip.TranslatePoint(default, like.Root) + new Vector(Math.Clamp(grab.X, 0, 150), Math.Clamp(grab.Y, 0, 20));
        var (work, scale) = Desktop.ScreenAt(screen);
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowState = WindowState.Normal;
        Desktop.Place(this, TabDrop.Place(work, screen.X, screen.Y, hold.X * scale, hold.Y * scale, size.Width * scale, size.Height * scale));
    }
}
