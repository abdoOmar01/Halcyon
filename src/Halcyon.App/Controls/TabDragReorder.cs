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
    /// <summary>How long the other items take to glide to their new places while you drag.</summary>
    private static readonly Duration MakeRoom = TimeSpan.FromMilliseconds(220);
    /// <summary>How long the dropped item takes to settle into its slot.</summary>
    private static readonly Duration Settle = TimeSpan.FromMilliseconds(260);
    /// <summary>Fast at first, then a long soft finish (ease-out quint): smooth without overshooting.</summary>
    private static readonly IEasingFunction Smooth = new PowerEase { Power = 5, EasingMode = EasingMode.EaseOut };

    private readonly ItemsControl _list;
    private readonly Func<BrowserTab, int, bool> _move;
    private readonly bool _horizontalOnly;
    private BrowserTab? _tab;
    private Point _start;
    private Vector _grab;
    private bool _dragging;

    /// <summary>True right after a drag ended, so the caller can skip the click it would otherwise see.</summary>
    public bool JustDragged { get; private set; }

    /// <summary>False while the list doesn't show every tab: there's no telling where between the hidden ones a tab would go.</summary>
    public Func<bool>? CanDrag { get; init; }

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
        _tab = CanDrag?.Invoke() == false ? null : TabFrom(e.OriginalSource);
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
        if (nearest is not null && nearest != _tab)
        {
            // Where everything else is on screen right now (including any glide still under way)...
            var before = new Dictionary<FrameworkElement, Point>();
            foreach (var item in _list.Items)
                if (item is BrowserTab t && t != _tab && Container(t) is { } tc) before[tc] = Shown(tc);
            if (_move(_tab, IndexOf(nearest)))
            {
                _list.UpdateLayout();
                // ...so each one can glide from there to its new place, instead of jumping.
                foreach (var (tc, was) in before) GlideFrom(tc, was);
                if (Container(_tab) is not { } moved) return;
                c = moved;
            }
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
            // Glide into the slot instead of jumping, staying above the others until it lands.
            var settle = new TranslateTransform(t.X, t.Y);
            c.RenderTransform = settle;
            var x = new DoubleAnimation(0, Settle) { EasingFunction = Smooth };
            x.Completed += (_, _) => { if (c.RenderTransform == settle) Panel.SetZIndex(c, 0); };
            settle.BeginAnimation(TranslateTransform.XProperty, x);
            settle.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, Settle) { EasingFunction = Smooth });
        }
        else if (_tab is not null && Container(_tab) is { } still) Panel.SetZIndex(still, 0);
        var wasDragging = _dragging;
        _dragging = false;
        _tab = null;
        if (wasDragging && _list.IsMouseCaptured) _list.ReleaseMouseCapture();
    }

    /// <summary>Where the item is drawn right now: its slot plus any offset or glide in progress.</summary>
    private Point Shown(FrameworkElement c) => c.TranslatePoint(new Point(0, 0), _list);

    /// <summary>The item just got a new slot: start it where it was drawn and let it glide home.</summary>
    private void GlideFrom(FrameworkElement c, Point wasShown)
    {
        var offset = wasShown - Home(c);
        if (Math.Abs(offset.X) < 0.5 && Math.Abs(offset.Y) < 0.5) return;
        var glide = new TranslateTransform(offset.X, offset.Y);
        c.RenderTransform = glide; // replaces any earlier glide, picking up from where it had got to
        glide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, MakeRoom) { EasingFunction = Smooth });
        glide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, MakeRoom) { EasingFunction = Smooth });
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
