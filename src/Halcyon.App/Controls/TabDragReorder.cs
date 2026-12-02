using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Halcyon.App.Browser;

namespace Halcyon.App.Controls;

/// <summary>
/// Drag a tab (strip) or card (Tab Overview) to reorder: the item follows the pointer, and the others make room
/// live as it passes their centre. Works for a row or a wrapping grid. The actual move is the view model's
/// (it keeps pinned tabs first); this only decides where the pointer is.
/// </summary>
internal sealed class TabDragReorder
{
    private readonly ItemsControl _list;
    private readonly Func<BrowserTab, int, bool> _move;
    private readonly bool _horizontalOnly;
    private BrowserTab? _tab;
    private Point _start;
    private Vector _grab;
    private bool _dragging;

    /// <summary>True right after a drag ended, so the caller can skip the click it would otherwise see.</summary>
    public bool JustDragged { get; private set; }

    /// <param name="move">Moves the tab to an index in the tab list; returns whether it moved.</param>
    public TabDragReorder(ItemsControl list, Func<BrowserTab, int, bool> move, bool horizontalOnly)
    {
        _list = list;
        _move = move;
        _horizontalOnly = horizontalOnly;
        list.PreviewMouseLeftButtonDown += OnDown;
        list.PreviewMouseMove += OnMove;
        list.PreviewMouseLeftButtonUp += OnUp;
        list.LostMouseCapture += (_, _) => End();
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        JustDragged = false;
        _tab = TabFrom(e.OriginalSource);
        _start = e.GetPosition(_list);
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (_tab is null || e.LeftButton != MouseButtonState.Pressed) { if (_dragging) End(); return; }
        var p = e.GetPosition(_list);
        if (!_dragging)
        {
            if (Math.Abs(p.X - _start.X) < 6 && Math.Abs(p.Y - _start.Y) < 6) return;
            if (Container(_tab) is not { } first) return;
            _dragging = true;
            _grab = _start - Home(first);
            _list.CaptureMouse();
        }
        e.Handled = true;

        if (Container(_tab) is not { } c) return;
        // Make room: the item whose resting centre is nearest the dragged one's centre takes its place.
        var centre = p - _grab + new Vector(c.ActualWidth / 2, c.ActualHeight / 2);
        BrowserTab? nearest = null;
        var best = double.MaxValue;
        foreach (var item in _list.Items)
        {
            if (item is not BrowserTab t || Container(t) is not { } tc) continue;
            var d = (Home(tc) + new Vector(tc.ActualWidth / 2, tc.ActualHeight / 2) - centre).LengthSquared;
            if (d < best) { best = d; nearest = t; }
        }
        if (nearest is not null && nearest != _tab && _move(_tab, IndexOf(nearest)))
        {
            _list.UpdateLayout();
            if (Container(_tab) is not { } moved) return;
            c = moved;
        }

        var home = Home(c);
        var offset = p - _grab - home;
        c.RenderTransform = new TranslateTransform(offset.X, _horizontalOnly ? 0 : offset.Y);
        Panel.SetZIndex(c, 100);
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragging)
        {
            JustDragged = true;
            e.Handled = true;
        }
        End();
    }

    private void End()
    {
        if (_tab is not null && Container(_tab) is { } c && c.RenderTransform is TranslateTransform t && (t.X != 0 || t.Y != 0))
        {
            // Glide into the slot instead of jumping.
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var settle = new TranslateTransform(t.X, t.Y);
            c.RenderTransform = settle;
            settle.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease });
            settle.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease });
            Panel.SetZIndex(c, 0);
        }
        var wasDragging = _dragging;
        _dragging = false;
        _tab = null;
        if (wasDragging && _list.IsMouseCaptured) _list.ReleaseMouseCapture();
    }

    /// <summary>Where the item sits in the list without any drag offset.</summary>
    private Point Home(FrameworkElement c)
    {
        var p = c.TranslatePoint(new Point(0, 0), _list);
        return c.RenderTransform is TranslateTransform t ? new Point(p.X - t.X, p.Y - t.Y) : p;
    }

    private int IndexOf(BrowserTab tab) =>
        _list.Items.Cast<object>().Where(i => i is BrowserTab).ToList().IndexOf(tab);

    private FrameworkElement? Container(BrowserTab tab) => _list.ItemContainerGenerator.ContainerFromItem(tab) as FrameworkElement;

    private static BrowserTab? TabFrom(object source)
    {
        for (var d = source as DependencyObject; d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is ButtonBase) return null; // close buttons keep their click
            if (d is ListBoxItem item) return item.DataContext as BrowserTab;
        }
        return null;
    }
}
