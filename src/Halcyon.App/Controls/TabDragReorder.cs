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
/// (it keeps pinned tabs first); this only decides where the pointer is. Pulled away from the others, the item lifts out
/// (<see cref="Out"/>), and goes wherever you let go. Esc or the right button puts it back.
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
    /// <summary>The tab is out of the list, on the card that follows the mouse.</summary>
    private bool _lifted;
    /// <summary>Where it was when the drag began, for Esc.</summary>
    private int _from;
    /// <summary>Cancelled with the right button: its release still belongs to the drag, or a menu would open wherever the mouse is.</summary>
    private bool _awaitRightUp;
    private Window? _window;
    /// <summary>
    /// The panel with the items, which holds the mouse while you drag. Not the list itself: a list box that has the mouse outside
    /// it scrolls and selects other items.
    /// </summary>
    private UIElement? _holder;

    /// <summary>True right after a drag ended, so the caller can skip the click it would otherwise see.</summary>
    public bool JustDragged { get; private set; }

    /// <summary>False while the list doesn't show every tab: there's no telling where between the hidden ones a tab would go.</summary>
    public Func<bool>? CanDrag { get; init; }

    /// <summary>Lets the item leave the list, for another window.</summary>
    public TabDragOut? Out { get; init; }
    /// <summary>A drag is over, and the tab is still here.</summary>
    public Action? Ended { get; init; }

    /// <param name="move">Moves the tab to an index in the tab list; returns whether it moved.</param>
    public TabDragReorder(ItemsControl list, Func<BrowserTab, int, bool> move, bool horizontalOnly)
    {
        _list = list;
        _move = move;
        _horizontalOnly = horizontalOnly;
        list.PreviewMouseLeftButtonDown += OnDown;
        list.PreviewMouseMove += OnMove;
        list.PreviewMouseLeftButtonUp += OnUp;
        list.PreviewMouseRightButtonDown += OnRightDown;
        list.PreviewMouseRightButtonUp += OnRightUp;
        list.LostMouseCapture += (_, _) =>
        {
            if (_holder?.IsMouseCaptured == true) return; // the list let go of it, to the holder
            _awaitRightUp = false;
            if (_lifted) Cancel(); else End();
        };
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        JustDragged = false;
        _tab = CanDrag?.Invoke() == false ? null : TabFrom(e.OriginalSource);
        _start = e.GetPosition(_list);
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (_tab is null || e.LeftButton != MouseButtonState.Pressed)
        {
            if (_lifted) Cancel(); // the button came up without a word
            else if (_dragging) End();
            return;
        }
        if (MoveTo(e.GetPosition(_list))) e.Handled = true;
    }

    /// <summary>The mouse, with the button down, is here in the list. False if that isn't a drag yet.</summary>
    private bool MoveTo(Point p)
    {
        if (_tab is null) return false;
        if (!_dragging)
        {
            if (Math.Abs(p.X - _start.X) < 6 && Math.Abs(p.Y - _start.Y) < 6) return false;
            if (Container(_tab) is not { } first) return false;
            _dragging = true;
            _grab = _start - Home(first);
            _from = IndexOf(_tab);
            _holder = VisualTreeHelper.GetParent(first) as UIElement ?? _list;
            _holder.CaptureMouse();
            if (!_list.IsKeyboardFocusWithin) _list.Focus(); // so that Esc comes here, not to the page
            _window = Window.GetWindow(_list);
            if (_window is not null) _window.PreviewKeyDown += OnKey;
        }
        if (IndexOf(_tab) < 0) { End(); return true; } // closed meanwhile
        if (Out is not null)
        {
            var screen = _list.PointToScreen(p);
            var isOut = Out.IsOut(screen, _lifted) && (_lifted || _tab.CanChangeWindow);
            if (isOut && !_lifted) LiftOut();
            else if (!isOut && _lifted) PutBack();
            if (_lifted) { Out.MoveTo(_tab, screen); return true; }
        }
        Reorder(p);
        return true;
    }

    private void Reorder(Point p)
    {
        if (_tab is null || Container(_tab) is not { } c) return;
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
            var tab = _tab;
            if (Rearrange(() => _move(tab, IndexOf(nearest))))
            {
                if (Container(tab) is not { } moved) return;
                c = moved;
            }
        }

        var home = Home(c);
        var offset = p - _grab - home;
        c.RenderTransform = new TranslateTransform(offset.X, _horizontalOnly ? 0 : offset.Y);
        Panel.SetZIndex(c, 100);
    }

    /// <summary>Changes the list, and lets the other items glide to their new places instead of jumping.</summary>
    private bool Rearrange(Func<bool> change)
    {
        // Where everything else is on screen right now (including any glide still under way)...
        var before = new Dictionary<FrameworkElement, Point>();
        foreach (var item in _list.Items)
            if (item is not BrowserTab t || t != _tab)
                if (_list.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement { IsVisible: true } c) before[c] = Shown(c);
        if (!change()) return false;
        _list.UpdateLayout();
        // ...so each one can glide from there.
        foreach (var (c, was) in before) GlideFrom(c, was);
        return true;
    }

    // ---- Out of the list -------------------------------------------------------------------

    private void LiftOut()
    {
        _lifted = true;
        Out!.Lift(_tab!);
        if (Container(_tab!) is not { } c) return;
        c.RenderTransform = Transform.Identity;
        // A window's only tab leaves its place empty rather than nothing at all.
        if (_list.Items.OfType<BrowserTab>().Count() == 1) c.Opacity = 0.35;
        else Rearrange(() => { c.Visibility = Visibility.Collapsed; return true; });
    }

    private void PutBack()
    {
        _lifted = false;
        Out!.PutAway();
        if (_tab is not null) ShowAgain(_tab);
    }

    private void ShowAgain(BrowserTab tab)
    {
        if (Container(tab) is not { } c) return; // gone to another window
        c.ClearValue(UIElement.OpacityProperty);
        if (c.Visibility != Visibility.Visible) Rearrange(() => { c.ClearValue(UIElement.VisibilityProperty); return true; });
    }

    private void Cancel()
    {
        if (_lifted) PutBack();
        if (_tab is { } tab && IndexOf(tab) != _from && IndexOf(tab) >= 0) Rearrange(() => _move(tab, _from));
        JustDragged = true; // letting go of the left button later isn't a click
        End();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Cancel();
    }

    private void OnRightDown(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        e.Handled = true;
        _awaitRightUp = true;
        Cancel();
    }

    private void OnRightUp(object sender, MouseButtonEventArgs e)
    {
        if (!_awaitRightUp) return;
        e.Handled = true;
        _awaitRightUp = false;
        _holder?.ReleaseMouseCapture();
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragging) e.Handled = true;
        Release(e.GetPosition(_list));
    }

    private void Release(Point p)
    {
        if (_dragging) JustDragged = true;
        if (!_lifted) { End(); return; }
        var (tab, screen) = (_tab!, _list.PointToScreen(p));
        _lifted = false; // before the drop: the window that comes to the front takes the mouse from this one
        End();
        if (!Out!.Drop(tab, screen, _grab)) { ShowAgain(tab); return; }
        // Gone by then. If it isn't after all (its page went full screen that instant), it mustn't stay hidden.
        _list.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => ShowAgain(tab));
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
        if (_window is not null) _window.PreviewKeyDown -= OnKey;
        _window = null;
        if (wasDragging && !_awaitRightUp) _holder?.ReleaseMouseCapture();
        if (wasDragging) Ended?.Invoke();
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
