using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using Halcyon.App.Controls;
using Halcyon.App.Services;

namespace Halcyon.App;

/// <summary>
/// "Restart to update", for Halcyon itself or the web engine: the dot on the menu button, and the item at the top of the menu.
/// </summary>
public partial class MainWindow
{
    private void WatchForUpdate()
    {
        AppServices.Updater.PropertyChanged += OnUpdaterChanged;
        EngineUpdate.Changed += ShowUpdateReady;
        Closed += (_, _) =>
        {
            AppServices.Updater.PropertyChanged -= OnUpdaterChanged;
            EngineUpdate.Changed -= ShowUpdateReady;
        };
        ShowUpdateReady();
    }

    private void OnUpdaterChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Updater.State)) ShowUpdateReady();
    }

    /// <summary>One item for both: restarting into a new Halcyon starts the new engine too.</summary>
    private void ShowUpdateReady()
    {
        var halcyon = AppServices.Updater.State == UpdateState.Ready;
        var ready = halcyon || EngineUpdate.IsReady;
        UpdateDot.Visibility = UpdateItem.Visibility = UpdateSeparator.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        UpdateItem.Header = halcyon ? $"Restart to update to {AppServices.Updater.Version}" : "Restart to update the web engine";
        MenuButton.ToolTip = ready ? "Menu (an update is ready)" : "Menu (Alt+F)";
        AutomationProperties.SetName(MenuButton, ready ? "Menu, an update is ready" : "Menu");
    }

    private void UpdateItem_Click(object sender, RoutedEventArgs e)
    {
        if (AppServices.Updater.State == UpdateState.Ready) RestartToUpdate();
        else if (EngineUpdate.IsReady && MayRestart("If you wait, the new engine is used the next time you start Halcyon.")) App.RestartForEngine();
    }

    /// <summary>Restarts into the new version, asking first if that would lose something.</summary>
    internal void RestartToUpdate()
    {
        if (AppServices.Updater.State != UpdateState.Ready) return;
        if (MayRestart("If you wait, the update goes in when you close Halcyon.")) App.RestartForUpdate();
    }

    /// <summary>Asks if restarting would lose something; otherwise there's nothing to ask.</summary>
    private bool MayRestart(string ifYouWait)
    {
        var downloads = AppServices.Downloads.Items.Count(i => i.IsActive);
        var privateOpen = WindowManager.Windows.Any(w => w.IsPrivate);
        if (downloads == 0 && !privateOpen) return true;
        var lost = (downloads, privateOpen) switch
        {
            (0, _) => "Your private windows will close, and their tabs won't come back.",
            (_, false) => "Downloads that are still running will stop.",
            _ => "Downloads that are still running will stop, and your private windows will close for good.",
        };
        return AeroDialog.Show(this, new()
        {
            Heading = "Restart Halcyon now?", Icon = "IconInfo", OkText = "Restart", CancelText = "Not now", SafeDefault = true,
            Message = lost + " Your other windows and tabs come back.\n" + ifYouWait,
        }).Ok;
    }
}
