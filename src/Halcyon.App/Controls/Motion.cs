using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;

namespace Halcyon.App.Controls;

/// <summary>Whether things may move: Windows' "Animation effects" setting. Without it, everything goes straight to where it ends up.</summary>
public static class Motion
{
    /// <summary>Set HALCYON_NO_MOTION to 1 to act as if animations were off in Windows (testing).</summary>
    private static readonly bool ForcedOff = Environment.GetEnvironmentVariable("HALCYON_NO_MOTION") == "1";

    public static bool On => !ForcedOff && SystemParameters.ClientAreaAnimation;

    /// <summary>For bindings to <see cref="On"/>.</summary>
    public static event EventHandler<PropertyChangedEventArgs>? StaticPropertyChanged;

    static Motion() => SystemParameters.StaticPropertyChanged += (_, e) =>
    {
        if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) StaticPropertyChanged?.Invoke(null, new PropertyChangedEventArgs(nameof(On)));
    };

    /// <summary>How long an animation takes. None at all still ends it, so what waits for that goes on.</summary>
    public static TimeSpan Time(double milliseconds) => On ? TimeSpan.FromMilliseconds(milliseconds) : TimeSpan.Zero;

    // For styles. Templates can't look these up later, so they keep what was set when Halcyon started.
    public static Duration HoverIn { get; } = Time(120);
    public static Duration HoverOut { get; } = Time(160);
    public static Duration CardHover { get; } = Time(150);
    public static PopupAnimation Popup { get; } = On ? PopupAnimation.Fade : PopupAnimation.None;
}
