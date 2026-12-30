using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Halcyon.App.Browser;
using Halcyon.App.Controls;
using Halcyon.App.Services;
using Halcyon.Core;

namespace Halcyon.App;

/// <summary>Getting around without a mouse: the tab strip's keys, F6 from one part of the window to the next, and the flyouts.</summary>
public partial class MainWindow
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr hwnd);

    // ---- Tab strip ---------------------------------------------------------------------------

    /// <summary>
    /// The tab chosen with the arrow keys in the strip. Going to a tab otherwise puts you in its page, and you could never
    /// get past the next one.
    /// </summary>
    private BrowserTab? _keepInStrip;
    private bool _inStripKey;

    /// <summary>Whether going to this tab leaves the keyboard in the strip. Clicking into the page doesn't always tell WPF, so look where it is.</summary>
    private bool StaysInStrip(BrowserTab tab) => tab == _keepInStrip && (_inStripKey || TabStrip.IsKeyboardFocusWithin);

    private void TabStrip_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is not ListBoxItem { DataContext: BrowserTab tab }) return;
        _inStripKey = true;
        try { OnStripKey(tab, e); }
        finally { _inStripKey = false; }
    }

    private void OnStripKey(BrowserTab tab, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key is (Key.PageUp or Key.PageDown))
        {
            // The list would take these for itself (a page of tabs up or down). Moving the tab makes its item anew, without the focus.
            _keepInStrip = tab;
            _vm.SelectedTab = tab;
            _vm.ShiftTabCommand.Execute(e.Key == Key.PageUp ? "-1" : "1");
            FocusTabInStrip();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        var (tabs, i) = (_vm.Tabs, _vm.Tabs.IndexOf(tab));
        switch (e.Key)
        {
            case Key.Left: GoInStrip(tabs[(i - 1 + tabs.Count) % tabs.Count]); break;
            case Key.Right: GoInStrip(tabs[(i + 1) % tabs.Count]); break;
            case Key.Home: GoInStrip(tabs[0]); break;
            case Key.End: GoInStrip(tabs[^1]); break;
            case Key.Delete:
                // The view model goes to the same one. With no other, the window closes.
                _keepInStrip = tabs.Count == 1 ? null : tabs[i + 1 < tabs.Count ? i + 1 : i - 1];
                _vm.CloseTabCommand.Execute(tab);
                if (_keepInStrip is not null) FocusTabInStrip();
                break;
            case Key.Enter or Key.Space or Key.Down or Key.Escape: FocusContent(); break;
            case Key.Up: break;
            default: return;
        }
        e.Handled = true;
    }

    private void GoInStrip(BrowserTab tab)
    {
        _keepInStrip = tab;
        _vm.SelectedTab = tab;
        FocusTabInStrip();
    }

    private void FocusTabInStrip()
    {
        TabStrip.UpdateLayout(); // the tab may be new
        if (_vm.SelectedTab is { } tab && TabStrip.ItemContainerGenerator.ContainerFromItem(tab) is ListBoxItem item) item.Focus();
    }

    /// <summary>Tabbing into the strip lands on the tab you're on, not on the first or the last one.</summary>
    private void TabStrip_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus is ListBoxItem { DataContext: BrowserTab tab } && tab != _vm.SelectedTab && Keyboard.IsKeyDown(Key.Tab)
            && !(e.OldFocus is DependencyObject from && TabStrip.IsAncestorOf(from))) FocusTabInStrip();
    }

    private void TabStrip_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Not between two tabs, nor while the closed tab's place is empty for a moment (then there's no new focus yet).
        if (e.NewFocus is DependencyObject to && !TabStrip.IsAncestorOf(to)) _keepInStrip = null;
    }

    // ---- F6 ------------------------------------------------------------------------------------

    /// <summary>Page, address bar, tabs, bookmarks bar, blocked-popup bar, and round again; the ones that aren't there are skipped.</summary>
    private void NextPart(int step)
    {
        if (_beforeFullScreen is not null) return;
        if (_vm.IsTabOverviewOpen)
        {
            if (Overview.Search.IsKeyboardFocusWithin) Overview.FocusSelected(); else Overview.FocusSearch();
            return;
        }
        (bool There, bool Here, Func<bool> Go)[] parts =
        [
            (true, false, () => { GoToPage(); return true; }), // "here" is what's left when it's none of the others
            (!IsOnNewTabPage, Toolbar.IsKeyboardFocusWithin, () => { FocusOmnibox(); return true; }),
            (!_vm.IsCompactLayout, TitleBar.IsKeyboardFocusWithin, () => { FocusTabInStrip(); return true; }),
            (_vm.ShowBookmarksBar && _vm.Bookmarks.Count > 0, BookmarksBar.IsKeyboardFocusWithin, () => FocusFirst(BookmarksBar)),
            (PopupBar.IsVisible, PopupBar.IsKeyboardFocusWithin, () => FocusFirst(PopupBar)),
        ];
        var at = Math.Max(0, Array.FindIndex(parts, p => p.Here));
        for (var n = 1; n <= parts.Length; n++)
        {
            var part = parts[((at + step * n) % parts.Length + parts.Length) % parts.Length];
            if (part.There && part.Go()) return;
        }
    }

    private void GoToPage()
    {
        FocusContent();
        if (IsOnNewTabPage && _vm.SelectedTab is { Core: not null } tab) PageBridge.Push(tab, "focusSearch", null);
    }

    private static bool FocusFirst(FrameworkElement part) => part.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));

    // ---- Bookmarks bar -------------------------------------------------------------------------

    private void BookmarksBar_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is not Button { DataContext: Bookmark b } button || Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key is Key.Home or Key.End)
        {
            // The last one that fits, not the last one
            var shown = Enumerable.Range(0, BookmarksBar.Items.Count).Select(BookmarksBar.ItemContainerGenerator.ContainerFromIndex)
                .OfType<FrameworkElement>().Where(c => c.TranslatePoint(default, BookmarksBar).Y < c.ActualHeight / 2).ToList();
            if (shown.Count > 0) FocusFirst(e.Key == Key.Home ? shown[0] : shown[^1]);
            e.Handled = true;
            return;
        }
        if (e.Key is not (Key.Up or Key.Down)) return;
        // Bookmarks that don't fit are in rows below, out of sight. Down opens a folder, as in a menu bar.
        if (e.Key == Key.Down && b.IsFolder) Bookmark_Click(button, new RoutedEventArgs());
        e.Handled = true;
    }

    // ---- Menu and flyouts ----------------------------------------------------------------------

    private void OpenMenuFromKeyboard()
    {
        if (!Toolbar.IsVisible) return; // full screen
        MenuButton.Focus(); // out of the page first, or its window would get the arrow keys
        MenuButton_Click(MenuButton, new RoutedEventArgs());
    }

    /// <summary>The button a flyout was opened from with the keyboard; null if you were in the page, or used the mouse.</summary>
    private ButtonBase? _flyoutFrom;

    /// <summary>Takes the keyboard from the page (or the button) into a flyout that just opened.</summary>
    private void GiveKeyboard(FrameworkElement panel, UIElement? first = null)
    {
        _flyoutFrom = Keyboard.FocusedElement as ButtonBase;
        // WPF focus alone is logical: Windows' focus would stay in the page's own window, which keeps the keys.
        if (PresentationSource.FromVisual(panel) is HwndSource source) SetFocus(source.Handle);
        (first ?? panel).Focus();
    }

    /// <summary>Esc in a flyout: back to its button, or to the page.</summary>
    private void ReturnFromFlyout()
    {
        var from = _flyoutFrom;
        _flyoutFrom = null;
        if (from is not { IsVisible: true, IsEnabled: true } || Window.GetWindow(from) != this) { FocusContent(); return; }
        if (PresentationSource.FromVisual(this) is HwndSource source) SetFocus(source.Handle);
        from.Focus();
    }

    private bool _downloadsByItself;

    /// <summary>A download began: show it, without taking the keyboard from what you're doing.</summary>
    private void ShowDownloadsByItself()
    {
        if (_vm.Downloads.FirstOrDefault() is { } item) Announce.Say(DownloadsButton, $"Downloading {item.FileName}. Ctrl+Shift+J shows it.", "download");
        if (DownloadsPopup.IsOpen) return;
        _downloadsByItself = true;
        DownloadsPopup.IsOpen = true;
    }

    private void SayDownloadEnded(DownloadItem item)
    {
        if (IsActive) Announce.Say(DownloadsButton, $"{item.FileName}: {(item.IsDone ? "downloaded" : item.Status)}", "download"); // one window says it
    }

    private void DownloadsPopup_Opened(object? sender, EventArgs e)
    {
        if (!_downloadsByItself) GiveKeyboard(DownloadsPanel);
        _downloadsByItself = false;
    }

    private void DownloadsPanel_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        DownloadsPopup.IsOpen = false;
        ReturnFromFlyout();
        e.Handled = true;
    }
}
