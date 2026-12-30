using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Web.WebView2.Core;
using Halcyon.App.Browser;
using Halcyon.App.Services;
using Halcyon.Core;

namespace Halcyon.App;

internal interface IBrowserShell
{
    /// <summary>A private window: tabs use an in-memory profile and nothing is saved.</summary>
    bool IsPrivate { get; }
    BrowserTab OpenTab(string url, bool background = false);
    void Activate(BrowserTab tab);
    void ResetCosmetics();
    /// <summary>One of this window's tabs started a download (the window shows its flyout).</summary>
    void OnDownloadStarted(DownloadItem item);
}

/// <param name="Tab">The open tab to switch to; null for rows that open an address.</param>
internal sealed record SuggestionItem(string Text, string Detail, string Url, string Kind, BrowserTab? Tab = null)
{
    /// <summary>The row for screen readers: what it shows.</summary>
    public string Label => Kind == "suggest" ? Text : $"{Text}, {Detail}";
}

internal sealed partial class MainViewModel : ObservableObject, IBrowserShell, IDisposable
{
    public bool IsPrivate { get; }
    /// <summary>Something worth saving changed (tabs, pages, selection); the window manager saves a moment later.</summary>
    public event Action? SessionChanged;
    private readonly Action _onBookmarksChanged;
    private readonly Action _onThemeChanged;

    private readonly Stack<(string Url, int Index, List<NavEntry> History, int HistoryIndex)> _closed = new();
    private readonly DispatcherTimer _suspendTimer = new() { Interval = TimeSpan.FromMinutes(1) };

    public ObservableCollection<BrowserTab> Tabs { get; } = [];
    public ObservableCollection<Bookmark> Bookmarks { get; } = [];
    public ObservableCollection<SuggestionItem> Suggestions { get; } = [];
    public ObservableCollection<DownloadItem> Downloads => AppServices.Downloads.Items;

    [ObservableProperty] public partial BrowserTab? SelectedTab { get; set; }
    [ObservableProperty] public partial bool ShowBookmarksBar { get; set; }
    [ObservableProperty] public partial bool IsSiteAdblockOn { get; set; } = true;
    /// <summary>Compact layout: no tab strip, one top bar; tabs live in the Tab Overview.</summary>
    [ObservableProperty] public partial bool IsCompactLayout { get; set; }
    /// <summary>The Tab Overview is showing (the window runs the open/close animations).</summary>
    [ObservableProperty] public partial bool IsTabOverviewOpen { get; set; }
    public event Action<bool>? TabOverviewRequested;

    /// <summary>Set by the window: puts the tab's WebView2 into the visual tree and initializes it.</summary>
    public Func<BrowserTab, bool, Task>? AttachView { get; set; }
    public Action<BrowserTab>? DetachView { get; set; }
    /// <summary>Set by the window: takes the tab's WebView2 out of the visual tree, still running.</summary>
    public Action<BrowserTab>? ReleaseView { get; set; }
    public event Action? FindRequested;
    /// <summary>Something a key or a button did that only shows as a changed icon, for screen readers.</summary>
    public event Action<string>? Said;
    public event Action? CloseWindowRequested;
    public event Action<bool>? FullScreenRequested;
    public event Action<DownloadItem>? DownloadStarted;

    public MainViewModel(bool isPrivate = false)
    {
        IsPrivate = isPrivate;
        ShowBookmarksBar = AppServices.Settings.Current.ShowBookmarksBar;
        IsCompactLayout = AppServices.Settings.Current.TabLayout == "compact";
        ReloadBookmarks();
        _onBookmarksChanged = () =>
        {
            ReloadBookmarks();
            foreach (var t in Tabs) t.RefreshBookmarkState();
        };
        _onThemeChanged = () =>
        {
            foreach (var t in Tabs)
            {
                PageBridge.Push(t, "theme", PageBridge.ThemeInfo(t));
                _ = t.RefreshAppearanceAsync();
            }
        };
        AppServices.Db.Bookmarks.Changed += _onBookmarksChanged;
        AppServices.Settings.Changed += OnSettingsChanged;
        VaultService.StateChanged += OnVaultChanged;
        AppServices.AdBlock.Reloaded += ResetCosmetics;
        ThemeManager.Changed += _onThemeChanged;
        BrowserTab.PrivateZoomChanged += FollowZoom;
        Tabs.CollectionChanged += (_, _) => { SessionChanged?.Invoke(); MoveToNewWindowCommand.NotifyCanExecuteChanged(); };
        _suspendTimer.Tick += async (_, _) => await SuspendIdleTabsAsync();
        _suspendTimer.Start();
    }

    public void OnDownloadStarted(DownloadItem item) => DownloadStarted?.Invoke(item);

    /// <summary>The window closed: close its tabs and stop listening to app-wide events.</summary>
    public void Dispose()
    {
        _suspendTimer.Stop();
        AppServices.Db.Bookmarks.Changed -= _onBookmarksChanged;
        AppServices.Settings.Changed -= OnSettingsChanged;
        VaultService.StateChanged -= OnVaultChanged;
        AppServices.AdBlock.Reloaded -= ResetCosmetics;
        ThemeManager.Changed -= _onThemeChanged;
        BrowserTab.PrivateZoomChanged -= FollowZoom;
        foreach (var t in Tabs.ToList())
        {
            Unwatch(t);
            t.Close();
        }
    }

    private void ReloadBookmarks()
    {
        Bookmarks.Clear();
        foreach (var b in AppServices.Db.Bookmarks.Children(null)) Bookmarks.Add(b); // the bar: folders open as menus
    }

    private string _lastTheme = AppServices.Settings.Current.Theme;
    private bool _lastAdBlock = AppServices.Settings.Current.AdBlock;
    private (bool, string) _lastAppearance = (AppServices.Settings.Current.AeroWebTouches, AppServices.Settings.Current.ColorScheme);
    private bool _lastSounds = AppServices.Settings.Current.SoundEffects;

    /// <summary>Open Passwords pages redraw when the vault locks, unlocks or changes (in any window).</summary>
    private void OnVaultChanged()
    {
        foreach (var t in Tabs) if (t.InternalPage == "passwords") PageBridge.Push(t, "vault", null);
    }

    private void FollowZoom()
    {
        foreach (var t in Tabs) t.FollowZoom();
    }

    private void OnSettingsChanged(Settings s)
    {
        FollowZoom();
        ShowBookmarksBar = s.ShowBookmarksBar;
        IsCompactLayout = s.TabLayout == "compact";
        if (s.Theme != _lastTheme) { _lastTheme = s.Theme; ThemeManager.Apply(s.Theme); }
        if (s.AdBlock != _lastAdBlock) { _lastAdBlock = s.AdBlock; ResetCosmetics(); }
        if ((s.AeroWebTouches, s.ColorScheme) != _lastAppearance)
        {
            _lastAppearance = (s.AeroWebTouches, s.ColorScheme);
            foreach (var t in Tabs) _ = t.RefreshAppearanceAsync();
        }
        foreach (var t in Tabs)
            if (t.Core is { } c)
            {
                if (c.Settings.IsGeneralAutofillEnabled != s.AddressAutofill) c.Settings.IsGeneralAutofillEnabled = s.AddressAutofill;
                BrowserTab.ApplyTrackingPrevention(c);
                if (c.Settings.IsReputationCheckingRequired != s.SmartScreen) c.Settings.IsReputationCheckingRequired = s.SmartScreen;
            }
        if (s.SoundEffects != _lastSounds)
        {
            _lastSounds = s.SoundEffects;
            foreach (var t in Tabs) PageBridge.Push(t, "theme", PageBridge.ThemeInfo(t)); // open New Tab pages pop silently now, or not
        }
        UpdateSiteAdblock();
    }

    // ---- Tabs ------------------------------------------------------------------------------

    public void Activate(BrowserTab tab)
    {
        if (!Tabs.Contains(tab)) return;
        SelectedTab = tab;
        LeaveTabOverview();
    }

    /// <summary>You searched from an empty New Tab page and went to another tab: it has done its job. Closing the only tab would close the window.</summary>
    public void CloseIfUnused(BrowserTab tab)
    {
        if (Tabs.Count > 1 && tab.IsUnusedNewTab) RemoveTab(tab);
    }

    /// <summary>A command opened or picked a tab while the Tab Overview is up: go to it rather than leaving it behind the cards.</summary>
    private void LeaveTabOverview()
    {
        if (IsTabOverviewOpen) TabOverviewRequested?.Invoke(false);
    }

    public BrowserTab OpenTab(string url, bool background = false) => AddTab(new BrowserTab(url), background, Tabs.Count);

    /// <summary>Opens a page in a tab right after <paramref name="source"/>, as a popup from it would.</summary>
    public void OpenTabNextTo(BrowserTab source, string url) => AddTab(new BrowserTab(url), background: false, Tabs.IndexOf(source) + 1);

    private BrowserTab AddTab(BrowserTab tab, bool background, int index, bool create = true)
    {
        tab.Owner = this;
        Watch(tab);
        // Pinned tabs stay first: other tabs never land among them.
        index = tab.IsPinned ? Math.Min(index, PinnedCount) : Math.Max(index, PinnedCount);
        Tabs.Insert(Math.Clamp(index, 0, Tabs.Count), tab);
        if (create && !background) _ = AttachView?.Invoke(tab, true);
        if (!background || SelectedTab is null) SelectedTab = tab;
        if (!background) LeaveTabOverview();
        return tab;
    }

    private void Watch(BrowserTab tab)
    {
        tab.NewWindowRequested += OnNewWindowRequested;
        tab.CloseRequested += OnTabClosedItself;
        tab.OnlyDownloaded += LeaveDownloadTab;
        tab.FullScreenChanged += OnTabFullScreenChanged;
        tab.PropertyChanged += OnTabPropertyChanged;
    }

    /// <summary>The tab is closing, or another window has it from now on.</summary>
    private void Unwatch(BrowserTab tab)
    {
        tab.NewWindowRequested -= OnNewWindowRequested;
        tab.CloseRequested -= OnTabClosedItself;
        tab.OnlyDownloaded -= LeaveDownloadTab;
        tab.FullScreenChanged -= OnTabFullScreenChanged;
        tab.PropertyChanged -= OnTabPropertyChanged;
    }

    private void OnTabClosedItself(BrowserTab tab) => RemoveTab(tab); // no sound

    private void OnTabFullScreenChanged(BrowserTab tab, bool full)
    {
        if (tab == SelectedTab) FullScreenRequested?.Invoke(full);
    }

    // ---- To another window (see WindowManager.MoveTab) ---------------------------------------

    /// <summary>Lets go of a tab without closing it: its page keeps running, for <see cref="Adopt"/> in another window.</summary>
    public void Release(BrowserTab tab)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0) return;
        if (tab == SelectedTab) SelectedTab = Tabs.Count == 1 ? null : Tabs[index + 1 < Tabs.Count ? index + 1 : index - 1];
        Tabs.Remove(tab);
        Unwatch(tab);
        ReleaseView?.Invoke(tab);
    }

    /// <summary>Takes in a tab from another window, page and all, and goes to it.</summary>
    public void Adopt(BrowserTab tab, int index) => AddTab(tab, background: false, index);

    [RelayCommand(CanExecute = nameof(HasOtherTabs))]
    private void MoveToNewWindow(BrowserTab? tab)
    {
        if ((tab ?? SelectedTab) is { } t) WindowManager.MoveToNewWindow(t);
    }

    private bool HasOtherTabs(BrowserTab? tab) => Tabs.Count > 1;

    private async void OnNewWindowRequested(BrowserTab source, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // Hand the popup a real WebView so window.opener / OAuth flows keep working.
        var deferral = e.GetDeferral();
        try
        {
            var background = source.OpensInBackground();
            var index = Tabs.IndexOf(source) + 1;
            // Several links opened in the background line up in the order you clicked them.
            while (background && index < Tabs.Count && Tabs[index].OpenedBy == source) index++;
            var tab = AddTab(new BrowserTab(e.Uri) { OpenedBy = source, IsLoadedByEngine = true }, background, index, create: false);
            try { if (AttachView is not null) await AttachView(tab, false); }
            finally { tab.IsLoadedByEngine = false; }
            if (tab.Core is { } core) { e.NewWindow = core; e.Handled = true; }
        }
        finally { deferral.Complete(); }
    }

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender == SelectedTab && e.PropertyName is nameof(BrowserTab.Url)) UpdateSiteAdblock();
        if (e.PropertyName is nameof(BrowserTab.Url) or nameof(BrowserTab.Title) or nameof(BrowserTab.CanGoBack) or nameof(BrowserTab.CanGoForward))
            SessionChanged?.Invoke();
    }

    partial void OnSelectedTabChanged(BrowserTab? oldValue, BrowserTab? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.IsSelected = false;
            oldValue.LastActive = DateTime.UtcNow;
            _ = oldValue.CapturePreviewAsync(); // still on screen for this instant: snapshot it for the Tab Overview
        }
        SessionChanged?.Invoke();
        if (newValue is null) return;
        newValue.IsSelected = true;
        newValue.LastActive = DateTime.UtcNow;
        if (newValue is { View: null, IsLoadedByEngine: false }) _ = AttachView?.Invoke(newValue, true);
        newValue.Resume();
        UpdateSiteAdblock();
    }

    /// <summary>Halcyon orb / Ctrl+Shift+A. The window does the work (snapshots, animations).</summary>
    [RelayCommand]
    private void ToggleTabOverview() => TabOverviewRequested?.Invoke(!IsTabOverviewOpen);

    [RelayCommand] private void NewWindow() => WindowManager.Open(isPrivate: false);
    [RelayCommand] private void NewPrivateWindow() => WindowManager.Open(isPrivate: true);

    [RelayCommand]
    private void NewTab()
    {
        OpenTab(InternalPages.Url("newtab")); // focus goes to the page's search box once it loads
    }

    [RelayCommand]
    private void CloseTab(BrowserTab? tab)
    {
        if (RemoveTab(tab ?? SelectedTab)) SoundFx.Play(Sound.Tick);
    }

    /// <summary>A link opened a tab just to download a file: back to where the link was. The download goes on without the tab.</summary>
    private void LeaveDownloadTab(BrowserTab tab)
    {
        if (!Tabs.Contains(tab)) return;
        if (Tabs.Count == 1) { tab.Navigate(InternalPages.Url("newtab")); return; } // closing it would close the window
        if (tab == SelectedTab && tab.OpenedBy is { } from && Tabs.Contains(from)) SelectedTab = from;
        RemoveTab(tab, canReopen: false); // that would download the file again
    }

    private bool RemoveTab(BrowserTab? tab, bool canReopen = true)
    {
        if (tab is null || !Tabs.Contains(tab)) return false;
        var index = Tabs.IndexOf(tab);
        if (canReopen && (!tab.IsInternal || tab.Url != InternalPages.Url("newtab")))
            _closed.Push((tab.Url, index, [.. tab.NavHistory.Entries], tab.NavHistory.Index)); // Ctrl+Shift+T brings its history back too

        if (tab == SelectedTab && Tabs.Count > 1)
            SelectedTab = Tabs[index + 1 < Tabs.Count ? index + 1 : index - 1];
        Tabs.Remove(tab);
        Unwatch(tab);
        DetachView?.Invoke(tab);
        tab.Close();
        if (Tabs.Count == 0) CloseWindowRequested?.Invoke();
        return true;
    }

    [RelayCommand]
    private void ReopenClosedTab()
    {
        if (_closed.Count == 0) return;
        var (url, index, history, historyIndex) = _closed.Pop();
        var tab = new BrowserTab(url);
        if (history.Count > 0) tab.RestoreHistory(history, historyIndex);
        AddTab(tab, false, index);
    }

    private int PinnedCount => Tabs.Count(t => t.IsPinned);

    /// <summary>Drag-to-reorder: moves a tab, but only within its group (pinned tabs first, then the rest).</summary>
    public bool MoveTab(BrowserTab tab, int index)
    {
        var from = Tabs.IndexOf(tab);
        if (from < 0) return false;
        var pinned = PinnedCount;
        index = tab.IsPinned ? Math.Clamp(index, 0, pinned - 1) : Math.Clamp(index, pinned, Tabs.Count - 1);
        if (index == from) return false;
        Tabs.Move(from, index);
        return true;
    }

    /// <summary>Ctrl+Shift+PageUp / PageDown: what dragging a tab along the strip does.</summary>
    [RelayCommand]
    private void ShiftTab(string by)
    {
        if (SelectedTab is { } tab && int.TryParse(by, out var steps)) MoveTab(tab, Tabs.IndexOf(tab) + steps);
    }

    [RelayCommand]
    private void TogglePin(BrowserTab? tab)
    {
        tab ??= SelectedTab;
        if (tab is null) return;
        var from = Tabs.IndexOf(tab);
        if (tab.IsPinned)
        {
            tab.IsPinned = false;
            Tabs.Move(from, PinnedCount);   // first of the unpinned tabs
        }
        else
        {
            Tabs.Move(from, PinnedCount);   // last of the pinned tabs
            tab.IsPinned = true;
        }
        SessionChanged?.Invoke();
    }

    [RelayCommand] private void NextTab() => CycleTab(1);
    [RelayCommand] private void PreviousTab() => CycleTab(-1);

    private void CycleTab(int delta)
    {
        if (Tabs.Count < 2 || SelectedTab is null) return;
        SelectedTab = Tabs[(Tabs.IndexOf(SelectedTab) + delta + Tabs.Count) % Tabs.Count];
    }

    [RelayCommand]
    private void SelectTabNumber(string n)
    {
        if (Tabs.Count == 0 || !int.TryParse(n, out var i)) return;
        SelectedTab = i == 9 ? Tabs[^1] : Tabs[Math.Min(i - 1, Tabs.Count - 1)];
    }

    [RelayCommand]
    private void DuplicateTab(BrowserTab? tab)
    {
        tab ??= SelectedTab;
        if (tab is not null) AddTab(new BrowserTab(tab.Url, tab.Title), false, Tabs.IndexOf(tab) + 1);
    }

    [RelayCommand]
    private void CloseOtherTabs(BrowserTab? tab)
    {
        tab ??= SelectedTab;
        var closed = false;
        foreach (var t in Tabs.Where(t => t != tab).ToList()) closed |= RemoveTab(t);
        if (closed) SoundFx.Play(Sound.Tick);
    }

    [RelayCommand]
    private void ToggleMute(BrowserTab? tab) => (tab ?? SelectedTab)?.ToggleMute();

    // ---- Navigation ------------------------------------------------------------------------

    [RelayCommand]
    public void Navigate(string? text)
    {
        var url = Omnibox.Resolve(text, AppServices.Settings.Current.SearchTemplate);
        if (url is null) return;
        if (SelectedTab is null) OpenTab(url);
        else SelectedTab.Navigate(url);
        Suggestions.Clear();
    }

    // Through the tab: its history may include pages remembered from a previous session.
    [RelayCommand] private void Back() => SelectedTab?.GoBack();
    [RelayCommand] private void Forward() => SelectedTab?.GoForward();
    [RelayCommand] private void Home() => SelectedTab?.Navigate(AppServices.Settings.Current.HomeUrl);

    [RelayCommand]
    private void ReloadOrStop()
    {
        if (SelectedTab?.Core is not { } core) return;
        if (SelectedTab.IsLoading) core.Stop(); else core.Reload();
    }

    [RelayCommand] private void Reload() => SelectedTab?.Core?.Reload();

    [RelayCommand]
    private void HardReload() =>
        _ = SelectedTab?.Core?.CallDevToolsProtocolMethodAsync("Page.reload", "{\"ignoreCache\":true}");

    [RelayCommand]
    private void OpenPage(string name)
    {
        var url = InternalPages.Url(name);
        var existing = Tabs.FirstOrDefault(t => t.Url.StartsWith(url, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) SelectedTab = existing;
        else if (SelectedTab is { IsInternal: true } t && t.Url.StartsWith(InternalPages.Url("newtab"))) t.Navigate(url);
        else OpenTab(url);
        LeaveTabOverview(); // History, Settings, Downloads… show right away, even from the Tab Overview
    }

    [RelayCommand]
    private async Task ToggleReader()
    {
        var tab = SelectedTab;
        if (tab is null) return;
        if (tab.IsInReader)
        {
            if (tab.NavHistory.CanGoBack) tab.GoBack();
            else if (tab.ReaderSourceUrl is { } source) tab.Navigate(source);
        }
        else if (tab.IsReaderable) await tab.OpenReaderAsync();
    }

    /// <summary>Plain command (not a routed one) so it works from menus whatever has keyboard focus.</summary>
    [RelayCommand] private void Find() => FindRequested?.Invoke();

    [RelayCommand]
    private void DevTools()
    {
        if (SelectedTab?.Core is { Settings.AreDevToolsEnabled: true } core) core.OpenDevToolsWindow(); // off on the Passwords page
    }
    [RelayCommand] private void Print() => SelectedTab?.Core?.ShowPrintUI(CoreWebView2PrintDialogKind.Browser);

    /// <summary>"in", "out", or back to 100%.</summary>
    [RelayCommand]
    private void Zoom(string? change)
    {
        if (SelectedTab is { Core: not null } tab)
            tab.SetZoom(change is "in" or "out" ? ZoomLevels.Next(tab.Zoom, larger: change == "in") : ZoomLevels.Normal);
    }

    // ---- Bookmarks / ad-block -------------------------------------------------------------

    [RelayCommand]
    private void ToggleBookmark()
    {
        var tab = SelectedTab;
        if (tab is null || tab.IsInternal || string.IsNullOrEmpty(tab.Url)) return;
        var existing = AppServices.Db.Bookmarks.Find(tab.Url);
        if (existing is not null) AppServices.Db.Bookmarks.Remove(existing.Id);
        else AppServices.Db.Bookmarks.Add(tab.Url, tab.Title);
        Said?.Invoke(existing is null ? "Bookmark added" : "Bookmark removed");
    }

    [RelayCommand]
    private void OpenBookmark(Bookmark? b)
    {
        if (b is { IsFolder: false }) SelectedTab?.Navigate(b.Url);
    }

    [RelayCommand]
    private void OpenBookmarkInNewTab(Bookmark? b)
    {
        if (b is null) return;
        if (!b.IsFolder) { OpenTab(b.Url, background: true); return; }
        // A folder: the bookmarks directly in it (as Chrome and Firefox do), asking first if that's a lot of tabs.
        var links = AppServices.Db.Bookmarks.Children(b.Id).Where(x => !x.IsFolder).ToList();
        if (links.Count > 15 && !Controls.AeroDialog.Show(ActiveWindow(), new()
            {
                Heading = $"Open {links.Count} tabs?", Icon = "IconBookmarks", OkText = "Open them",
                Message = $"\"{b.Title}\" has {links.Count} bookmarks.",
            }).Ok) return;
        foreach (var l in links) OpenTab(l.Url, background: true);
    }

    private static System.Windows.Window? ActiveWindow() =>
        System.Windows.Application.Current.Windows.OfType<System.Windows.Window>().FirstOrDefault(w => w.IsActive)
        ?? System.Windows.Application.Current.MainWindow;

    [RelayCommand]
    private void RemoveBookmark(Bookmark? b)
    {
        if (b is null) return;
        if (b.IsFolder && AppServices.Db.Bookmarks.CountInside(b.Id) is > 0 and var n && !Controls.AeroDialog.Show(ActiveWindow(), new()
            {
                Heading = $"Remove \"{b.Title}\"?", Icon = "IconTrash", OkText = "Remove", SafeDefault = true,
                Message = n == 1 ? "The bookmark in it goes too." : $"The {n} bookmarks in it go too.",
            }).Ok) return;
        AppServices.Db.Bookmarks.Remove(b.Id);
    }

    [RelayCommand]
    private void ToggleSiteAdblock()
    {
        var host = SelectedTab?.Host;
        if (host is null || SelectedTab!.IsInternal) return;
        AppServices.AdBlock.SetSiteAllowed(host, !AppServices.AdBlock.IsAllowedSite(host));
        Said?.Invoke(AppServices.AdBlock.IsAllowedSite(host) ? "Ads allowed on this site" : "Ads blocked on this site");
        ResetCosmetics();
        SelectedTab.Core?.Reload();
    }

    private void UpdateSiteAdblock() =>
        IsSiteAdblockOn = AppServices.Settings.Current.AdBlock && !AppServices.AdBlock.IsAllowedSite(SelectedTab?.Host);

    public void ResetCosmetics()
    {
        foreach (var t in Tabs) t.ResetCosmetics();
        UpdateSiteAdblock();
    }

    // ---- Omnibox suggestions ---------------------------------------------------------------

    private CancellationTokenSource? _webSuggest;

    /// <summary>Open tabs, history and bookmarks at once; the search engine's suggestions slot in a moment later.</summary>
    public void UpdateSuggestions(string text)
    {
        _webSuggest?.Cancel();
        Suggestions.Clear();
        foreach (var item in SuggestionBuilder.Local(text, SelectedTab)) Suggestions.Add(item);
        if (Suggestions.Count == 0) return;
        _webSuggest = new CancellationTokenSource();
        _ = AddWebSuggestionsAsync(text, _webSuggest.Token);
    }

    private async Task AddWebSuggestionsAsync(string text, CancellationToken ct)
    {
        try
        {
            await Task.Delay(120, ct); // typing fast: only ask once the pause comes
            var web = SuggestionBuilder.Web(text, await SuggestService.GetAsync(text, ct));
            if (ct.IsCancellationRequested || Suggestions.Count == 0) return;
            // Insert (rather than rebuild) so the highlighted row stays highlighted.
            var seen = Suggestions.Select(s => s.Url).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var at = SuggestionBuilder.WebIndex(Suggestions);
            foreach (var row in web.Where(r => seen.Add(r.Url))) Suggestions.Insert(at++, row);
            while (Suggestions.Count > SuggestionBuilder.MaxRows) Suggestions.RemoveAt(Suggestions.Count - 1);
        }
        catch (OperationCanceledException) { }
    }

    // ---- Session & memory ------------------------------------------------------------------

    /// <summary>This window as saved in the session (null for private windows, which are never saved).</summary>
    public SessionWindow? Snapshot(SessionBounds? bounds, bool maximized)
    {
        if (IsPrivate) return null;
        var tabs = Tabs.Where(t => !string.IsNullOrEmpty(t.Url))
            .Select(t => new SessionTab(t.Url, t.Title, [.. t.NavHistory.Entries], t.NavHistory.Index, t.IsPinned)).ToList();
        return tabs.Count == 0 ? null : new SessionWindow(tabs, SelectedTab is null ? 0 : Math.Max(0, Tabs.IndexOf(SelectedTab)), bounds, maximized);
    }

    /// <summary>Fills the window: a saved window's tabs (lazily: only the selected tab gets a WebView now), then the
    /// startup URL, or the home page if nothing else.</summary>
    public void Start(string? startupUrl, SessionWindow? restore)
    {
        var settings = AppServices.Settings.Current;
        if (restore is { Tabs.Count: > 0 })
        {
            foreach (var t in restore.Tabs)
            {
                var tab = new BrowserTab(t.Url, t.Title) { IsPinned = t.Pinned };
                if (t.History is { Count: > 0 }) tab.RestoreHistory(t.History, t.HistoryIndex);
                AddTab(tab, background: true, Tabs.Count, create: false);
            }
            SelectedTab = Tabs[Math.Clamp(restore.Selected, 0, Tabs.Count - 1)];
        }
        if (startupUrl is not null) OpenTab(Omnibox.Resolve(startupUrl, settings.SearchTemplate) ?? settings.HomeUrl);
        else if (Tabs.Count == 0) OpenTab(settings.HomeUrl);
    }

    private async Task SuspendIdleTabsAsync()
    {
        var minutes = AppServices.Settings.Current.SuspendTabsAfterMinutes;
        if (minutes <= 0) return;
        var cutoff = DateTime.UtcNow - TimeSpan.FromMinutes(minutes);
        foreach (var t in Tabs.Where(t => !t.IsSelected && !t.IsSuspended && t.LastActive < cutoff).ToList())
            await t.TrySuspendAsync();
    }
}
