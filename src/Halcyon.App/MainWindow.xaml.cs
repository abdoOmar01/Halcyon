using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Halcyon.App.Browser;
using Halcyon.App.Controls;
using Halcyon.App.Interop;
using Halcyon.App.Services;
using Halcyon.Core;

namespace Halcyon.App;

public partial class MainWindow : Window
{

    private readonly MainViewModel _vm;
    private readonly string? _startupUrl;
    private readonly SessionWindow? _restore;
    /// <summary>A private window: violet palette, in-memory profile, never saved.</summary>
    public bool IsPrivate { get; }
    private BrowserTab? _watchedTab;
    private bool _omniboxEdited;
    private bool _settingOmniboxText;
    private (WindowState State, WindowStyle Style)? _beforeFullScreen;

    internal MainWindow(bool isPrivate = false, string? startupUrl = null, SessionWindow? restore = null, BrowserTab? moving = null)
    {
        InitializeComponent();
        IsPrivate = isPrivate;
        _startupUrl = startupUrl;
        _restore = restore;
        _vm = new MainViewModel(isPrivate) { AttachView = AttachViewAsync, DetachView = DetachView, ReleaseView = ReleaseView };
        DataContext = _vm;
        InitVault();
        if (isPrivate)
        {
            // Window-level palette: wins over the app theme for everything in this window.
            ThemeManager.ApplyPrivate(Resources);
            SetBinding(TitleProperty, new System.Windows.Data.Binding("SelectedTab.Title")
            {
                StringFormat = "{0} — Halcyon (Private)",
                FallbackValue = "Halcyon (Private)",
            });
        }
        if (restore?.Bounds is { } b && IsOnScreen(b))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = b.Left; Top = b.Top; Width = b.Width; Height = b.Height;
        }
        if (restore?.Maximized == true) WindowState = WindowState.Maximized;

        _vm.SessionChanged += WindowManager.RequestSave;
        LocationChanged += (_, _) => { WindowManager.RequestSave(); HideStatusNow(); };
        Deactivated += (_, _) => HideStatusNow();
        SizeChanged += (_, _) => WindowManager.RequestSave();

        _vm.PropertyChanged += OnViewModelPropertyChanged;
        _vm.CloseWindowRequested += Close;
        _vm.FullScreenRequested += SetFullScreen;
        _vm.DownloadStarted += _ => ShowDownloadsByItself();
        ThemeManager.Changed += ApplyBackdrop;

        // A window restored maximized starts that way (no StateChanged), so apply the maximized inset here too.
        SourceInitialized += (_, _) => { ApplyBackdrop(); UpdateWindowState(); };
        Loaded += (_, _) =>
        {
            if (moving is null) _vm.Start(_startupUrl, _restore);
            else if (!WindowManager.MoveTab(moving, this, 0)) { Close(); return; } // closed in the meantime
            StartProgressAnimation();
        };
        StateChanged += (_, _) => { UpdateWindowState(); WindowManager.RequestSave(); };
        WatchForUpdate();
        Closed += (_, _) =>
        {
            DisposeSpare(); // a private window's spare would otherwise keep the private profile alive
            ThemeManager.Changed -= ApplyBackdrop;
            _vm.Dispose();
        };
        UpdateOmniboxHint();

        // Ctrl+L / Alt+D focus the address bar.
        InputBindings.Add(new KeyBinding(new RelayAction(FocusOmnibox), Key.L, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayAction(FocusOmnibox), Key.D, ModifierKeys.Alt));
        // F6 goes round the window (MainWindow.Keyboard.cs): from the page, the address bar comes first.
        InputBindings.Add(new KeyBinding(new RelayAction(() => NextPart(1)), Key.F6, ModifierKeys.None));
        InputBindings.Add(new KeyBinding(new RelayAction(() => NextPart(-1)), Key.F6, ModifierKeys.Shift));
        InputBindings.Add(new KeyBinding(new RelayAction(OpenMenuFromKeyboard), Key.F, ModifierKeys.Alt));
        InputBindings.Add(new KeyBinding(new RelayAction(() => DownloadsPopup.IsOpen = !DownloadsPopup.IsOpen), Key.J, ModifierKeys.Control | ModifierKeys.Shift));

        _vm.FindRequested += ShowFind;
        _vm.Said += text => Announce.Say(Toolbar, text, "toolbar");
        AppServices.Downloads.Finished += SayDownloadEnded;
        Closed += (_, _) => AppServices.Downloads.Finished -= SayDownloadEnded;
        _vm.TabOverviewRequested += open => _ = open ? OpenOverviewAsync() : ReturnFromOverviewAsync();
        Overview.TabChosen += tab => _ = ChooseFromOverviewAsync(tab);
        Overview.Dismissed += () => _ = ReturnFromOverviewAsync();
        Overview.NewTabChosen += () => { SoundFx.Play(Sound.SwishClose); CloseOverviewNow(); _vm.NewTabCommand.Execute(null); };
        Overview.CloseRequested += tab => _vm.CloseTabCommand.Execute(tab);
        Overview.MoveTab = _vm.MoveTab;
        // Drag tabs along the strip, or out of it.
        _ = new TabDragReorder(TabStrip, _vm.MoveTab, horizontalOnly: true) { Out = new TabDragOut(TitleBar), Ended = FocusContent };
        Loaded += (_, _) => ApplyLayout();
    }

    /// <summary>This window for the session file (null if private or empty).</summary>
    public SessionWindow? Snapshot()
    {
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        var bounds = r.IsEmpty || r.Width < 100 ? null : new SessionBounds(r.Left, r.Top, r.Width, r.Height);
        return _vm.Snapshot(bounds, WindowState == WindowState.Maximized);
    }

    /// <summary>Saved bounds still on a screen (a monitor may have been unplugged since)?</summary>
    private static bool IsOnScreen(SessionBounds b) =>
        b.Width >= 520 && b.Height >= 200
        && b.Left + 80 < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth
        && b.Left + b.Width - 80 > SystemParameters.VirtualScreenLeft
        && b.Top >= SystemParameters.VirtualScreenTop - 10
        && b.Top + 40 < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight;

    internal IReadOnlyList<BrowserTab> Tabs => _vm.Tabs;
    internal void CloseIfUnused(BrowserTab tab) => _vm.CloseIfUnused(tab);
    internal void Release(BrowserTab tab) => _vm.Release(tab);
    internal void Adopt(BrowserTab tab, int index) => _vm.Adopt(tab, index);

    /// <summary>Goes to one of this window's tabs, and brings the window to the front.</summary>
    internal void ShowTab(BrowserTab tab)
    {
        if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this); // maximized again, if it was
        if (!IsActive) Activate();
        _vm.Activate(tab);
        if (!_vm.IsTabOverviewOpen) FocusContent();
    }

    /// <summary>Another launch of Halcyon forwarded a URL (or nothing): open it here and come to the front.</summary>
    internal void HandleExternalLaunch(string? url)
    {
        if (url is null) _vm.NewTabCommand.Execute(null);
        else _vm.OpenTab(Halcyon.Core.Omnibox.Resolve(url, AppServices.Settings.Current.SearchTemplate) ?? AppServices.Settings.Current.HomeUrl);
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;  // reliably win the foreground race, then let go
        Topmost = false;
        Focus();
    }

    // ---- Glass -------------------------------------------------------------------------------

    private void ApplyBackdrop()
    {
        if (IsPrivate) ThemeManager.ApplyPrivate(Resources); // a contrast theme may have come or gone
        var contrast = ThemeManager.IsContrast;
        var ok = Dwm.Apply(this, contrast ? Dwm.Backdrop.None : Dwm.Backdrop.Acrylic, ThemeManager.IsDark || (IsPrivate && !contrast)) && !contrast;
        Dwm.HideNativeCaptionButtons(this);
        Frame.SetResourceReference(Border.BackgroundProperty, ok ? "FrameBrush" : "FallbackFrameBrush");
    }

    private void UpdateWindowState()
    {
        var maximized = WindowState == WindowState.Maximized;
        Frame.Padding = !maximized ? new Thickness(0) : _beforeFullScreen is null ? Dwm.MaximizedInset(this) : Dwm.FullScreenInset(this);
    }

    private void SetFullScreen(bool full)
    {
        if (full && _beforeFullScreen is null)
        {
            _beforeFullScreen = (WindowState, WindowStyle);
            TitleRow.Height = new GridLength(0);
            Toolbar.Visibility = Visibility.Collapsed;
            Root.RowDefinitions[2].Height = new GridLength(0);
            WindowStyle = WindowStyle.None;
            if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal; // re-maximize to cover the taskbar
            WindowState = WindowState.Maximized;
            UpdateWindowState();
        }
        else if (!full && _beforeFullScreen is { } prev)
        {
            _beforeFullScreen = null;
            Toolbar.Visibility = Visibility.Visible;
            ApplyLayout();
            Root.RowDefinitions[2].Height = GridLength.Auto;
            WindowStyle = prev.Style;
            Dwm.HideNativeCaptionButtons(this);
            WindowState = prev.State;
            UpdateWindowState();
        }
    }

    // ---- Layout: classic tab strip or compact single bar ----------------------------------

    private void ApplyLayout()
    {
        if (_beforeFullScreen is not null) return; // fullscreen hides the chrome itself; re-applied on exit
        var compact = _vm.IsCompactLayout;
        TitleRow.Height = new GridLength(compact ? 0 : 38);
        TitleBar.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        Toolbar.BorderThickness = new Thickness(0, compact ? 0 : 1, 0, 0);
        // Capped in compact mode so wide windows keep draggable bar on both sides of the address bar.
        OmniboxFrame.MaxWidth = compact ? 900 : double.PositiveInfinity;

        // The drag (caption) area is the title row in classic mode and the whole bar in compact mode.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            var chrome = (System.Windows.Shell.WindowChrome)System.Windows.Shell.WindowChrome.GetWindowChrome(this).Clone();
            chrome.CaptionHeight = _vm.IsCompactLayout ? Toolbar.ActualHeight : 38;
            System.Windows.Shell.WindowChrome.SetWindowChrome(this, chrome);
        });
    }

    // ---- Tab Overview ---------------------------------------------------------------------

    private bool _overviewBusy;

    private Rect PageArea => new(0, 0, WebHost.ActualWidth, WebHost.ActualHeight);

    private Rect BoundsInZoomLayer(FrameworkElement element) =>
        element.TransformToVisual(ZoomLayer).TransformBounds(new Rect(element.RenderSize));

    /// <summary>Snapshot the current page, hide the pages, show the cards, and shrink the page into its card.</summary>
    private async Task OpenOverviewAsync()
    {
        if (_overviewBusy || Overview.IsOpen || _beforeFullScreen is not null) return;
        _overviewBusy = true;
        try
        {
            CloseFind();
            CloseSuggestions();
            DownloadsPopup.IsOpen = false;
            var current = _vm.SelectedTab;
            if (current is not null) await current.CapturePreviewAsync();

            var page = PageArea;
            Overview.ContentAspect = page.Height / Math.Max(1, page.Width);
            _vm.IsTabOverviewOpen = true;
            ShowSelected();
            Overview.Opacity = 1;
            SoundFx.Play(Sound.SwishOpen);
            Overview.Open(_vm.Tabs, current);

            if (current?.Preview is not null && Overview.PreviewElementFor(current) is { } target && Overview.ContainerFor(current) is { } card)
            {
                card.Opacity = 0;
                Overview.Opacity = 0;
                Fade(Overview, 1, 150);
                await ZoomAsync(current.Preview, page, BoundsInZoomLayer(target), 0, 9, 180);
                card.Opacity = 1;
                ZoomLayer.Children.Clear();
            }
        }
        finally { _overviewBusy = false; }
    }

    /// <summary>Expand the chosen card to fill the page area, then switch to that tab.</summary>
    private async Task ChooseFromOverviewAsync(BrowserTab tab)
    {
        if (_overviewBusy || !Overview.IsOpen) return;
        _overviewBusy = true;
        SoundFx.Play(Sound.SwishClose);
        try
        {
            if (Overview.PreviewElementFor(tab) is { } source && Overview.ContainerFor(tab) is { } card)
            {
                var from = BoundsInZoomLayer(source);
                card.Opacity = 0;
                Fade(Overview, 0, 150);
                await ZoomAsync(tab.Preview, from, PageArea, 9, 0, 180);
                card.Opacity = 1;
            }
            CloseOverviewNow();
            if (_vm.SelectedTab != tab) _vm.SelectedTab = tab;
            ShowSelected();
            FocusContent();
            await Task.Delay(80); // let the page paint under the zoomed snapshot before removing it
            ZoomLayer.Children.Clear();
        }
        finally { _overviewBusy = false; }
    }

    private Task ReturnFromOverviewAsync() =>
        _vm.SelectedTab is { } tab ? ChooseFromOverviewAsync(tab) : Task.CompletedTask;

    private void CloseOverviewNow()
    {
        if (!Overview.IsOpen) return;
        Overview.BeginAnimation(OpacityProperty, null);
        Overview.Opacity = 1;
        Overview.Close();
        _vm.IsTabOverviewOpen = false;
        ShowSelected();
    }

    private static void Fade(UIElement element, double to, int ms) =>
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(to, Motion.Time(ms))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });

    /// <summary>Animates a snapshot (or a glass panel if there is none) from one rectangle to another.</summary>
    private Task ZoomAsync(ImageSource? image, Rect from, Rect to, double fromRadius, double toRadius, int ms)
    {
        ZoomLayer.Children.Clear();
        if (!Motion.On) return Task.CompletedTask;
        // Lay the panel out once, at the larger rectangle, and animate only its render transform (scale + move):
        // no layout pass and no re-rendered shadow per frame, and the cached bitmap is only ever scaled down.
        var big = from.Width * from.Height >= to.Width * to.Height ? from : to;
        var panel = new Border
        {
            Width = big.Width,
            Height = big.Height,
            Background = image is null
                ? (Brush)FindResource("ToolbarBrush")
                : new ImageBrush(image) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Top },
            CornerRadius = new CornerRadius(Math.Max(fromRadius, toRadius) * 0.6),
            CacheMode = new BitmapCache(),
        };
        var scale = new ScaleTransform(from.Width / big.Width, from.Height / big.Height);
        var shift = new TranslateTransform(from.X, from.Y);
        panel.RenderTransform = new TransformGroup { Children = { scale, shift } };
        ZoomLayer.Children.Add(panel);

        var duration = new Duration(TimeSpan.FromMilliseconds(ms));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        DoubleAnimation Anim(double a, double b) => new(a, b, duration) { EasingFunction = ease };
        var done = new TaskCompletionSource();
        var last = Anim(from.Y, to.Y);
        last.Completed += (_, _) => done.TrySetResult();
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Anim(from.Width / big.Width, to.Width / big.Width));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Anim(from.Height / big.Height, to.Height / big.Height));
        shift.BeginAnimation(TranslateTransform.XProperty, Anim(from.X, to.X));
        shift.BeginAnimation(TranslateTransform.YProperty, last);
        return done.Task;
    }

    // ---- WebView hosting -------------------------------------------------------------------

    private async Task AttachViewAsync(BrowserTab tab, bool navigate)
    {
        if (tab.View is null)
        {
            // The spare's engine is running and its page scripts are in: the new tab skips both waits (about 250 ms).
            if (_spare is { } spare) { _spare = null; tab.UseView(spare.View, spare.Scripts); }
            else WebHost.Children.Add(tab.CreateView());
        }
        else if (!WebHost.Children.Contains(tab.View)) WebHost.Children.Add(tab.View); // it comes from another window
        ShowSelected();
        await tab.InitializeAsync(navigate);
        if (tab == _vm.SelectedTab && tab != _keepInStrip) FocusContent();
        PrepareSpare();
    }

    /// <summary>
    /// One hidden view per window with its engine started and nothing loaded, handed to the next tab opened (or popup:
    /// it has never navigated). Made when the window has been quiet for a moment, so it never slows what you're doing.
    /// </summary>
    private (WebView2 View, BrowserTab.PreparedScripts Scripts)? _spare;
    private bool _makingSpare, _closed;

    private async void PrepareSpare()
    {
        if (_spare is not null || _makingSpare || _closed) return;
        _makingSpare = true;
        try
        {
            await Task.Delay(1500);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            if (_closed) return;
            var view = BrowserTab.NewView();
            WebHost.Children.Add(view);
            BrowserTab.PreparedScripts scripts;
            try
            {
                await BrowserTab.StartEngineAsync(view, IsPrivate);
                scripts = await BrowserTab.PrepareScriptsAsync(view.CoreWebView2);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or WebView2RuntimeNotFoundException)
            {
                Discard(view);
                return;
            }
            if (_closed) { Discard(view); return; }
            _spare = (view, scripts);
        }
        finally { _makingSpare = false; }
    }

    private void Discard(WebView2 view)
    {
        WebHost.Children.Remove(view);
        view.Dispose();
    }

    private void DisposeSpare()
    {
        _closed = true;
        DropDownloadViews(all: true);
        if (_spare is { } spare) Discard(spare.View);
        _spare = null;
    }

    /// <summary>For another window: the engine's control follows the page there, without loading it again.</summary>
    private void ReleaseView(BrowserTab tab)
    {
        if (tab.View is { } v) WebHost.Children.Remove(v);
    }

    private void DetachView(BrowserTab tab)
    {
        if (tab.View is not { } v) return;
        if (!_closed && tab.Core is { } core && AppServices.Downloads.HasActive(core) && tab.GiveUpView() is { } busy)
        {
            if (_downloading.Count == 0) AppServices.Downloads.Ended += OnDownloadEnded;
            _downloading.Add((busy, core));
            busy.Visibility = Visibility.Collapsed;
        }
        else WebHost.Children.Remove(v);
    }

    /// <summary>Views of closed tabs that something is still downloading from (see DownloadManager.HasActive).</summary>
    private readonly List<(WebView2 View, Microsoft.Web.WebView2.Core.CoreWebView2 Core)> _downloading = [];

    private void OnDownloadEnded() => Dispatcher.BeginInvoke(() => DropDownloadViews(all: false)); // not from inside the engine's event

    private void DropDownloadViews(bool all)
    {
        foreach (var kept in _downloading.Where(d => all || !AppServices.Downloads.HasActive(d.Core)).ToList())
        {
            _downloading.Remove(kept);
            WebHost.Children.Remove(kept.View);
            BrowserTab.DisposeDead(kept.View);
        }
        if (_downloading.Count == 0) AppServices.Downloads.Ended -= OnDownloadEnded;
    }

    private void ShowSelected()
    {
        // While the Tab Overview is open every WebView stays hidden (WPF can't draw over them).
        var selected = _vm.IsTabOverviewOpen ? null : _vm.SelectedTab?.View;
        foreach (UIElement child in WebHost.Children)
            child.Visibility = child == selected ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Puts keyboard focus in the page. On the New Tab page that lands in its search box (autofocus).</summary>
    private void FocusContent() => _vm.SelectedTab?.View?.Focus();

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsCompactLayout)) { ApplyLayout(); return; }
        if (e.PropertyName == nameof(MainViewModel.IsTabOverviewOpen)) { SiteInfoPopup.IsOpen = false; HideStatusNow(); return; }
        if (e.PropertyName != nameof(MainViewModel.SelectedTab)) return;
        if (_watchedTab is not null) _watchedTab.PropertyChanged -= OnSelectedTabPropertyChanged;
        _watchedTab = _vm.SelectedTab;
        if (_watchedTab is not null) _watchedTab.PropertyChanged += OnSelectedTabPropertyChanged;

        CloseFind();
        SiteInfoPopup.IsOpen = false;
        UpdateStatus();
        ShowSelected();
        _omniboxEdited = false;
        SyncOmnibox();
        UpdateStar();
        UpdateShield();
        UpdateOmniboxVisibility();
        UpdatePopupBar();
        if (_watchedTab?.Core is not null && !_vm.IsTabOverviewOpen && _watchedTab != _keepInStrip) FocusContent();
    }

    private void OnSelectedTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(BrowserTab.DisplayUrl): SyncOmnibox(); break;
            case nameof(BrowserTab.IsBookmarked): UpdateStar(); break;
            case nameof(BrowserTab.BlockedCount) or nameof(BrowserTab.Host): UpdateShield(); UpdateSiteInfoAdblock(); break;
            case nameof(BrowserTab.StatusText): UpdateStatus(); break;
            case nameof(BrowserTab.InternalPage): UpdateOmniboxVisibility(); break;
            case nameof(BrowserTab.BlockedPopups): UpdatePopupBar(); break;
        }
    }

    private void UpdateStar()
    {
        var on = _vm.SelectedTab?.IsBookmarked == true;
        if (on) StarIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "StarBrush");
        else StarIcon.Fill = null;
        StarIcon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, on ? "StarEdgeBrush" : "IconBrush");
        StarButton.ToolTip = on ? "Remove this bookmark (Ctrl+D)" : "Bookmark this page (Ctrl+D)";
        AutomationProperties.SetName(StarButton, on ? "Bookmarked. Remove this bookmark" : "Bookmark this page");
    }

    private void UpdateShield()
    {
        var on = _vm.IsSiteAdblockOn && _vm.SelectedTab is { IsInternal: false };
        ShieldIcon.Opacity = on ? 1 : 0.45;
        ShieldButton.IsEnabled = _vm.SelectedTab is { IsInternal: false };
        AutomationProperties.SetName(ShieldButton, on ? $"Ad blocking on this site is on, {_vm.SelectedTab!.BlockedCount} blocked" : "Ad blocking on this site is off");
    }

    // ---- Omnibox ---------------------------------------------------------------------------

    private void FocusOmnibox()
    {
        // The New Tab page has its own search box (the address bar is hidden there).
        if (IsOnNewTabPage && _vm.SelectedTab is { Core: not null } tab)
        {
            FocusContent();
            PageBridge.Push(tab, "focusSearch", null);
            return;
        }
        Omnibox.Focus();
        Keyboard.Focus(Omnibox);
        Omnibox.SelectAll();
    }

    private bool IsOnNewTabPage => _vm.SelectedTab?.InternalPage == "newtab";
    private bool _omniboxShown = true;

    /// <summary>
    /// On the New Tab page the page's own search box is the address bar, so the toolbar's fades away. Hidden, not
    /// collapsed: the bar keeps its shape, and the empty space drags the window.
    /// </summary>
    private void UpdateOmniboxVisibility()
    {
        var show = !IsOnNewTabPage;
        if (show == _omniboxShown) return;
        _omniboxShown = show;
        var fade = new DoubleAnimation(show ? 1 : 0, Motion.Time(150));
        if (show) OmniboxFrame.Visibility = Visibility.Visible;
        else
        {
            CloseSuggestions();
            SiteInfoPopup.IsOpen = false;
            if (Omnibox.IsKeyboardFocused) FocusContent();
            fade.Completed += (_, _) => { if (IsOnNewTabPage) OmniboxFrame.Visibility = Visibility.Hidden; };
        }
        OmniboxFrame.BeginAnimation(OpacityProperty, fade);
    }

    private void SyncOmnibox()
    {
        if (_omniboxEdited && Omnibox.IsKeyboardFocused) return;
        _settingOmniboxText = true;
        Omnibox.Text = _vm.SelectedTab?.DisplayUrl ?? "";
        _settingOmniboxText = false;
        UpdateOmniboxHint();
    }

    private void UpdateOmniboxHint() =>
        OmniboxHint.Visibility = Omnibox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void Omnibox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateOmniboxHint();
        if (_settingOmniboxText || !Omnibox.IsKeyboardFocused) return;
        _omniboxEdited = true;
        _vm.UpdateSuggestions(Omnibox.Text);
        SuggestList.SelectedIndex = _vm.Suggestions.Count > 0 ? 0 : -1;
        var opens = !SuggestPopup.IsOpen;
        SuggestPopup.IsOpen = _vm.Suggestions.Count > 0;
        if (opens && SuggestPopup.IsOpen) Announce.Say(Omnibox, "Suggestions below, use the arrow keys", "suggestion"); // not at every letter
    }

    private void Omnibox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key == Key.System && e.SystemKey == Key.Enter ? Key.Enter : e.Key) // with Alt it comes as a system key
        {
            case Key.Enter:
            {
                var choice = SuggestPopup.IsOpen ? SuggestList.SelectedItem as SuggestionItem : null;
                var alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
                var text = Omnibox.Text;
                // Ctrl+Enter: wrap in www. and .com, like other browsers
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && !text.Contains('.') && !text.Contains(' '))
                    text = $"www.{text}.com";
                else if (choice is not null) text = choice.Url;
                CloseSuggestions();
                _omniboxEdited = false;
                if (!alt && text == choice?.Url && SwitchTo(choice)) { e.Handled = true; break; }
                if (alt) _vm.OpenTab(Halcyon.Core.Omnibox.Resolve(text, AppServices.Settings.Current.SearchTemplate) ?? "about:blank");
                else _vm.Navigate(text);
                _vm.SelectedTab?.View?.Focus();
                e.Handled = true;
                break;
            }
            case Key.Escape:
                if (SuggestPopup.IsOpen) CloseSuggestions();
                else
                {
                    _omniboxEdited = false;
                    SyncOmnibox();
                    _vm.SelectedTab?.View?.Focus();
                }
                e.Handled = true;
                break;
            case Key.Down or Key.Up when SuggestPopup.IsOpen:
            {
                var n = _vm.Suggestions.Count;
                var i = SuggestList.SelectedIndex + (e.Key == Key.Down ? 1 : -1);
                SuggestList.SelectedIndex = (i + n) % n;
                if (SuggestList.SelectedItem is SuggestionItem row) Announce.Say(Omnibox, row.Label, "suggestion");
                e.Handled = true;
                break;
            }
        }
    }

    private void CloseSuggestions()
    {
        SuggestPopup.IsOpen = false;
        _vm.Suggestions.Clear();
    }

    private void Omnibox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => Omnibox.SelectAll();

    private void Omnibox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        CloseSuggestions();
        if (!_omniboxEdited) SyncOmnibox();
    }

    private void Omnibox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // First click selects everything (like every browser); later clicks place the caret.
        if (Omnibox.IsKeyboardFocusWithin) return;
        e.Handled = true;
        FocusOmnibox();
    }

    /// <summary>For a "Switch to tab" row. False for any other, or if that tab has been closed: then its address opens here.</summary>
    private bool SwitchTo(SuggestionItem item)
    {
        if (item.Tab is null) return false;
        SyncOmnibox(); // this window may stay open behind the other one: no half-typed search in it
        return WindowManager.SwitchTo(item.Tab, _vm.SelectedTab);
    }

    private void SuggestList_Click(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not SuggestionItem item) return;
        CloseSuggestions();
        _omniboxEdited = false;
        if (SwitchTo(item)) return;
        _vm.Navigate(item.Url);
        _vm.SelectedTab?.View?.Focus();
    }

    // ---- Find in page ----------------------------------------------------------------------

    private bool _findOpen;
    private Microsoft.Web.WebView2.Core.CoreWebView2Find? _find;

    private void ShowFind()
    {
        if (_vm.IsTabOverviewOpen) { Overview.FocusSearch(); return; }
        if (_vm.SelectedTab?.Core is not { } core) return;
        if (_find != core.Find)
        {
            DetachFind();
            _find = core.Find;
            _find.MatchCountChanged += OnFindResults;
            _find.ActiveMatchIndexChanged += OnFindResults;
        }
        _findOpen = true;
        FindBar.Visibility = Visibility.Visible;
        FocusFindBox();
        FindBox.SelectAll();
        if (FindBox.Text.Length > 0) _ = StartFindAsync();
    }

    private void FocusFindBox()
    {
        // The bar is in the main window, so WPF moves Windows focus here from the page, as with the address bar.
        FindBox.Focus();
        Keyboard.Focus(FindBox);
    }

    private void FindBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!FindBox.IsKeyboardFocused) FocusFindBox();
    }

    private async Task StartFindAsync()
    {
        if (_find is null) return;
        if (FindBox.Text.Length == 0)
        {
            _find.Stop();
            FindCount.Text = "";
            return;
        }
        var options = AppServices.WebEnv.CreateFindOptions();
        options.FindTerm = FindBox.Text;
        options.SuppressDefaultFindDialog = true;
        options.ShouldHighlightAllMatches = true;
        try { await _find.StartAsync(options); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        OnFindResults(null, null);
    }

    private void OnFindResults(object? sender, object? e)
    {
        if (_find is null || FindBox.Text.Length == 0) { FindCount.Text = ""; return; }
        var before = FindCount.Text;
        FindCount.Text = _find.MatchCount == 0 ? "No matches" : $"{Math.Max(_find.ActiveMatchIndex, 1)}/{_find.MatchCount}" /* ActiveMatchIndex is 1-based */;
        if (FindCount.Text != before) Announce.Say(FindBox, _find.MatchCount == 0 ? "No matches" : $"Match {FindCount.Text.Replace("/", " of ")}", "find");
    }

    private void FindBox_TextChanged(object sender, TextChangedEventArgs e) => _ = StartFindAsync();

    private void FindBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when Keyboard.Modifiers.HasFlag(ModifierKeys.Shift): _find?.FindPrevious(); e.Handled = true; break;
            case Key.Enter: _find?.FindNext(); e.Handled = true; break;
            case Key.Escape: CloseFind(); _vm.SelectedTab?.View?.Focus(); e.Handled = true; break;
        }
    }

    private void FindPrev_Click(object sender, RoutedEventArgs e) => _find?.FindPrevious();
    private void FindNext_Click(object sender, RoutedEventArgs e) => _find?.FindNext();
    private void FindClose_Click(object sender, RoutedEventArgs e) { CloseFind(); _vm.SelectedTab?.View?.Focus(); }

    private void CloseFind()
    {
        if (!_findOpen) return;
        _findOpen = false;
        FindBar.Visibility = Visibility.Collapsed;
        try { _find?.Stop(); } catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        DetachFind();
    }

    private void DetachFind()
    {
        if (_find is null) return;
        _find.MatchCountChanged -= OnFindResults;
        _find.ActiveMatchIndexChanged -= OnFindResults;
        _find = null;
    }

    // ---- Misc --------------------------------------------------------------------------------

    private void TabStrip_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle) return;
        if ((e.OriginalSource as FrameworkElement)?.DataContext is BrowserTab tab)
        {
            _vm.CloseTabCommand.Execute(tab);
            e.Handled = true;
        }
    }

    /// <summary>A bookmark on the bar opens; a folder drops down a menu of what's in it, subfolders as submenus.</summary>
    private void Bookmark_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Bookmark b } button) return;
        if (!b.IsFolder) { _vm.OpenBookmarkCommand.Execute(b); return; }
        var menu = new ContextMenu
        {
            PlacementTarget = button,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };
        FillFolderMenu(menu.Items, b.Id);
        menu.IsOpen = true;
    }

    private const int MaxFolderMenuItems = 300;

    private void FillFolderMenu(ItemCollection items, long folderId)
    {
        var children = AppServices.Db.Bookmarks.Children(folderId);
        foreach (var c in children.Take(MaxFolderMenuItems))
        {
            var item = new MenuItem
            {
                // A TextBlock, not a string: an underscore in a title would otherwise become a keyboard shortcut.
                Header = new TextBlock { Text = c.Title, MaxWidth = 360, TextTrimming = TextTrimming.CharacterEllipsis },
                ToolTip = c.IsFolder ? null : c.Url,
                Icon = new System.Windows.Shapes.Path
                {
                    Data = (Geometry)FindResource(c.IsFolder ? "IconFolder" : "IconGlobe"),
                    Style = (Style)FindResource("MenuIconPath"),
                },
            };
            if (c.IsFolder)
            {
                var id = c.Id;
                item.Items.Add(new MenuItem { Header = "…" }); // filled when it opens, so big trees stay quick
                item.SubmenuOpened += (_, e) =>
                {
                    if (e.OriginalSource != item || item.Tag is true) return;
                    item.Tag = true;
                    item.Items.Clear();
                    FillFolderMenu(item.Items, id);
                };
            }
            else
            {
                var link = c;
                item.Click += (_, _) => _vm.OpenBookmarkCommand.Execute(link);
                item.PreviewMouseUp += (_, e) =>
                {
                    if (e.ChangedButton != MouseButton.Middle) return;
                    _vm.OpenBookmarkInNewTabCommand.Execute(link);
                    e.Handled = true;
                };
            }
            items.Add(item);
        }
        if (children.Count == 0) items.Add(new MenuItem { Header = "(Empty)", IsEnabled = false });
        else if (children.Count(c => !c.IsFolder) > 1 && AppServices.Db.Bookmarks.Get(folderId) is { } folder)
        {
            items.Add(new Separator());
            var all = new MenuItem
            {
                Header = "Open all in new tabs",
                Icon = new System.Windows.Shapes.Path { Data = (Geometry)FindResource("IconPlus"), Style = (Style)FindResource("MenuIconPath") },
            };
            all.Click += (_, _) => _vm.OpenBookmarkInNewTabCommand.Execute(folder);
            items.Add(all);
        }
    }

    private void Bookmark_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && (sender as FrameworkElement)?.DataContext is Bookmark b)
            _vm.OpenBookmarkInNewTabCommand.Execute(b);
    }

    private void MenuButton_Click(object sender, RoutedEventArgs e)
    {
        MainMenu.PlacementTarget = MenuButton;
        MainMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        MainMenu.HorizontalOffset = -170;
        MainMenu.IsOpen = true;
    }

    private void ShowAllDownloads_Click(object sender, RoutedEventArgs e)
    {
        DownloadsPopup.IsOpen = false;
        _vm.OpenPageCommand.Execute("downloads");
    }

    private void StartProgressAnimation()
    {
        var anim = new DoubleAnimation(-220, 1, TimeSpan.FromSeconds(1.4)) { RepeatBehavior = RepeatBehavior.Forever };
        void Restart()
        {
            // Animations off in Windows: a still line along the whole bar while a page loads.
            ProgressStreak.Width = Motion.On ? 220 : ActualWidth;
            if (!Motion.On) { ProgressStreak.BeginAnimation(Canvas.LeftProperty, null); Canvas.SetLeft(ProgressStreak, 0); return; }
            anim.To = Math.Max(ActualWidth, 400);
            ProgressStreak.BeginAnimation(Canvas.LeftProperty, anim);
        }
        Restart();
        SizeChanged += (_, _) => Restart();
        void OnMotionChanged(object? sender, PropertyChangedEventArgs e) => Dispatcher.BeginInvoke(Restart);
        Motion.StaticPropertyChanged += OnMotionChanged;
        Closed += (_, _) => Motion.StaticPropertyChanged -= OnMotionChanged;
    }

    private sealed class RelayAction(Action action) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => action();
    }
}
