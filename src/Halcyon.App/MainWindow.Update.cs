using System.ComponentModel;
using System.Windows;
using Halcyon.App.Controls;
using Halcyon.App.Services;

namespace Halcyon.App;

/// <summary>"Restart to update": the dot on the menu button, and the item at the top of the menu.</summary>
public partial class MainWindow
{
    private void WatchForUpdate()
    {
        AppServices.Updater.PropertyChanged += OnUpdaterChanged;
        Closed += (_, _) => AppServices.Updater.PropertyChanged -= OnUpdaterChanged;
        ShowUpdateReady();
    }

    private void OnUpdaterChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Updater.State)) ShowUpdateReady();
    }

    private void ShowUpdateReady()
    {
        var ready = AppServices.Updater.State == UpdateState.Ready;
        UpdateDot.Visibility = UpdateItem.Visibility = UpdateSeparator.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        UpdateItem.Header = $"Restart to update to {AppServices.Updater.Version}";
        MenuButton.ToolTip = ready ? "Menu (an update is ready)" : "Menu";
    }

    private void UpdateItem_Click(object sender, RoutedEventArgs e) => RestartToUpdate();

    /// <summary>Restarts into the new version, asking first if that would lose something.</summary>
    internal void RestartToUpdate()
    {
        if (AppServices.Updater.State != UpdateState.Ready) return;
        var downloads = AppServices.Downloads.Items.Count(i => i.IsActive);
        var privateOpen = WindowManager.Windows.Any(w => w.IsPrivate);
        if (downloads > 0 || privateOpen)
        {
            var lost = (downloads, privateOpen) switch
            {
                (0, _) => "Your private windows will close, and their tabs won't come back.",
                (_, false) => "Downloads that are still running will stop.",
                _ => "Downloads that are still running will stop, and your private windows will close for good.",
            };
            if (!AeroDialog.Show(this, new()
            {
                Heading = "Restart Halcyon now?", Icon = "IconInfo", OkText = "Restart", CancelText = "Not now", SafeDefault = true,
                Message = lost + " Your other windows and tabs come back.\nIf you wait, the update goes in when you close Halcyon.",
            }).Ok) return;
        }
        App.RestartForUpdate();
    }
}
