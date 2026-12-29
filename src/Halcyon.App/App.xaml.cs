using System.Diagnostics;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Halcyon.App.Services;
using Halcyon.Core;

namespace Halcyon.App;

public partial class App : Application
{
    private SingleInstance? _instance;
    private const string AfterRestoreArg = "--after-restore=";
    /// <summary>Started again by an update, of Halcyon or the web engine: all windows come back, whatever Settings say about reopening tabs.</summary>
    private const string AfterUpdateArg = "--after-update";
    /// <summary>Process ids, with commas between: what has to be gone before Halcyon starts.</summary>
    private const string WaitForArg = "--wait-for=";

    /// <summary>Set when a backup is waiting to be restored: Halcyon starts again as it exits.</summary>
    private static bool _restartAfterExit;

    /// <summary>Closes every window (saving as usual), then starts again, which swaps the restored files in.</summary>
    internal static void RestartForRestore()
    {
        _restartAfterExit = true;
        foreach (var w in WindowManager.Windows.ToList()) w.Close();
    }

    /// <summary>This is the running browser, not a second launch that handed its link over.</summary>
    private static bool _isBrowser;
    private static bool _restartForUpdate;
    private static bool _restartForEngine;
    /// <summary>The old engine, when an update is why Halcyon restarts (see <see cref="EngineUpdate.ProcessId"/>).</summary>
    private static int? _oldEngine;

    /// <summary>Closes every window, installs the downloaded update, and starts again with the same windows and tabs.</summary>
    internal static void RestartForUpdate()
    {
        _restartForUpdate = true;
        _oldEngine = EngineUpdate.ProcessId();
        WindowManager.CloseAllKeepingSession();
    }

    /// <summary>The same, but only for a new version of the web engine: nothing to install.</summary>
    internal static void RestartForEngine()
    {
        _restartForEngine = true;
        _oldEngine = EngineUpdate.ProcessId();
        WindowManager.CloseAllKeepingSession();
    }

    private static void WaitForExit(int pid, int milliseconds)
    {
        try { using var old = Process.GetProcessById(pid); old.WaitForExit(milliseconds); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { } // already gone
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // A separate profile (data, engine profile, vault, session), run alongside the normal one: for testing.
        if (Environment.GetEnvironmentVariable("HALCYON_DATA_DIR") is { Length: > 0 } dataDir)
            Halcyon.Core.AppPaths.Root = System.IO.Path.GetFullPath(dataDir);
        CrashReporter.Start();

        // Windows opening a link: nothing in it may pass for one of the options below.
        var options = LinkArgument.IsLink(e.Args) ? [] : e.Args;

        // Started by a restore: wait for the old Halcyon to finish closing (it holds the files and the single-instance channel).
        if (options.FirstOrDefault(a => a.StartsWith(AfterRestoreArg, StringComparison.Ordinal)) is { } after
            && int.TryParse(after[AfterRestoreArg.Length..], out var oldPid))
            WaitForExit(oldPid, 20_000);
        foreach (var id in options.FirstOrDefault(a => a.StartsWith(WaitForArg, StringComparison.Ordinal))?[WaitForArg.Length..].Split(',') ?? [])
            if (int.TryParse(id, out var pid)) WaitForExit(pid, 10_000);

        _instance = new SingleInstance();
        if (!_instance.IsFirst && SingleInstance.Forward(e.Args.Length > 0 ? e.Args : ["--new-window"]))
        {
            Shutdown();
            return;
        }

        Halcyon.Core.AppPaths.MigrateFromSurf();
        var restored = false;
        try { restored = Halcyon.Core.Backup.ApplyPending(Halcyon.Core.AppPaths.Root); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"Halcyon couldn't restore the backup: {ex.Message}\n\nIt will try again next time it starts.",
                "Halcyon", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        AppServices.InitSync();
        if (restored) AppServices.Settings.Update(s => s.WelcomePending = false); // someone who already uses Halcyon
        ThemeManager.Apply(AppServices.Settings.Current.Theme);

        try
        {
            await AppServices.InitWebAsync();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            var r = MessageBox.Show(
                "Halcyon needs the Microsoft Edge WebView2 Runtime, which isn't installed.\n\nOpen the download page now?",
                "Halcyon", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (r == MessageBoxResult.Yes)
                Process.Start(new ProcessStartInfo("https://developer.microsoft.com/microsoft-edge/webview2/") { UseShellExecute = true });
            Shutdown(1);
            return;
        }

        _isBrowser = true;
        if (_instance.IsFirst) CrashReporter.BrowserStarted(); // not next to one that hangs: that one is still running
        WindowManager.Start(LinkArgument.From(e.Args), restoreAnyway: options.Contains(AfterUpdateArg), mayWelcome: !LinkArgument.IsLink(e.Args));
        _instance.Listen(OnLaunchedAgain);
        SessionEnding += (_, _) => // Windows signing out or shutting down
        {
            WindowManager.SaveNow();
            AppServices.Updater.WindowsIsEnding();
            CrashReporter.BrowserEnded(); // Windows may not wait for the rest
        };
        _ = AppServices.AdBlock.LoadAndRefreshAsync();
        AppServices.Updater.Start();
    }

    private static void OnLaunchedAgain(string[] args)
    {
        var url = LinkArgument.From(args);
        if (url is null && LinkArgument.IsLink(args)) return; // not something a link may open
        WindowManager.HandleExternalLaunch(url);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_isBrowser) VaultService.ClearCopied();
        _instance?.Dispose();
        AppServices.Shutdown();
        CrashReporter.BrowserEnded();
        if (_restartAfterExit && Environment.ProcessPath is { } exe)
            Process.Start(new ProcessStartInfo(exe, AfterRestoreArg + Environment.ProcessId) { UseShellExecute = false });
        else if (_restartForEngine && Environment.ProcessPath is { } same)
            Process.Start(new ProcessStartInfo(same, [AfterUpdateArg, $"{WaitForArg}{Environment.ProcessId},{_oldEngine}"]) { UseShellExecute = false });
        else if (_isBrowser) AppServices.Updater.InstallOnExit(_restartForUpdate, AfterUpdateArg, WaitForArg + _oldEngine);
        base.OnExit(e);
    }
}
