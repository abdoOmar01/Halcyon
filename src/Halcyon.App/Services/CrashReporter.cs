using System.Diagnostics;
using System.IO;
using Microsoft.Web.WebView2.Core;
using Halcyon.Core;

namespace Halcyon.App.Services;

/// <summary>
/// Writes unexpected errors to the local error log (<see cref="CrashLog"/>), which Settings shows under About. It only takes notes:
/// an error nobody handled still ends Halcyon, as before. Nothing is sent anywhere.
/// </summary>
internal static class CrashReporter
{
    private static CrashLog? _log;
    private static bool _running;
    private static readonly RetryLimit Background = new(5, TimeSpan.FromMinutes(1));
    private static readonly RetryLimit Engine = new(5, TimeSpan.FromMinutes(1));

    /// <summary>Call once the data folder is known (HALCYON_DATA_DIR), so a test's errors never land in the real one.</summary>
    public static void Start()
    {
        _log = new CrashLog(AppPaths.Root);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var details = e.ExceptionObject is Exception ex ? CrashLog.Describe(ex) : "An error without a type";
            // It's in the log now, so the next start needn't add that Halcyon was gone without closing.
            if (_log.Add("An error ended Halcyon.", Versions(), details) && _running) _log.Ended();
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            if (Background.TryAgain(DateTime.UtcNow))
                _log.Add("An error in background work. Halcyon went on.", Versions(), CrashLog.Describe(e.Exception));
        };
    }

    /// <summary>This process is the browser now, not a second launch that hands its link over.</summary>
    public static void BrowserStarted()
    {
        _running = true;
        _log?.Started(Versions());
    }

    /// <summary>The browser closed, or Windows is about to end it.</summary>
    public static void BrowserEnded()
    {
        if (_running) _log?.Ended();
    }

    // ---- The web engine -------------------------------------------------------------------------

    private static (string Details, DateTime At) _lastEngine;
    private static DateTime _pageMayEndUntil;

    /// <summary>Halcyon is about to end a hanging page's process itself, because you asked for that.</summary>
    public static void PageWillEnd() => _pageMayEndUntil = DateTime.UtcNow.AddSeconds(5);

    /// <summary>Part of the web engine failed. Every tab that used it says so; it's written down once.</summary>
    public static void EngineFailed(CoreWebView2ProcessFailedEventArgs e)
    {
        var now = DateTime.UtcNow;
        var kind = e.ProcessFailedKind;
        if (kind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive) return; // only slow: it may come back
        if (kind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.FrameRenderProcessExited && now < _pageMayEndUntil) return;
        string details;
        try
        {
            details = $"{kind}, reason: {e.Reason}, exit code: 0x{e.ExitCode:X8}";
            if (e.FailureSourceModulePath is { Length: > 0 } module) details += $", in {Path.GetFileName(module)}";
        }
        catch (Exception ex) when (ex is NotImplementedException or InvalidCastException or System.Runtime.InteropServices.COMException) { details = $"{kind}"; }
        if (details == _lastEngine.Details && now - _lastEngine.At < TimeSpan.FromSeconds(3)) return;
        _lastEngine = (details, now);
        if (Engine.TryAgain(now)) _log?.Add("Part of the web engine stopped. Halcyon went on.", Versions(), details);
    }

    // ---- Settings → About -----------------------------------------------------------------------

    public static object Info()
    {
        var (count, last) = _log?.Summary() ?? default;
        return new { count, last };
    }

    public static void Show()
    {
        if (_log is null || !File.Exists(_log.FilePath)) return;
        try { Process.Start(new ProcessStartInfo(_log.FilePath) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { Process.Start("explorer.exe", $"/select,\"{_log.FilePath}\""); } // no app for .txt files
    }

    public static void Delete() => _log?.Delete();

    private static string _engineVersion = "not started";

    private static string Versions()
    {
        // The engine only answers on the main thread, and not once it's gone: then it's the version seen last (first asked as Halcyon starts).
        try { if (AppServices.WebEnv is { } env) _engineVersion = env.BrowserVersionString; }
        catch (Exception e) when (e is InvalidOperationException or InvalidCastException or System.Runtime.InteropServices.COMException) { }
        return $"Halcyon {typeof(CrashReporter).Assembly.GetName().Version?.ToString(3)}, engine {_engineVersion}, Windows {Environment.OSVersion.Version}";
    }
}
