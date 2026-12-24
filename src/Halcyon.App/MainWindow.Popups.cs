using System.Windows;

namespace Halcyon.App;

/// <summary>The "Blocked a popup" bar, above the page like the find bar.</summary>
public partial class MainWindow
{
    private void UpdatePopupBar()
    {
        var blocked = _vm.SelectedTab?.BlockedPopups;
        PopupBar.Visibility = blocked is null ? Visibility.Collapsed : Visibility.Visible;
        if (blocked is null) return;
        var site = blocked.Site ?? "this page";
        PopupText.Text = blocked.Count == 1 ? $"Blocked a popup from {site}" : $"Blocked {blocked.Count} popups from {site}";
        PopupOpen.Visibility = blocked.Url is null ? Visibility.Collapsed : Visibility.Visible;
        PopupOpen.Content = blocked.Count == 1 ? "Open" : "Open the last one";
        PopupOpen.ToolTip = blocked.Url is { } url ? Halcyon.Core.UrlText.ShortenMiddle(url, 90) : null;
        PopupAllow.Visibility = blocked.Site is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void PopupOpen_Click(object sender, RoutedEventArgs e) => FinishPopupBar(allow: false, open: true);
    private void PopupAllow_Click(object sender, RoutedEventArgs e) => FinishPopupBar(allow: true, open: true);
    private void PopupClose_Click(object sender, RoutedEventArgs e) => FinishPopupBar(allow: false, open: false);

    private void FinishPopupBar(bool allow, bool open)
    {
        if (_vm.SelectedTab is not { BlockedPopups: { } blocked } tab) return;
        tab.BlockedPopups = null;
        if (allow && blocked.Site is { } site) tab.AllowPopups(site);
        if (open && blocked.Url is { } url) _vm.OpenTabNextTo(tab, url);
        else FocusContent();
    }
}
