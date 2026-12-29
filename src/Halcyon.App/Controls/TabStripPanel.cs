using System.Windows;
using System.Windows.Controls;

namespace Halcyon.App.Controls;

/// <summary>
/// Lays tabs out left-to-right at <see cref="MaxTabWidth"/>, shrinking them evenly when space runs out.
/// Pinned tabs (<see cref="PinnedProperty"/> on the item container) are narrow icon-only tabs at a fixed width.
/// </summary>
public sealed class TabStripPanel : Panel
{
    public static readonly DependencyProperty PinnedProperty = DependencyProperty.RegisterAttached(
        "Pinned", typeof(bool), typeof(TabStripPanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure | FrameworkPropertyMetadataOptions.AffectsParentArrange));
    public static bool GetPinned(DependencyObject d) => (bool)d.GetValue(PinnedProperty);
    public static void SetPinned(DependencyObject d, bool value) => d.SetValue(PinnedProperty, value);

    public double MaxTabWidth { get; set; } = 220;
    public double MinTabWidth { get; set; } = 44;
    public double PinnedTabWidth { get; set; } = 42;
    public double Overlap { get; set; } = 1;

    /// <summary>All but a tab that's being dragged somewhere else: the others close up.</summary>
    private IEnumerable<UIElement> Shown => InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed);
    private int PinnedCount => Shown.Count(GetPinned);

    private double TabWidth(double available)
    {
        var n = Shown.Count() - PinnedCount;
        if (n <= 0) return 0;
        if (double.IsInfinity(available)) return MaxTabWidth;
        var free = available - PinnedCount * (PinnedTabWidth - Overlap);
        return Math.Clamp((free + Overlap * (n - 1)) / n, MinTabWidth, MaxTabWidth);
    }

    private double WidthOf(UIElement child, double tab) => GetPinned(child) ? PinnedTabWidth : tab;

    protected override Size MeasureOverride(Size available)
    {
        var w = TabWidth(available.Width);
        double height = 0, total = 0;
        foreach (var child in Shown)
        {
            var cw = WidthOf(child, w);
            child.Measure(new Size(cw, available.Height));
            height = Math.Max(height, child.DesiredSize.Height);
            total += cw - Overlap;
        }
        return new Size(total == 0 ? 0 : total + Overlap, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var w = TabWidth(final.Width);
        double x = 0;
        foreach (var child in Shown)
        {
            var cw = WidthOf(child, w);
            child.Arrange(new Rect(x, 0, cw, final.Height));
            x += cw - Overlap;
        }
        return final;
    }
}
