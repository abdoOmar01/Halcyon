using Halcyon.App.Services;
using Velopack;

namespace Halcyon.App;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // The installer and updater start Halcyon with arguments of their own: those are answered here, before any
        // window or data file is opened. Never installs a waiting update from here: this may be a second launch (a link
        // clicked in another app) while you're using Halcyon. Updater does that, as Halcyon closes.
        VelopackApp.Build()
            .SetAutoApplyOnStartup(false)
            .OnAfterInstallFastCallback(_ => DefaultBrowser.Register())
            .OnAfterUpdateFastCallback(_ => DefaultBrowser.Register())
            .OnBeforeUninstallFastCallback(_ => DefaultBrowser.Unregister())
            .Run();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
