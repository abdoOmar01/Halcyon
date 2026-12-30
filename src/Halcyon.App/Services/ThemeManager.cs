using System.Windows;
using System.Windows.Threading;
using Halcyon.Core;
using Microsoft.Win32;

namespace Halcyon.App.Services;

/// <summary>
/// Swaps the palette dictionary (Sky / Aqua / Amethyst / Night). Styles use DynamicResource, so this is live. While a Windows
/// contrast theme is on, its colours take the place of all of them (<see cref="ContrastPalette"/>).
/// </summary>
internal static class ThemeManager
{
    private static readonly Uri PrivateSource = new("pack://application:,,,/Themes/Private.xaml");
    private static ResourceDictionary? _current;
    private static bool _watching;
    /// <summary>The chosen theme, also while a contrast theme hides it.</summary>
    public static string Current { get; private set; } = "Sky";
    public static bool IsDark => _current?["IsDark"] is true;
    public static bool IsContrast { get; private set; }
    public static event Action? Changed;

    public static void Apply(string name)
    {
        if (!Settings.Themes.Contains(name)) name = "Sky";
        IsContrast = ContrastPalette.IsOn;
        var dict = IsContrast ? ContrastPalette.Create() : new ResourceDictionary { Source = new Uri($"pack://application:,,,/Themes/{name}.xaml") };
        var merged = Application.Current.Resources.MergedDictionaries;
        if (_current is not null) merged.Remove(_current);
        merged.Add(dict);
        _current = dict;
        Current = name;
        Watch();
        Changed?.Invoke();
    }

    /// <summary>Follows Windows when a contrast theme is turned on or off, or swapped for another one.</summary>
    private static void Watch()
    {
        if (_watching) return;
        _watching = true;
        var ui = Application.Current.Dispatcher;
        void OnChange(object? sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category is not (UserPreferenceCategory.Accessibility or UserPreferenceCategory.Color or UserPreferenceCategory.General)) return;
            // Later: WPF has to notice the new system colours first.
            ui.BeginInvoke(DispatcherPriority.Background, () => { if (IsContrast || ContrastPalette.IsOn) Apply(Current); });
        }
        SystemEvents.UserPreferenceChanged += OnChange;
        Application.Current.Exit += (_, _) => SystemEvents.UserPreferenceChanged -= OnChange; // a static event would keep it
    }

    /// <summary>The violet palette of private windows, over the app's theme but not over a contrast theme. Call again when the theme changes.</summary>
    public static void ApplyPrivate(ResourceDictionary resources)
    {
        var there = resources.MergedDictionaries.FirstOrDefault(d => d.Source == PrivateSource);
        if (IsContrast) { if (there is not null) resources.MergedDictionaries.Remove(there); }
        else if (there is null) resources.MergedDictionaries.Add(new ResourceDictionary { Source = PrivateSource });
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
