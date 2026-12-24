using System.IO;
using System.Net;
using System.Text;
using Microsoft.Web.WebView2.Core;
using Halcyon.App.Services;
using Halcyon.Core;

namespace Halcyon.App.Browser;

/// <summary>Builds Halcyon's Aero "can't load this page" document (replaces Edge's built-in error page).</summary>
internal static class ErrorPage
{
    private const string WifiOff =
        """<svg viewBox="0 0 24 24" fill="none" stroke="white" stroke-width="2.2" stroke-linecap="round"><path d="M2 8.5a15 15 0 0 1 20 0M5 12a10 10 0 0 1 14 0M8.5 15.5a5 5 0 0 1 7 0"/><circle cx="12" cy="19" r="1.2" fill="white"/><path d="M3 3l18 18"/></svg>""";
    private const string Cloud =
        """<svg viewBox="0 0 24 24" fill="none" stroke="white" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M7 18h10a4 4 0 0 0 .6-8 6 6 0 0 0-11.4 1.5A3.3 3.3 0 0 0 7 18z"/><path d="M10.6 11.4l3.6 3.6M14.2 11.4l-3.6 3.6"/></svg>""";
    private const string Lock =
        """<svg viewBox="0 0 24 24" fill="none" stroke="white" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><rect x="5" y="11" width="14" height="9" rx="2"/><path d="M8 11V8a4 4 0 0 1 8 0v3"/><path d="M12 14.5v2.5"/></svg>""";
    private const string Hourglass =
        """<svg viewBox="0 0 24 24" fill="none" stroke="white" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M7 3h10M7 21h10M8 3c0 4.5 4 6 4 9s-4 4.5-4 9M16 3c0 4.5-4 6-4 9s4 4.5 4 9"/><path d="M10 19.2c.6-1 1.3-1.5 2-1.5s1.4.5 2 1.5z" fill="white" stroke-width="1.2"/></svg>""";

    private const string Broken =
        """<svg viewBox="0 0 24 24" fill="none" stroke="white" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M6 3h8l5 5v4l-3 2-3-2-3 2-3-2-2 1.4V4a1 1 0 0 1 1-1z"/><path d="M5 17.5l2-1.3 3 2 3-2 3 2 3-2V20a1 1 0 0 1-1 1H6a1 1 0 0 1-1-1z"/></svg>""";

    /// <summary>Statuses that mean "nothing went wrong, the navigation just didn't finish" — keep quiet.</summary>
    public static bool ShouldShow(CoreWebView2WebErrorStatus status) =>
        status is not (CoreWebView2WebErrorStatus.OperationCanceled or CoreWebView2WebErrorStatus.ValidAuthenticationCredentialsRequired
            or CoreWebView2WebErrorStatus.ValidProxyAuthenticationRequired);

    public static string Build(CoreWebView2WebErrorStatus status, string url)
    {
        var host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url;
        Func<string, string> e = s => WebUtility.HtmlEncode(s);
        var (title, message, icon) = status switch
        {
            CoreWebView2WebErrorStatus.HostNameNotResolved =>
                ("Can't find this site", $"There's no website at {host} — check the address for typos, or search for it instead.", Cloud),
            CoreWebView2WebErrorStatus.Disconnected =>
                ("You're offline", "Halcyon can't reach the internet. Check your Wi-Fi or network cable, then try again.", WifiOff),
            CoreWebView2WebErrorStatus.Timeout =>
                ("This site is taking too long", $"{host} didn't answer in time. It may be busy or down for a moment.", Hourglass),
            CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect or CoreWebView2WebErrorStatus.CertificateExpired
                or CoreWebView2WebErrorStatus.ClientCertificateContainsErrors or CoreWebView2WebErrorStatus.CertificateRevoked
                or CoreWebView2WebErrorStatus.CertificateIsInvalid =>
                ("This connection isn't private", $"{host}'s security certificate isn't valid, so Halcyon stopped before sending anything. Someone could be trying to intercept your connection.", Lock),
            CoreWebView2WebErrorStatus.ConnectionReset or CoreWebView2WebErrorStatus.ConnectionAborted =>
                ("The connection dropped", $"The connection to {host} was interrupted.", Cloud),
            CoreWebView2WebErrorStatus.CannotConnect or CoreWebView2WebErrorStatus.ServerUnreachable =>
                ("Can't reach this site", $"{host} refused the connection or isn't responding.", Cloud),
            CoreWebView2WebErrorStatus.RedirectFailed =>
                ("This page isn't redirecting properly", $"{host} sent Halcyon around in circles.", Cloud),
            _ => ("This page couldn't load", $"Something went wrong while loading {host}.", Cloud),
        };

        var extra = new StringBuilder();
        if (status == CoreWebView2WebErrorStatus.HostNameNotResolved)
        {
            var search = string.Format(AppServices.Settings.Current.SearchTemplate, Uri.EscapeDataString(host));
            extra.Append($"""<a class="btn" href="{e(search)}">Search for {e(host)}</a>""");
        }

        return Fill(title, message, icon, url, u is { Scheme: "http" or "https" } ? url : "#", "Try again", extra.ToString(), status.ToString());
    }

    /// <summary>
    /// HTTPS-only mode's warning, shown in place of a plain-HTTP page. <paramref name="continueUrl"/> carries the
    /// tab's secret, so only this page's button can make an exception.
    /// </summary>
    public static string BuildInsecure(string url, string secureUrl, string continueUrl)
    {
        var host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url;
        var extra = $"""
            <a class="btn" href="#" onclick="history.length > 1 ? history.back() : location.replace('about:blank'); return false">Go back</a>
            <a class="btn danger" href="{WebUtility.HtmlEncode(continueUrl)}">Continue to the insecure site</a>
            """;
        return Fill("This site isn't secure",
            $"{host} doesn't offer a secure (HTTPS) connection, so others on the network could see or change what you send and receive there. Halcyon hasn't connected to it.",
            Lock, url, secureUrl, "Try the secure version", extra, "HTTPS-only mode · Settings → Privacy & security");
    }

    /// <summary>A page that crashed again right after being reloaded. Shown at the page's own address, its button reloads in place.</summary>
    public static string BuildCrashed(string url, bool atItsAddress) =>
        Fill("This page crashed",
            "Halcyon reloaded it, and it crashed again. Your other tabs are fine. You can try once more, or come back to it later.",
            Broken, url, atItsAddress ? "javascript:location.reload()" : url, "Reload", "", "The page's process stopped");

    private static string Fill(string title, string message, string icon, string url, string retry, string retryText, string extra, string code)
    {
        var host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url;
        Func<string, string> e = s => WebUtility.HtmlEncode(s);
        var bubbles = new StringBuilder();
        var rnd = new Random(host.GetHashCode());
        for (var i = 0; i < 12; i++)
        {
            var size = 14 + rnd.Next(44);
            bubbles.Append($"""<i style="width:{size}px;height:{size}px;left:{rnd.Next(100)}vw;animation-duration:{14 + rnd.Next(18)}s;animation-delay:-{rnd.Next(30)}s"></i>""");
        }

        var template = File.ReadAllText(Path.Combine(AppServices.PagesFolder, "error.html"));
        var css = File.ReadAllText(Path.Combine(AppServices.PagesFolder, "aero.css"));
        return template
            .Replace("{{CSS}}", css)
            .Replace("{{THEME}}", ThemeManager.Current.ToLowerInvariant())
            .Replace("{{TITLE}}", e(title))
            .Replace("{{MESSAGE}}", e(message))
            .Replace("{{URL}}", e(url))
            .Replace("{{RETRY}}", e(retry))
            .Replace("{{RETRYTEXT}}", e(retryText))
            .Replace("{{EXTRA}}", extra)
            .Replace("{{BUBBLES}}", bubbles.ToString())
            .Replace("{{ICON}}", icon)
            .Replace("{{CODE}}", e(code));
    }
}
