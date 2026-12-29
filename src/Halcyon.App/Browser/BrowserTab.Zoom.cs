using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Web.WebView2.Wpf;
using Halcyon.App.Services;
using Halcyon.Core;

namespace Halcyon.App.Browser;

/// <summary>Page zoom, remembered for each site (the steps are in <see cref="ZoomLevels"/>).</summary>
internal sealed partial class BrowserTab
{
    /// <summary>The zoom in percent. The address bar shows it when it isn't 100.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsZoomed))] public partial int Zoom { get; private set; } = ZoomLevels.Normal;
    public bool IsZoomed => Zoom != ZoomLevels.Normal;

    /// <summary>Levels chosen in private windows: forgotten when Halcyon closes.</summary>
    private static readonly Dictionary<string, int> PrivateZoom = [];
    /// <summary>One of those changed: other private tabs of that site follow. (Saved ones are followed through the settings.)</summary>
    public static event Action? PrivateZoomChanged;

    private int SavedZoom(string site) => ZoomLevels.Clamp(
        IsPrivate && PrivateZoom.TryGetValue(site, out var here) ? here
        : AppServices.Settings.Current.SiteZoom.TryGetValue(site, out var saved) ? saved : ZoomLevels.Normal);

    /// <summary>You chose a level: use it, and remember it for this site.</summary>
    public void SetZoom(int percent)
    {
        percent = ZoomLevels.Clamp(percent);
        ApplyZoom(percent);
        if (ZoomLevels.SiteOf(Core?.Source) is not { } site || SavedZoom(site) == percent) return;
        if (IsPrivate)
        {
            PrivateZoom[site] = percent;
            PrivateZoomChanged?.Invoke();
        }
        else AppServices.Settings.Update(s =>
        {
            if (percent == ZoomLevels.Normal) s.SiteZoom.Remove(site);
            else s.SiteZoom[site] = percent;
        });
    }

    /// <summary>The level for this site changed elsewhere: in another tab, or in Settings.</summary>
    public void FollowZoom()
    {
        if (_leaving is null && ZoomLevels.SiteOf(Core?.Source) is { } site) ApplyZoom(SavedZoom(site));
    }

    /// <summary>Another document is here: it gets its own site's level.</summary>
    private void ZoomForPage(string url) => ApplyZoom(ZoomLevels.SiteOf(url) is { } site ? SavedZoom(site) : ZoomLevels.Normal);

    private void ApplyZoom(int percent)
    {
        Zoom = percent;
        if (View is { } view && Percent(view) != percent) view.ZoomFactor = percent / 100.0;
    }

    private static int Percent(WebView2 view) => (int)Math.Round(view.ZoomFactor * 100);

    /// <summary>The engine changed the zoom by itself: you turned the wheel with Ctrl.</summary>
    private void OnZoomFactorChanged(WebView2 view)
    {
        if (view != View || Percent(view) == Zoom || _leaving is not null) return;
        var percent = Percent(view);
        // The engine takes this for a change to the current page only, and drops it as the next one loads. A level Halcyon sets
        // stays, but setting the one it's at already does nothing. So it's set a hair larger.
        view.ZoomFactor = percent / 100.0 * 1.00001;
        SetZoom(percent);
    }
}
