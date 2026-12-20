using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Halcyon.App.Services;
using Halcyon.Core;

namespace Halcyon.App.Browser;

/// <summary>
/// HTTPS-only mode. A plain http:// page is cancelled and loaded over HTTPS instead. If the secure version fails
/// (or never answers), the http address shows Halcyon's warning page, which is served locally, so nothing is sent
/// over the insecure connection until you choose "Continue to the insecure site" (an exception for that site).
/// </summary>
internal sealed partial class BrowserTab
{
    private sealed class HttpsAttempt
    {
        public required string From { get; init; }
        public required string To { get; init; }
        public ulong NavigationId { get; set; }
    }

    private HttpsAttempt? _upgrade;
    private DispatcherTimer? _upgradeTimer;
    /// <summary>The http address showing the warning, and the secret its "Continue" link must carry.</summary>
    private (string Url, string Token)? _insecure;

    /// <summary>Exceptions made in private windows: forgotten when Halcyon closes.</summary>
    private static readonly HashSet<string> PrivateHttpExceptions = [];
    /// <summary>How long the secure version gets to start answering before Halcyon gives up on it.</summary>
    private static readonly TimeSpan UpgradeTimeout = TimeSpan.FromSeconds(10);
    private static readonly string ContinuePrefix = InternalPages.Prefix + "insecure-continue/?t=";

    private bool IsHttpException(string host) =>
        HttpsOnly.IsExcepted(host, AppServices.Settings.Current.HttpsOnlyExceptions) || (IsPrivate && HttpsOnly.IsExcepted(host, PrivateHttpExceptions));

    private void AddHttpException(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return;
        var host = HttpsOnly.HostKey(u.Host);
        if (IsPrivate) { PrivateHttpExceptions.Add(host); return; }
        if (!AppServices.Settings.Current.HttpsOnlyExceptions.Contains(host))
            AppServices.Settings.Update(s => s.HttpsOnlyExceptions.Add(host));
    }

    /// <summary>Called first thing in NavigationStarting. Returns true when Halcyon has taken over this navigation.</summary>
    private bool HandleHttpsOnly(CoreWebView2NavigationStartingEventArgs e)
    {
        var uri = e.Uri;

        // The warning page's "Continue" link. It only counts with this tab's secret, so no page can press it for you.
        if (uri.StartsWith(ContinuePrefix, StringComparison.OrdinalIgnoreCase))
        {
            e.Cancel = true;
            if (_insecure is { } w && uri == ContinuePrefix + w.Token)
            {
                _insecure = null;
                AddHttpException(w.Url);
                Post(() => Navigate(w.Url));
            }
            return true;
        }

        if (!e.IsRedirected)
        {
            if (_upgrade is { NavigationId: 0 } up && uri == up.To)
            {
                up.NavigationId = e.NavigationId;
                StartUpgradeTimer(up);
            }
            else if (_upgrade is not null) StopUpgrade(); // you went somewhere else
            if (_insecure is { } w && uri != w.Url) _insecure = null;
        }

        if (!AppServices.Settings.Current.HttpsOnly) return false;
        var decision = HttpsOnly.Decide(uri, IsHttpException);
        if (decision == HttpsDecision.Allow) return false;

        var retrying = _insecure?.Url == uri // the warning page itself (or reloading it)
                       || (_upgrade is { } current && current.NavigationId == e.NavigationId) // the secure version sent us back to http
                       || e.NavigationKind == CoreWebView2NavigationKind.BackOrForward;
        if (decision == HttpsDecision.Upgrade && !retrying)
        {
            e.Cancel = true;
            var attempt = new HttpsAttempt { From = uri, To = HttpsOnly.Upgrade(uri) };
            StopUpgrade();
            _upgrade = attempt;
            Post(() => { if (_upgrade == attempt) Navigate(attempt.To); });
            return true;
        }

        // Show the warning in place of the page.
        StopUpgrade();
        if (_insecure?.Url != uri) _insecure = (uri, NewToken());
        if (!e.IsRedirected) return false; // the document request is answered locally (OnWebResourceRequested)
        e.Cancel = true; // a redirect: start a fresh navigation to the address, so it's the one answered locally
        Post(() => Navigate(uri));
        return true;
    }

    private void StartUpgradeTimer(HttpsAttempt attempt)
    {
        _upgradeTimer?.Stop();
        _upgradeTimer = new DispatcherTimer { Interval = UpgradeTimeout };
        _upgradeTimer.Tick += (_, _) =>
        {
            _upgradeTimer?.Stop();
            if (_upgrade != attempt) return;
            _upgrade = null;
            Core?.Stop();
            Post(() => ShowInsecureWarning(attempt.From));
        };
        _upgradeTimer.Start();
    }

    private void StopUpgrade()
    {
        _upgradeTimer?.Stop();
        _upgrade = null;
    }

    /// <summary>The secure version started arriving: no time limit any more.</summary>
    private void OnContentLoading(CoreWebView2ContentLoadingEventArgs e)
    {
        if (_upgrade is { } up && e.NavigationId == up.NavigationId) _upgradeTimer?.Stop();
    }

    /// <summary>Called when a navigation finishes. True if it was a failed upgrade, now showing the warning instead.</summary>
    private bool HandleUpgradeCompleted(CoreWebView2NavigationCompletedEventArgs e)
    {
        if (_upgrade is not { } up || e.NavigationId != up.NavigationId) return false;
        StopUpgrade();
        if (e.IsSuccess || !FallsBack(e.WebErrorStatus)) return false;
        Post(() => ShowInsecureWarning(up.From));
        return true;
    }

    /// <summary>
    /// Failures where the plain-HTTP site might still work. Not ones that would fail just the same over HTTP
    /// (no such site, offline), which get the normal error page.
    /// </summary>
    private static bool FallsBack(CoreWebView2WebErrorStatus status) => status is not (
        CoreWebView2WebErrorStatus.OperationCanceled or CoreWebView2WebErrorStatus.HostNameNotResolved
        or CoreWebView2WebErrorStatus.Disconnected or CoreWebView2WebErrorStatus.ValidAuthenticationCredentialsRequired
        or CoreWebView2WebErrorStatus.ValidProxyAuthenticationRequired);

    private void ShowInsecureWarning(string url)
    {
        _insecure = (url, NewToken());
        Navigate(url);
    }

    /// <summary>The current page is Halcyon's warning (not the site): it's kept out of history.</summary>
    private bool IsShowingInsecureWarning(string url) => _insecure?.Url == url;

    /// <summary>Answers the warning address's document request with the warning page itself; returns false for anything else.</summary>
    private bool TryServeInsecureWarning(CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (_insecure is not { } w || e.ResourceContext != CoreWebView2WebResourceContext.Document || e.Request.Uri != w.Url) return false;
        var html = ErrorPage.BuildInsecure(w.Url, HttpsOnly.Upgrade(w.Url), ContinuePrefix + w.Token);
        e.Response = AppServices.WebEnv.CreateWebResourceResponse(
            new MemoryStream(System.Text.Encoding.UTF8.GetBytes(html)), 200, "OK",
            "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\n"
            + "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; img-src data:");
        return true;
    }

    private static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    private static void Post(Action action) => Application.Current.Dispatcher.BeginInvoke(action);
}
