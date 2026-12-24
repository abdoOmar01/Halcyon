using Microsoft.Web.WebView2.Core;

namespace Halcyon.App.Browser;

/// <summary>
/// Ctrl+click and middle-click open a link behind the current tab. The engine asks for a new window without saying how
/// the link was clicked, so a small script in each page (and frame) reports such clicks just before. A page can't fake
/// one (only real clicks count), and all it could change is whether a tab it may open anyway is shown at once.
/// </summary>
internal sealed partial class BrowserTab
{
    private const string BackgroundClick = "halcyon:background-click";

    public const string LinkScript = $$"""
        (() => {
          if (!/^https?:|^about:|^file:/.test(location.protocol) || !window.chrome || !chrome.webview) return;
          const port = chrome.webview, post = port.postMessage; // kept: a page may replace them
          const report = (e) => {
            if (!e.isTrusted || e.shiftKey || !(e.button === 1 || (e.button === 0 && e.ctrlKey))) return;
            if (e.composedPath().some((n) => n instanceof Element && n.matches('a[href], area[href]'))) post.call(port, '{{BackgroundClick}}');
          };
          addEventListener('click', report, true);
          addEventListener('auxclick', report, true);
        })();
        """;

    private long _backgroundClickAt;
    private static readonly TimeSpan BackgroundClickLasts = TimeSpan.FromSeconds(1);

    /// <summary>A message from the page or one of its frames. True if it reported a background click.</summary>
    private bool TakeBackgroundClick(CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (e.WebMessageAsJson != $"\"{BackgroundClick}\"") return false;
        _backgroundClickAt = System.Diagnostics.Stopwatch.GetTimestamp();
        return true;
    }

    /// <summary>Was the new window just asked for by a Ctrl+click or middle-click? Counts once.</summary>
    public bool OpensInBackground()
    {
        var clicked = _backgroundClickAt != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(_backgroundClickAt) < BackgroundClickLasts;
        _backgroundClickAt = 0;
        return clicked;
    }

    /// <summary>Frames send their messages separately, and nested ones through the frame they're in.</summary>
    private void WatchFrame(CoreWebView2Frame frame)
    {
        frame.WebMessageReceived += (_, e) => TakeBackgroundClick(e);
        frame.FrameCreated += (_, e) => WatchFrame(e.Frame);
    }
}
