using System.Diagnostics;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Halcyon.App.Services;

namespace Halcyon.App;

public partial class App : Application
{
    private SingleInstance? _instance;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // A separate profile (data, engine profile, vault, session), run alongside the normal one: for testing.
        if (Environment.GetEnvironmentVariable("HALCYON_DATA_DIR") is { Length: > 0 } dataDir)
            Halcyon.Core.AppPaths.Root = System.IO.Path.GetFullPath(dataDir);

        _instance = new SingleInstance();
        if (!_instance.IsFirst && SingleInstance.Forward(e.Args.Length > 0 ? e.Args : ["--new-window"]))
        {
            Shutdown();
            return;
        }

        Halcyon.Core.AppPaths.MigrateFromSurf();
        AppServices.InitSync();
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

        WindowManager.Start(StartupUrl(e.Args));
        _instance.Listen(args => WindowManager.HandleExternalLaunch(StartupUrl(args)));
        SessionEnding += (_, _) => WindowManager.SaveNow(); // Windows signing out or shutting down
        _ = AppServices.AdBlock.LoadAndRefreshAsync();
    }

    private static string? StartupUrl(string[] args) => args.FirstOrDefault(a => !a.StartsWith('-'));

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        AppServices.Shutdown();
        base.OnExit(e);
    }
}
