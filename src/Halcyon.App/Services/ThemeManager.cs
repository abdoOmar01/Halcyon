using System.Windows;
using Halcyon.Core;

namespace Halcyon.App.Services;

/// <summary>Swaps the palette dictionary (Sky / Aqua / Night). Styles use DynamicResource, so this is live.</summary>
internal static class ThemeManager
{
    private static ResourceDictionary? _current;
    public static string Current { get; private set; } = "Sky";
    public static bool IsDark => _current?["IsDark"] is true;
    public static event Action? Changed;

    public static void Apply(string name)
    {
        if (!Settings.Themes.Contains(name)) name = "Sky";
        var dict = new ResourceDictionary { Source = new Uri($"pack://application:,,,/Themes/{name}.xaml") };
        var merged = Application.Current.Resources.MergedDictionaries;
        if (_current is not null) merged.Remove(_current);
        merged.Add(dict);
        _current = dict;
        Current = name;
        Changed?.Invoke();
    }

    /// <summary>CSS hex color (#rrggbb) of a palette color, for internal HTML pages.</summary>
    public static string Css(string key) =>
        _current?[key] is System.Windows.Media.Color c ? Hex(c) : "#1c7fe0";

    /// <summary>The gradient stops of a palette brush as CSS colors (e.g. the orb's light → mid → dark).</summary>
    public static string[] CssStops(string brushKey) =>
        _current?[brushKey] is System.Windows.Media.GradientBrush b
            ? b.GradientStops.OrderBy(s => s.Offset).Select(s => Hex(s.Color)).ToArray()
            : ["#8fe1ff", "#2e8ae6", "#1253b3"];

    private static string Hex(System.Windows.Media.Color c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";
}
