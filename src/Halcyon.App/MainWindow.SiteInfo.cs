using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using Halcyon.App.Browser;
using Halcyon.App.Services;

namespace Halcyon.App;

/// <summary>The padlock's site info flyout, and the glass link-hover status pill.</summary>
public partial class MainWindow
{
    /// <summary>When the flyout last went closed (IsOpen=false, which is before its fade-out and Closed event).</summary>
    private DateTime _siteInfoClosedAt;
    private bool _siteInfoWatched;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr hwnd);

    // ---- Site info -----------------------------------------------------------------------------

    private void SiteInfoButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_siteInfoWatched)
        {
            _siteInfoWatched = true;
            System.ComponentModel.DependencyPropertyDescriptor
                .FromProperty(System.Windows.Controls.Primitives.Popup.IsOpenProperty, typeof(System.Windows.Controls.Primitives.Popup))
                .AddValueChanged(SiteInfoPopup, (_, _) => { if (!SiteInfoPopup.IsOpen) _siteInfoClosedAt = DateTime.UtcNow; });
        }
        // A second click closes it. The flyout usually closes itself on that click's mouse-down already,
        // so a click that lands just after it closed mustn't reopen it.
        if (SiteInfoPopup.IsOpen) { SiteInfoPopup.IsOpen = false; return; }
        if ((DateTime.UtcNow - _siteInfoClosedAt).TotalMilliseconds < 400) return;
        if (_vm.SelectedTab is not { IsInternal: false } tab) return;
        SiteInfoPopup.DataContext = SiteInfo.Create(tab);
        UpdateSiteInfoAdblock();
        SiteInfoPopup.IsOpen = true;
    }

    /// <summary>Takes the keyboard from the page, so Esc closes the flyout (and clicking back into the page does too).</summary>
    private void SiteInfoPopup_Opened(object? sender, EventArgs e)
    {
        // WPF focus alone is logical: Windows' focus would stay in the page's own window, which keeps the keys.
        if (PresentationSource.FromVisual(SiteInfoPanel) is System.Windows.Interop.HwndSource source) SetFocus(source.Handle);
        SiteInfoPanel.Focus();
    }

    private void SiteInfoPanel_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        SiteInfoPopup.IsOpen = false;
        FocusContent();
        e.Handled = true;
    }

    /// <summary>
    /// Popups that close on an outside click can't see clicks into the page (WebView2 is its own window and takes
    /// the mouse), so the page getting focus closes them instead.
    /// </summary>
    private void WebHost_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        SiteInfoPopup.IsOpen = false;
        DownloadsPopup.IsOpen = false;
        CloseVaultForPageFocus();
    }

    private void SiteInfoAdblock_Click(object sender, RoutedEventArgs e)
    {
        _vm.ToggleSiteAdblockCommand.Execute(null);
        UpdateSiteInfoAdblock();
    }

    private void UpdateSiteInfoAdblock()
    {
        if (!SiteInfoPopup.IsOpen && SiteInfoPopup.DataContext is null) return;
        var everywhere = AppServices.Settings.Current.AdBlock;
        SiteInfoAdblock.IsEnabled = everywhere;
        SiteInfoAdblock.IsChecked = _vm.IsSiteAdblockOn;
        SiteInfoBlocked.Text = !everywhere ? "Turned off for every site in Settings"
            : !_vm.IsSiteAdblockOn ? "Allowed on this site"
            : _vm.SelectedTab?.BlockedCount is 1 ? "1 blocked on this page"
            : $"{_vm.SelectedTab?.BlockedCount ?? 0} blocked on this page";
    }

    // ---- Link-hover status pill ------------------------------------------------------------------

    /// <summary>Shows the hovered link in a glass pill at the bottom-left of the page (bottom-right if the pointer is there).</summary>
    private void UpdateStatus()
    {
        var text = _vm.SelectedTab?.StatusText;
        if (string.IsNullOrEmpty(text) || _vm.IsTabOverviewOpen || !IsActive || WebHost.ActualWidth < 200)
        {
            HideStatus();
            return;
        }

        var maxWidth = Math.Min(620, WebHost.ActualWidth * 0.6);
        StatusLabel.Text = Halcyon.Core.UrlText.ShortenMiddle(text, (int)(maxWidth / 6.4));
        StatusPill.MaxWidth = maxWidth;
        StatusPill.Measure(new Size(maxWidth, double.PositiveInfinity));
        var size = StatusPill.DesiredSize;

        // Out of the way of the pointer: if it's over the bottom-left corner, use the bottom-right.
        var mouse = Mouse.GetPosition(WebHost);
        var y = WebHost.ActualHeight - size.Height - 6;
        var left = !(mouse.X < size.Width + 24 && mouse.Y > y - 30);
        StatusPopup.HorizontalOffset = left ? 6 : WebHost.ActualWidth - size.Width - 6;
        StatusPopup.VerticalOffset = y;

        if (!StatusPopup.IsOpen) StatusPopup.IsOpen = true;
        StatusPill.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
    }

    private void HideStatus()
    {
        if (!StatusPopup.IsOpen) return;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(200));
        fade.Completed += (_, _) =>
        {
            // Only close if nothing new appeared while fading.
            if (string.IsNullOrEmpty(_vm.SelectedTab?.StatusText) || !IsActive || _vm.IsTabOverviewOpen) StatusPopup.IsOpen = false;
        };
        StatusPill.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>Gone at once: the window moved (the popup wouldn't follow) or lost focus (popups float above other apps).</summary>
    private void HideStatusNow()
    {
        StatusPill.BeginAnimation(OpacityProperty, null);
        StatusPill.Opacity = 0;
        StatusPopup.IsOpen = false;
    }
}
