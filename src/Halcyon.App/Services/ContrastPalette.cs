using System.Windows;
using System.Windows.Media;

namespace Halcyon.App.Services;

/// <summary>
/// The palette while a Windows contrast theme is on: only the user's own colours, nothing see-through, no gloss. What a fill
/// shows in the other themes (the tab you're on, the chosen menu item) is shown by an edge here, so the text on it stays readable.
/// Besides the palette's keys, it replaces the fixed brushes in Themes/Aero.xaml.
/// </summary>
internal static class ContrastPalette
{
    private readonly record struct Colours(Color Window, Color Text, Color Highlight, Color HighlightText, Color Face, Color FaceText, Color Disabled);

    /// <summary>Set HALCYON_CONTRAST to "black" or "white" to see it without changing Windows (testing).</summary>
    private static readonly string? Test = Environment.GetEnvironmentVariable("HALCYON_CONTRAST");

    public static bool IsOn => Test is "black" or "white" || SystemParameters.HighContrast;

    private static Colours Current => Test switch
    {
        "black" => new(Colors.Black, Colors.White, Color.FromRgb(0x1A, 0xEB, 0xFF), Colors.Black, Colors.Black, Colors.White, Color.FromRgb(0x3F, 0xF2, 0x3F)),
        "white" => new(Colors.White, Colors.Black, Color.FromRgb(0x37, 0x00, 0x6E), Colors.White, Colors.White, Colors.Black, Color.FromRgb(0x60, 0x00, 0x00)),
        _ => new(SystemColors.WindowColor, SystemColors.WindowTextColor, SystemColors.HighlightColor, SystemColors.HighlightTextColor,
                 SystemColors.ControlColor, SystemColors.ControlTextColor, SystemColors.GrayTextColor),
    };

    public static ResourceDictionary Create()
    {
        var c = Current;
        var d = new ResourceDictionary
        {
            ["IsDark"] = 0.2126 * c.Window.R + 0.7152 * c.Window.G + 0.0722 * c.Window.B < 128,
            ["GlowColor"] = c.Highlight,
            ["AccentColor"] = c.Highlight,
        };
        void Set(Color colour, params string[] keys)
        {
            var brush = new SolidColorBrush(colour);
            brush.Freeze();
            foreach (var key in keys) d[key] = brush;
        }
        Set(c.Window, "FrameBrush", "FallbackFrameBrush", "ToolbarBrush", "TabActiveBrush", "TabInactiveBrush", "TabHoverBrush", "OmniboxBrush",
            "PopupBrush", "HighlightBrush", "FocusEdgeBrush", "TrackBrush", "CardBrush", "OrbDisabledBrush", "PrivateBadgeBrush");
        Set(c.Text, "TextBrush", "SubtleTextBrush", "IconBrush", "TabBorderBrush", "ToolbarEdgeBrush", "OrbBorderBrush", "OmniboxBorderBrush",
            "DangerTextBrush", "CaptionEdgeBrush", "SwitchKnobBrush", "PrivateBadgeEdgeBrush");
        Set(c.Highlight, "AccentBrush", "OrbBrush", "HighlightEdgeBrush", "CardRingBrush", "CardHoverBrush", "CaptionBrush", "CaptionCloseBrush", "StarBrush", "StarEdgeBrush");
        Set(c.HighlightText, "OnOrbBrush");
        Set(c.Face, "ButtonFaceBrush");
        Set(c.FaceText, "ButtonTextBrush");
        Set(c.Disabled, "OrbDisabledGlyphBrush", "OrbDisabledEdgeBrush");
        d["OrbDisabledOpacity"] = 1.0;
        Set(Colors.Transparent, "GlossBrush", "SoftGlossBrush", "OverviewLightBrush");
        return d;
    }
}
