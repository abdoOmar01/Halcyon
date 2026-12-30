namespace Halcyon.Core;

/// <summary>
/// Which new windows a page may open. WebView2 turns the engine's own popup blocker off and leaves this to the app:
/// what you click opens, and what a page opens by itself doesn't, unless you allowed that site. An ad doesn't open by a click
/// either: pages open them when you click something else.
/// </summary>
public static class PopupPolicy
{
    /// <param name="userInitiated">The engine says it came from a click or key press on the page.</param>
    /// <param name="pageUrl">The page in the tab (not a frame inside it): the site you'd recognise and allow.</param>
    /// <param name="isAd">The filter lists know the address as an ad popup.</param>
    public static bool Allows(bool userInitiated, string? pageUrl, Func<string, bool> isAllowedSite, bool isAd = false) =>
        (userInitiated && !isAd) || InternalPages.IsInternal(pageUrl ?? "") || SiteOf(pageUrl) is { } site && isAllowedSite(site);

    /// <summary>The site a popup is blocked for, and how an exception is stored; null for pages that aren't on a website.</summary>
    public static string? SiteOf(string? pageUrl) =>
        Uri.TryCreate(pageUrl, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u.Host.Length > 0 ? HttpsOnly.HostKey(u.Host) : null;

    /// <summary>
    /// May a blocked popup still be opened from Halcyon's bar? Only web addresses: Halcyon opens it itself then, which
    /// would let a page reach addresses it can't open on its own (halcyon://, its old https://halcyon.local form, file://).
    /// </summary>
    public static bool CanOpenLater(string? url) => SiteOf(url) is not null && InternalPages.FromLegacy(url!) == url;
}
