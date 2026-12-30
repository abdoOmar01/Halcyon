using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Web.WebView2.Core;
using Halcyon.App.Services;
using Halcyon.Core;

namespace Halcyon.App.Browser;

/// <summary>Popups the current page tried to open: any it opened by itself, and ads. <paramref name="Url"/> is the last one that can still be opened.</summary>
internal sealed record BlockedPopups(string? Site, string? Url, int Count);

/// <summary>Popup blocking: decides for each new window a page asks for (the rules are in <see cref="PopupPolicy"/>).</summary>
internal sealed partial class BrowserTab
{
    /// <summary>What the window's "Blocked a popup" bar shows; null when there's nothing to say.</summary>
    [ObservableProperty] public partial BlockedPopups? BlockedPopups { get; set; }

    /// <summary>Sites allowed from private windows: forgotten when Halcyon closes.</summary>
    private static readonly HashSet<string> PrivatePopupSites = [];

    private bool IsPopupSite(string site) =>
        HttpsOnly.IsExcepted(site, AppServices.Settings.Current.PopupAllowList) || (IsPrivate && HttpsOnly.IsExcepted(site, PrivatePopupSites));

    private void OnNewWindowRequested(CoreWebView2NewWindowRequestedEventArgs e)
    {
        var page = Core?.Source;
        var isAd = AppServices.AdBlock.ShouldBlock(e.Uri, Host, RequestType.Popup);
        if (PopupPolicy.Allows(e.IsUserInitiated, page, IsPopupSite, isAd)) { NewWindowRequested?.Invoke(this, e); return; }
        e.Handled = true; // with no window given, window.open() returns null, as with any popup blocker
        BlockedPopups = new BlockedPopups(PopupPolicy.SiteOf(page), PopupPolicy.CanOpenLater(e.Uri) ? e.Uri : BlockedPopups?.Url,
            (BlockedPopups?.Count ?? 0) + 1);
    }

    /// <summary>"Always allow" on the bar: this site's popups open from now on.</summary>
    public void AllowPopups(string site)
    {
        if (IsPrivate) PrivatePopupSites.Add(site);
        else if (!AppServices.Settings.Current.PopupAllowList.Contains(site)) AppServices.Settings.Update(s => s.PopupAllowList.Add(site));
    }
}
