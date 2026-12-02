using System.IO;
using Microsoft.Web.WebView2.Core;
using Halcyon.Core;

namespace Halcyon.App.Services;

/// <summary>App-wide singletons. Small app, so a static locator beats a DI container.</summary>
internal static class AppServices
{
    public static SettingsStore Settings { get; private set; } = null!;
    public static HalcyonDatabase Db { get; private set; } = null!;
    public static AdBlocker AdBlock { get; private set; } = null!;
    public static DownloadManager Downloads { get; private set; } = null!;
    public static CoreWebView2Environment WebEnv { get; private set; } = null!;
    public static IBrowserShell Shell { get; set; } = null!;

    public static string PagesFolder => Path.Combine(AppContext.BaseDirectory, "Pages");
    public static string FiltersFolder => Path.Combine(AppContext.BaseDirectory, "Filters");

    public static void InitSync()
    {
        Directory.CreateDirectory(AppPaths.Root);
        Settings = new SettingsStore();
        Db = new HalcyonDatabase(AppPaths.Database);
        AdBlock = new AdBlocker(Settings);
        Downloads = new DownloadManager(Db, Settings);
    }

    public static async Task InitWebAsync()
    {
        var options = new CoreWebView2EnvironmentOptions
        {
            // No AI features, no SmartScreen lookups, no Edge sidebar or first-run promos (see EngineFlags).
            // HALCYON_ENGINE_ARGS replaces them (testing only, e.g. to compare with the engine's defaults).
            AdditionalBrowserArguments = Environment.GetEnvironmentVariable("HALCYON_ENGINE_ARGS") is { Length: > 0 } test ? test : EngineFlags.Arguments,
            EnableTrackingPrevention = true,
            AreBrowserExtensionsEnabled = false,
        };
        WebEnv = await CoreWebView2Environment.CreateAsync(null, AppPaths.WebData, options);
    }

    public static void Shutdown()
    {
        Db?.Dispose();
    }
}
