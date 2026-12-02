using System.Windows;
using System.Windows.Threading;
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
    public static void Start(string? startupUrl)
    {
        var saved = AppServices.Settings.Current.RestoreSession ? SessionStore.Load(AppPaths.SessionFile) : [];
        if (saved.Count == 0) { Open(isPrivate: false, startupUrl); return; }
        for (var i = 0; i < saved.Count; i++)
            Open(isPrivate: false, i == saved.Count - 1 ? startupUrl : null, saved[i]);
    }

    public static MainWindow Open(bool isPrivate, string? url = null, SessionWindow? restore = null)
    {
        var window = new MainWindow(isPrivate, url, restore);
        if (restore is null && _lastActive is { IsLoaded: true } from) PlaceLike(window, from);
        Open_.Add(window);
        window.Activated += (_, _) => { if (!window.IsPrivate) _lastActive = window; };
        window.Closing += (_, e) => { if (!e.Cancel) OnClosing(window); };
        window.Closed += (_, _) => OnClosed(window);
        window.Show();
        if (!isPrivate) RequestSave();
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

    public static void SaveNow()
    {
        _saveTimer?.Stop();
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
            SessionStore.Save(AppPaths.SessionFile, window.Snapshot() is { } last ? [last] : []);
        }
    }

    private static void OnClosed(MainWindow window)
    {
        Open_.Remove(window);
        Closing.Remove(window);
        if (_lastActive == window) _lastActive = Open_.LastOrDefault(w => !w.IsPrivate);
        if (window.IsPrivate && !Open_.Any(w => w.IsPrivate)) AppServices.Downloads.ForgetPrivate();
    }
}
