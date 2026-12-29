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
    public static Updater Updater { get; private set; } = null!;
    public static CoreWebView2Environment WebEnv { get; private set; } = null!;
    public static IBrowserShell Shell { get; set; } = null!;

    public static string PagesFolder => Path.Combine(AppContext.BaseDirectory, "Pages");
    public static string FiltersFolder => Path.Combine(AppContext.BaseDirectory, "Filters");

    public static void InitSync()
    {
        Directory.CreateDirectory(AppPaths.Root);
        // Asked before anything is written: later, a new profile looks like any other.
        var isNew = !File.Exists(AppPaths.SettingsFile) && !File.Exists(AppPaths.Database) && !File.Exists(AppPaths.SessionFile);
        Settings = new SettingsStore();
        Db = new HalcyonDatabase(AppPaths.Database);
        if (Settings.Current.DataVersion < InternalUrlMigration.Version)
        {
            InternalUrlMigration.Run(Db, AppPaths.SessionFile);
            Settings.Update(s =>
            {
                s.HomePage = InternalPages.FromLegacy(s.HomePage);
                s.DataVersion = InternalUrlMigration.Version;
                s.WelcomePending = isNew;
            });
        }
        AdBlock = new AdBlocker(Settings);
        Downloads = new DownloadManager(Db, Settings);
        Updater = new Updater();
    }

    public static async Task InitWebAsync()
    {
        // Halcyon's own pages: halcyon://settings/ and so on, answered by BrowserTab.OnWebResourceRequested. A scheme of their
        // own rather than an https host, so the engine never treats them as websites (no SmartScreen lookups, no ad-block
        // styles, no extension matching). No web origin is allowed to request them. (The list can only be given here.)
        var scheme = new CoreWebView2CustomSchemeRegistration(InternalPages.Scheme)
        {
            HasAuthorityComponent = true,
            TreatAsSecure = true,
        };
        var options = new CoreWebView2EnvironmentOptions(customSchemeRegistrations: [scheme])
        {
            // No AI features, no SmartScreen lookups, no Edge sidebar or first-run promos (see EngineFlags).
            // HALCYON_ENGINE_ARGS replaces them (testing only, e.g. to compare with the engine's defaults).
            AdditionalBrowserArguments = Environment.GetEnvironmentVariable("HALCYON_ENGINE_ARGS") is { Length: > 0 } test ? test : EngineFlags.Arguments,
            EnableTrackingPrevention = true,
            AreBrowserExtensionsEnabled = false,
        };
        WebEnv = await CoreWebView2Environment.CreateAsync(null, AppPaths.WebData, options);
        EngineUpdate.Watch(WebEnv);
    }

    public static void Shutdown()
    {
        Db?.Dispose();
    }
}
