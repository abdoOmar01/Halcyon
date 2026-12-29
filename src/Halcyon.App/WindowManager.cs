using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Halcyon.App.Browser;
using Halcyon.App.Services;
using Halcyon.Core;

namespace Halcyon.App;

/// <summary>
/// Opens, restores and tracks the browser windows, and keeps the session file up to date while you browse.
/// Normal windows are saved; private ones never are.
/// </summary>
internal static class WindowManager
{
    private static readonly List<MainWindow> Open_ = [];
    /// <summary>Windows on their way out: no longer part of the session.</summary>
    private static readonly HashSet<MainWindow> Closing = [];
    private static MainWindow? _lastActive;
    private static DispatcherTimer? _saveTimer;

    public static IReadOnlyList<MainWindow> Windows => Open_;

    /// <summary>Restores the saved windows (or opens one), the startup URL going to the front-most.</summary>
    public static void Start(string? startupUrl, bool restoreAnyway = false, bool mayWelcome = false)
    {
        // Once, on a new profile. Started by a link instead, it waits for the next time.
        if (mayWelcome && startupUrl is null && AppServices.Settings.Current.WelcomePending)
        {
            AppServices.Settings.Update(s => s.WelcomePending = false);
            startupUrl = InternalPages.Url("welcome");
        }
        var saved = restoreAnyway || AppServices.Settings.Current.RestoreSession ? SessionStore.Load(AppPaths.SessionFile) : [];
        if (saved.Count == 0) { Open(isPrivate: false, startupUrl); return; }
        for (var i = 0; i < saved.Count; i++)
            Open(isPrivate: false, i == saved.Count - 1 ? startupUrl : null, saved[i]);
    }

    public static MainWindow Open(bool isPrivate, string? url = null, SessionWindow? restore = null) =>
        Open(new MainWindow(isPrivate, url, restore), restore is null && _lastActive is { IsLoaded: true } from ? from : null);

    private static MainWindow Open(MainWindow window, MainWindow? like)
    {
        if (like is not null) PlaceLike(window, like);
        Open_.Add(window);
        window.Activated += (_, _) => { if (!window.IsPrivate) _lastActive = window; };
        window.Closing += (_, e) =>
        {
            if (e.Cancel || PostponeForClearing(window, e)) return;
            OnClosing(window);
        };
        window.Closed += (_, _) => OnClosed(window);
        window.Show();
        if (!window.IsPrivate) RequestSave();
        return window;
    }

    /// <summary>A new window opens where the current one is: maximized if it is, else the same size, nudged down-right.</summary>
    private static void PlaceLike(MainWindow window, MainWindow from)
    {
        if (from.WindowState == WindowState.Maximized)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = from.RestoreBounds.Left + 30;
            window.Top = from.RestoreBounds.Top + 30;
            window.WindowState = WindowState.Maximized;
            return;
        }
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Width = from.ActualWidth;
        window.Height = from.ActualHeight;
        window.Left = from.Left + 30;
        window.Top = from.Top + 30;
    }

    /// <summary>A link from another app, or a second launch: the last window you used gets it.</summary>
    public static void HandleExternalLaunch(string? url)
    {
        var target = _lastActive is { } w && Open_.Contains(w) && !Closing.Contains(w)
            ? w
            : Open_.FirstOrDefault(x => !x.IsPrivate && !Closing.Contains(x));
        if (target is null) Open(isPrivate: false, url); // only private windows open: a normal one takes the link
        else target.HandleExternalLaunch(url);
    }

    // ---- Finding an open tab -------------------------------------------------------------------

    /// <summary>The tabs a search from this one may find, its own window's first: those of all normal windows, or only its own private window's.</summary>
    public static IEnumerable<BrowserTab> TabsInReach(BrowserTab? from)
    {
        if (from is null || Open_.FirstOrDefault(w => w.Tabs.Contains(from)) is not { } own) return [];
        return own.IsPrivate ? own.Tabs : own.Tabs.Concat(Open_.Where(w => w != own && !w.IsPrivate && !Closing.Contains(w)).SelectMany(w => w.Tabs));
    }

    /// <summary>Goes to an open tab, in whichever window it is. False if it has been closed since.</summary>
    public static bool SwitchTo(BrowserTab tab, BrowserTab? from)
    {
        if (!TabsInReach(from).Contains(tab)) return false;
        var window = Open_.First(w => w.Tabs.Contains(tab));
        var source = Open_.First(w => w.Tabs.Contains(from!));
        window.ShowTab(tab);
        if (tab != from) source.CloseIfUnused(from!);
        return true;
    }

    // ---- Moving a tab to another window ---------------------------------------------------------

    /// <summary>Moves a tab, with its running page, to another window of the same kind (normal or private). False if it can't go there.</summary>
    public static bool MoveTab(BrowserTab tab, MainWindow to, int index)
    {
        if (Open_.FirstOrDefault(w => w.Tabs.Contains(tab)) is not { } from || from == to || from.IsPrivate != to.IsPrivate
            || !tab.CanChangeWindow || Closing.Contains(to) || !Open_.Contains(to)) return false;
        from.Release(tab);
        to.Adopt(tab, index);
        if (to.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(to);
        to.Activate();
        if (from.Tabs.Count == 0) from.Close(); // only now: the last private window takes the private profile with it
        return true;
    }

    /// <summary>Moves a tab to a window of its own. Not the only tab of a window: it has one already.</summary>
    public static void MoveToNewWindow(BrowserTab tab)
    {
        if (Open_.FirstOrDefault(w => w.Tabs.Contains(tab)) is { Tabs.Count: > 1 } from && tab.CanChangeWindow)
            Open(new MainWindow(from.IsPrivate, moving: tab), from);
    }

    /// <summary>The same for a tab dropped at a point on screen. A window's only tab takes its window there.</summary>
    /// <param name="grab">Where on the tab the mouse holds it.</param>
    public static bool MoveToNewWindow(BrowserTab tab, Point screen, Vector grab)
    {
        if (Open_.FirstOrDefault(w => w.Tabs.Contains(tab)) is not { } from || !tab.CanChangeWindow) return false;
        if (from.Tabs.Count == 1) { from.PlaceUnder(screen, grab, from); return false; }
        var window = new MainWindow(from.IsPrivate, moving: tab);
        window.PlaceUnder(screen, grab, from);
        Open(window, like: null);
        return true;
    }

    /// <summary>The Halcyon window you'd click at this point; null if another app is on top there.</summary>
    public static MainWindow? WindowAt(Point screen)
    {
        var hwnd = Interop.Desktop.WindowAt(screen);
        return Open_.FirstOrDefault(w => new WindowInteropHelper(w).Handle == hwnd && !Closing.Contains(w));
    }

    // ---- Engine ----------------------------------------------------------------------------------

    private static readonly RetryLimit EngineRestarts = new(3, TimeSpan.FromMinutes(1));
    private static bool _restartingEngine;

    /// <summary>
    /// The engine's main process ended, taking every page with it. Each tab reports it, so the first report does the
    /// work for all: new views, starting with the tab showing in each window.
    /// </summary>
    public static void EngineExited()
    {
        if (_restartingEngine) return;
        _restartingEngine = true;
        Application.Current.Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                AppServices.Downloads.EngineExited();
                foreach (var w in Open_.ToList()) w.DropEngine();
                if (!EngineRestarts.TryAgain(DateTime.UtcNow))
                    Controls.AeroDialog.Show(_lastActive ?? Open_.FirstOrDefault(), new()
                    {
                        Heading = "The web engine keeps stopping", Icon = "IconInfo", OkText = "Try again", CancelText = null,
                        Message = "Your tabs are safe. If this goes on, restarting Windows or updating Microsoft Edge WebView2 may help.",
                    });
                await AppServices.InitWebAsync();
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or WebView2RuntimeNotFoundException) { }
            finally { _restartingEngine = false; }
            foreach (var w in Open_.ToList())
            {
                try { await w.RestartEngineAsync(); }
                catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or WebView2RuntimeNotFoundException) { }
            }
        });
    }

    // ---- Session -------------------------------------------------------------------------------

    /// <summary>Something changed: save in a couple of seconds (bursts of changes make one write).</summary>
    public static void RequestSave()
    {
        if (_saveTimer is null)
        {
            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveNow(); };
        }
        if (!_saveTimer.IsEnabled) _saveTimer.Start();
    }

    /// <summary>Restarting: the session is saved with every window in it, and closing them one by one mustn't change that.</summary>
    private static bool _sessionIsFinal;

    /// <summary>Closes Halcyon so that all its normal windows, not just the last one, come back at the next start.</summary>
    public static void CloseAllKeepingSession()
    {
        SaveNow();
        _sessionIsFinal = true;
        foreach (var w in Open_.ToList()) w.Close();
    }

    public static void SaveNow()
    {
        _saveTimer?.Stop();
        if (_sessionIsFinal) return;
        var windows = Open_.Where(w => !w.IsPrivate && !Closing.Contains(w))
            .Select(w => w.Snapshot()).OfType<SessionWindow>().ToList();
        // No normal window left (only private ones): keep what was saved when the last one closed.
        if (windows.Count == 0) return;
        SessionStore.Save(AppPaths.SessionFile, windows);
    }

    private static void OnClosing(MainWindow window)
    {
        if (window.IsPrivate) return;
        var others = Open_.Any(w => w != window && !w.IsPrivate && !Closing.Contains(w));
        Closing.Add(window);
        // Closing one of several windows drops it from the session; the last one is remembered for next time
        // (or, if you closed its last tab, nothing is: next start opens the home page).
        if (others) SaveNow();
        else
        {
            _saveTimer?.Stop();
            if (!_sessionIsFinal) SessionStore.Save(AppPaths.SessionFile, window.Snapshot() is { } last ? [last] : []);
        }
    }

    // ---- Clear on exit -------------------------------------------------------------------------

    /// <summary>Windows whose close already waited for the clearing (the second Close goes through).</summary>
    private static readonly HashSet<MainWindow> Cleared = [];

    /// <summary>
    /// The last normal window is closing and Settings say to clear things on exit: hold the close until it's done.
    /// Private windows don't count: their data was never kept.
    /// </summary>
    private static bool PostponeForClearing(MainWindow window, CancelEventArgs e)
    {
        var s = AppServices.Settings.Current;
        if (window.IsPrivate || !s.ClearsAnythingOnExit || Cleared.Contains(window)
            || Open_.Any(w => w != window && !w.IsPrivate && !Closing.Contains(w))) return false;
        e.Cancel = true;
        Cleared.Add(window);
        _ = ClearThenCloseAsync(window, s);
        return true;
    }

    private static async Task ClearThenCloseAsync(MainWindow window, Settings s)
    {
        var kinds = (CoreWebView2BrowsingDataKinds)0;
        if (s.ClearCookiesOnExit) kinds |= CoreWebView2BrowsingDataKinds.Cookies | CoreWebView2BrowsingDataKinds.AllDomStorage;
        if (s.ClearCacheOnExit) kinds |= CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage;
        if (s.ClearHistoryOnExit) kinds |= CoreWebView2BrowsingDataKinds.BrowsingHistory; // the engine's own record too
        if (s.ClearHistoryOnExit) AppServices.Db.History.Clear();
        if (s.ClearDownloadsOnExit) AppServices.Downloads.ForgetAll();

        if (kinds != 0)
        {
            // The tabs may already be gone (closing the last tab closes the window), so use a hidden engine view of
            // the normal profile on this still-open window.
            CoreWebView2Controller? controller = null;
            try
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                controller = await AppServices.WebEnv.CreateCoreWebView2ControllerAsync(hwnd).WaitAsync(TimeSpan.FromSeconds(5));
                controller.IsVisible = false;
                await controller.CoreWebView2.Profile.ClearBrowsingDataAsync(kinds).WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException)
            {
                // Couldn't clear this time; nothing else to do on the way out.
            }
            finally { controller?.Close(); }
        }
        window.Close();
    }

    private static void OnClosed(MainWindow window)
    {
        Open_.Remove(window);
        Closing.Remove(window);
        Cleared.Remove(window);
        if (_lastActive == window) _lastActive = Open_.LastOrDefault(w => !w.IsPrivate);
        if (window.IsPrivate && !Open_.Any(w => w.IsPrivate)) AppServices.Downloads.ForgetPrivate();
    }
}
