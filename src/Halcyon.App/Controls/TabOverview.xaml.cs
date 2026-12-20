using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Halcyon.App.Browser;

namespace Halcyon.App.Controls;

/// <summary>Marker item for the "+ New tab" card at the end of the overview.</summary>
public sealed class NewTabCard
{
    public static readonly NewTabCard Instance = new();
}

/// <summary>
/// Every tab as a glass card with a snapshot. Clicking a card (or Enter) chooses it; the window then runs the
/// expand animation and switches tabs. Only shown while all WebViews are hidden, so it's plain WPF.
/// </summary>
public partial class TabOverview : UserControl
{
    public static readonly DependencyProperty CardWidthProperty =
        DependencyProperty.Register(nameof(CardWidth), typeof(double), typeof(TabOverview), new PropertyMetadata(300.0));
    public static readonly DependencyProperty PreviewHeightProperty =
        DependencyProperty.Register(nameof(PreviewHeight), typeof(double), typeof(TabOverview), new PropertyMetadata(180.0));
    public static readonly DependencyProperty NewCardHeightProperty =
        DependencyProperty.Register(nameof(NewCardHeight), typeof(double), typeof(TabOverview), new PropertyMetadata(220.0));

    public double CardWidth { get => (double)GetValue(CardWidthProperty); set => SetValue(CardWidthProperty, value); }
    public double PreviewHeight { get => (double)GetValue(PreviewHeightProperty); set => SetValue(PreviewHeightProperty, value); }
    public double NewCardHeight { get => (double)GetValue(NewCardHeightProperty); set => SetValue(NewCardHeightProperty, value); }

    /// <summary>Height ÷ width of the page area, so snapshots keep the page's shape.</summary>
    public double ContentAspect { get; set; } = 0.6;

    internal event Action<BrowserTab>? TabChosen;
    public event Action? NewTabChosen;
    public event Action? Dismissed;
    internal event Action<BrowserTab>? CloseRequested;

    private ObservableCollection<BrowserTab>? _tabs;
    private TabDragReorder? _drag;

    /// <summary>Set by the window: moves a tab in the list (drag a card to reorder).</summary>
    internal Func<BrowserTab, int, bool> MoveTab { set => _drag = new TabDragReorder(Cards, value, horizontalOnly: false); }

    public TabOverview()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Recompute();
        Cards.AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler(Cards_MouseLeftButtonUp), false);
        Cards.AddHandler(MouseUpEvent, new MouseButtonEventHandler(Cards_MouseUp), false);
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    internal void Open(ObservableCollection<BrowserTab> tabs, BrowserTab? current)
    {
        if (_tabs != tabs)
        {
            if (_tabs is not null) _tabs.CollectionChanged -= OnTabsChanged;
            _tabs = tabs;
            _tabs.CollectionChanged += OnTabsChanged;
        }
        Refresh();
        Visibility = Visibility.Visible;
        UpdateLayout();
        Recompute();
        Cards.SelectedItem = current;
        if (current is not null) Cards.ScrollIntoView(current);
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, FocusSelected);
    }

    public void Close() => Visibility = Visibility.Collapsed;

    private void OnTabsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!IsOpen) return;
        // A tab moved (dragging a card): move just that card. Rebuilding the list would replace every card on
        // screen, so the others would jump to their new places instead of gliding there.
        if (e.Action == NotifyCollectionChangedAction.Move && Cards.ItemsSource is ObservableCollection<object> items
            && e.OldStartingIndex is >= 0 and var from && from < items.Count - 1 && e.NewStartingIndex is >= 0 and var to && to < items.Count - 1)
        {
            items.Move(from, to);
            return;
        }
        var keep = Cards.SelectedItem;
        Refresh();
        Cards.SelectedItem = keep is BrowserTab t && _tabs!.Contains(t) ? t : _tabs!.FirstOrDefault(x => x.IsSelected);
        Recompute();
    }

    private void Refresh()
    {
        if (_tabs is null) return;
        Cards.ItemsSource = new ObservableCollection<object>(_tabs.Cast<object>().Append(NewTabCard.Instance));
        Header.Text = _tabs.Count == 1 ? "1 tab" : $"{_tabs.Count} tabs";
    }

    /// <summary>Picks 1–5 columns for the width, then sizes cards to fill the row and keep the page's shape.</summary>
    private void Recompute()
    {
        var available = Math.Max(200, ActualWidth - 48 - 18); // list padding + room for a scrollbar
        const double gap = 20;                                 // item margin on both sides
        var count = (_tabs?.Count ?? 0) + 1;
        var cols = Math.Clamp((int)Math.Round(available / 340), 1, 5);
        cols = Math.Max(1, Math.Min(cols, Math.Max(2, count)));
        var width = Math.Min(440, Math.Floor(available / cols - gap));
        CardWidth = width;
        PreviewHeight = Math.Round((width - 14) * Math.Clamp(ContentAspect, 0.45, 0.8));
        NewCardHeight = PreviewHeight + 34 + 6;
    }

    private void FocusSelected()
    {
        if (Cards.ItemContainerGenerator.ContainerFromItem(Cards.SelectedItem ?? Cards.Items[0]) is ListBoxItem item)
        {
            item.Focus();
            Keyboard.Focus(item);
        }
    }

    /// <summary>The snapshot area of a card, for the expand / shrink animations. Null if it isn't laid out.</summary>
    internal FrameworkElement? PreviewElementFor(BrowserTab tab) =>
        Cards.ItemContainerGenerator.ContainerFromItem(tab) is ListBoxItem item ? FindNamed(item, "PreviewHost") : null;

    internal ListBoxItem? ContainerFor(BrowserTab tab) => Cards.ItemContainerGenerator.ContainerFromItem(tab) as ListBoxItem;

    private static FrameworkElement? FindNamed(DependencyObject root, string name)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement fe && fe.Name == name) return fe;
            if (FindNamed(child, name) is { } found) return found;
        }
        return null;
    }

    private static object? ItemFrom(object source)
    {
        for (var d = source as DependencyObject; d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is ButtonBase) return null; // the close button handles its own click
            if (d is ListBoxItem item) return item.DataContext;
        }
        return null;
    }

    private void Choose(object? item)
    {
        if (item is BrowserTab tab) TabChosen?.Invoke(tab);
        else if (item is NewTabCard) NewTabChosen?.Invoke();
    }

    private void Cards_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled || _drag?.JustDragged == true) return; // the end of a drag isn't a click
        Choose(ItemFrom(e.OriginalSource));
    }

    private void Cards_MouseUp(object sender, MouseButtonEventArgs e)
    {
        // middle-click closes, like on the tab strip
        if (e.ChangedButton == MouseButton.Middle && ItemFrom(e.OriginalSource) is BrowserTab tab)
        {
            CloseRequested?.Invoke(tab);
            e.Handled = true;
        }
    }

    private void Cards_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter or Key.Space:
                Choose(Cards.SelectedItem);
                e.Handled = true;
                break;
            case Key.Delete when Cards.SelectedItem is BrowserTab tab:
                CloseRequested?.Invoke(tab);
                e.Handled = true;
                break;
            case Key.Escape:
                Dismissed?.Invoke();
                e.Handled = true;
                break;
        }
    }
}
