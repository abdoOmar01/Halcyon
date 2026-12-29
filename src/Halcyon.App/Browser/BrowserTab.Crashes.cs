using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Halcyon.App.Controls;
using Halcyon.App.Services;
using Halcyon.Core;

namespace Halcyon.App.Browser;

/// <summary>
/// When part of the engine fails: a crashed page is reloaded once, then gets a page saying so; a page that hangs is
/// yours to wait for or reload; and if the whole engine stops, every tab gets a new view (WindowManager.EngineExited).
/// </summary>
internal sealed partial class BrowserTab
{
    private readonly RetryLimit _crashReloads = new(1, TimeSpan.FromMinutes(1));
    /// <summary>The address whose next load is answered with the "This page crashed" page.</summary>
    private string? _crashPageFor;
    private bool _crashPageShown;
    private bool _askingToWait;
    /// <summary>You chose to reload a hanging page: its "crash" is ours, and doesn't count.</summary>
    private bool _reloadAsked;
    private DateTime _waitUntil;
    private static readonly TimeSpan AskAgainAfter = TimeSpan.FromSeconds(20);

    private void OnProcessFailed(WebView2 view, CoreWebView2ProcessFailedEventArgs e)
    {
        if (view != View) return; // from a view this tab has already replaced
        CrashReporter.EngineFailed(e);
        switch (e.ProcessFailedKind)
        {
            case CoreWebView2ProcessFailedKind.BrowserProcessExited:
                WindowManager.EngineExited();
                break;
            case CoreWebView2ProcessFailedKind.RenderProcessExited:
                IsLoading = false;
                Post(OnPageCrashed);
                break;
            case CoreWebView2ProcessFailedKind.RenderProcessUnresponsive:
                Post(AskToWait); // not from inside the engine's event: the dialog would hold it up
                break;
            // A crashed frame leaves the rest of the page alone, and the engine restarts its helpers itself.
        }
    }

    private void OnPageCrashed()
    {
        if (Core is not { } core) return;
        var asked = _reloadAsked;
        _reloadAsked = false;
        if (asked || _crashReloads.TryAgain(DateTime.UtcNow)) { core.Reload(); return; }
        if (_crashPageFor is not null)
        {
            // Our page never got its turn (a site's service worker can answer first): show it without the address.
            _crashPageFor = null;
            core.NavigateToString(ErrorPage.BuildCrashed(Url, atItsAddress: false));
            return;
        }
        _crashPageFor = Url;
        core.Reload(); // not a new navigation: that would add a second history entry for the same page
    }

    /// <summary>Answers a crashed page's next load with Halcyon's own page, so the address stays and Reload tries the site again.</summary>
    private bool TryServeCrashPage(CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (_crashPageFor is not { } url || e.ResourceContext != CoreWebView2WebResourceContext.Document
            || e.Request.Uri.Split('#')[0] != url.Split('#')[0]) return false;
        _crashPageFor = null;
        _crashPageShown = true;
        e.Response = OwnPage(ErrorPage.BuildCrashed(url, atItsAddress: true));
        return true;
    }

    /// <summary>A page of Halcyon's shown at a website's address: it may load nothing, from anywhere.</summary>
    private static CoreWebView2WebResourceResponse OwnPage(string html) => AppServices.WebEnv.CreateWebResourceResponse(
        new MemoryStream(System.Text.Encoding.UTF8.GetBytes(html)), 200, "OK",
        "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\n"
        + "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; img-src data:");

    /// <summary>The engine reports a hanging page every few seconds: ask once, and again only after a while.</summary>
    private void AskToWait()
    {
        if (_askingToWait || !IsSelected || DateTime.UtcNow < _waitUntil || Core is null || View is not { } view) return;
        _askingToWait = true;
        try
        {
            var reload = AeroDialog.Show(Window.GetWindow(view), new()
            {
                Heading = "This page isn't responding", Origin = Host, Icon = "IconInfo", OkText = "Reload", CancelText = "Wait", SafeDefault = true,
                Message = "You can wait for it, or reload it. Reloading loses anything you typed on the page.",
            }).Ok;
            if (reload && view == View && Core is { } core) _ = ReloadHungAsync(core);
        }
        finally
        {
            _askingToWait = false;
            _waitUntil = DateTime.UtcNow + AskAgainAfter;
        }
    }

    /// <summary>
    /// A hanging page can't take part in a reload, so its process is ended first; that arrives as a crash, which reloads.
    /// (Other tabs of the same site may share the process. They reload too.)
    /// </summary>
    private async Task ReloadHungAsync(CoreWebView2 core)
    {
        try
        {
            var frame = core.FrameId;
            var page = (await AppServices.WebEnv.GetProcessExtendedInfosAsync()).FirstOrDefault(p =>
                p.ProcessInfo.Kind == CoreWebView2ProcessKind.Renderer && p.AssociatedFrameInfos.Any(f => f.FrameId == frame));
            if (page is null) { core.Reload(); return; }
            using var process = System.Diagnostics.Process.GetProcessById(page.ProcessInfo.ProcessId);
            _reloadAsked = true;
            CrashReporter.PageWillEnd();
            process.Kill();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or COMException or System.ComponentModel.Win32Exception)
        {
            // It ended or came back by itself in the meantime.
        }
    }

    /// <summary>
    /// The engine is gone, and this tab's view with it. Back to how a restored tab starts: its address and history are
    /// kept, and it gets a new view when it's next shown. Returns the dead view, for the window to take down.
    /// </summary>
    public WebView2? LoseEngine()
    {
        var view = View;
        if (view is null) return null;
        View = null;
        _initialized = false; // from here on Core is null
        _prepared = null;
        _cosmeticScriptId = _aeroScriptId = _cosmeticHost = _enginePagesFor = _hostNavigationUrl = _crashPageFor = null;
        _historyLoadNavigationId = 0;
        _crashPageShown = false;
        StopUpgrade();
        _insecure = null;
        IsLoading = IsAudible = IsMuted = IsSuspended = IsReaderable = HasLoginForm = false;
        StatusText = "";
        Security = null;
        _pendingUrl = Url;
        if (NavHistory.Entries.Count > 0) RestoreHistory([.. NavHistory.Entries], NavHistory.Index);
        return view;
    }

    /// <summary>Disposes a view whose engine may already be gone.</summary>
    public static void DisposeDead(WebView2 view)
    {
        try { view.Dispose(); }
        catch (Exception ex) when (ex is InvalidOperationException or COMException) { }
    }
}
