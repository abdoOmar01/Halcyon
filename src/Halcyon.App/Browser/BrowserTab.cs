using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Halcyon.App.Services;
using Halcyon.Core;

namespace Halcyon.App.Browser;

/// <summary>One tab = one WebView2. Created lazily so restored sessions don't spin up a renderer per tab.</summary>
internal sealed partial class BrowserTab : ObservableObject
{
    private string? _pendingUrl;
    private string? _cosmeticScriptId;
    private string? _aeroScriptId;
    private string? _cosmeticHost;
    private string? _topNavigationUrl;
    private string? _hostNavigationUrl;
    private bool _initialized;
    private bool _downloadInNavigation;
    private string? _faviconHost;
    private DateTime _errorPageWrittenAt;
    /// <summary>The address the engine's own error pages are on for (SmartScreen's warning is one of them).</summary>
    private string? _enginePagesFor;
    /// <summary>The navigation that loads a remembered history page; its completion (and only its) resets the browser list.</summary>
    private ulong _historyLoadNavigationId;

    public WebView2? View { get; private set; }
    public CoreWebView2? Core => _initialized ? View?.CoreWebView2 : null;
    public DateTime LastActive { get; set; } = DateTime.UtcNow;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Label))] public partial string Title { get; set; } = "New Tab";
    /// <summary>The tab's name for screen readers.</summary>
    public string Label => TabLabel.For(Title, IsPinned, IsAudible, IsMuted, IsSuspended);
    [ObservableProperty] public partial string Url { get; set; } = "";
    [ObservableProperty] public partial string DisplayUrl { get; set; } = "";
    [ObservableProperty] public partial ImageSource? Favicon { get; set; }
    /// <summary>Which Halcyon page this is ("settings", "history", …) — the tab shows its glass orb icon. Null for websites.</summary>
    [ObservableProperty] public partial string? InternalPage { get; set; }
    public bool ShowGlobe => Favicon is null && InternalPage is null;
    partial void OnFaviconChanged(ImageSource? value) => OnPropertyChanged(nameof(ShowGlobe));
    partial void OnInternalPageChanged(string? value) => OnPropertyChanged(nameof(ShowGlobe));
    [ObservableProperty] public partial bool IsLoading { get; set; }
    [ObservableProperty] public partial bool CanGoBack { get; set; }
    [ObservableProperty] public partial bool CanGoForward { get; set; }
    [ObservableProperty] public partial bool IsSecure { get; set; }
    [ObservableProperty] public partial bool IsInternal { get; set; }
    [ObservableProperty] public partial bool IsBookmarked { get; set; }
    [ObservableProperty] public partial int BlockedCount { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Label))] public partial bool IsAudible { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Label))] public partial bool IsMuted { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Label))] public partial bool IsSuspended { get; set; }
    [ObservableProperty] public partial bool IsSelected { get; set; }
    /// <summary>Pinned: kept first, shown as a small icon-only tab, saved with the session.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Label))] public partial bool IsPinned { get; set; }
    /// <summary>The current page looks like an article (reader view available).</summary>
    [ObservableProperty] public partial bool IsReaderable { get; set; }
    [ObservableProperty] public partial bool IsInReader { get; set; }
    /// <summary>The link under the pointer (the page's status text), shown in Halcyon's own glass status pill.</summary>
    [ObservableProperty] public partial string StatusText { get; set; } = "";

    // ---- Passwords (see VaultService) ----
    /// <summary>The page has a password field: the address bar shows the key button.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowKeyButton))] public partial bool HasLoginForm { get; set; }
    /// <summary>A sign-up or change-password form: the key flyout offers a strong password.</summary>
    [ObservableProperty] public partial bool HasNewPasswordField { get; set; }
    /// <summary>A login the page submitted that isn't saved yet.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowKeyButton)), NotifyPropertyChangedFor(nameof(HasPendingLogin))]
    public partial LoginOffer? PendingLogin { get; set; }
    public bool HasPendingLogin => PendingLogin is not null;
    public bool ShowKeyButton => HasLoginForm || PendingLogin is not null;
    /// <summary>Filling this document by itself has been set up already (it waits for a click into a login field).</summary>
    public bool AutoFillDone { get; set; }
    /// <summary>The username typed on a username-only step, for the password step that follows.</summary>
    public (string Origin, string User)? LastUsername { get; set; }
    /// <summary>The connection of the current page, from Chromium's security state (null until it reports).</summary>
    public SecurityDetails? Security { get; private set; }
    /// <summary>Snapshot of the page for the Tab Overview (null until the tab has been shown).</summary>
    [ObservableProperty] public partial ImageSource? Preview { get; set; }
    public bool ShowReaderButton => IsReaderable || IsInReader;
    partial void OnIsReaderableChanged(bool value) => OnPropertyChanged(nameof(ShowReaderButton));
    partial void OnIsInReaderChanged(bool value) => OnPropertyChanged(nameof(ShowReaderButton));

    /// <summary>The article last extracted for reader view (served to halcyon://reader via PageBridge).</summary>
    public System.Text.Json.Nodes.JsonNode? ReaderArticle { get; private set; }
    public string? ReaderSourceUrl { get; private set; }

    public string? Host { get; private set; }

    /// <summary>The window (view model) this tab lives in. Set when the tab is added to a window.</summary>
    public IBrowserShell? Owner { get; set; }
    private static long _lastId;
    /// <summary>Names this tab to Halcyon's own pages, for as long as Halcyon runs.</summary>
    public long Id { get; } = ++_lastId;
    /// <summary>A New Tab page nobody has used: no other page before or after it.</summary>
    public bool IsUnusedNewTab => InternalPage == "newtab" && !IsPinned && !IsLoading && NavHistory.Entries.Count <= 1;
    /// <summary>The tab whose link opened this one (the next one from it goes after this).</summary>
    public BrowserTab? OpenedBy { get; set; }
    /// <summary>
    /// A page is opening this tab, and the engine loads the address into it. Until it has, selecting the tab mustn't: the page
    /// would be asked for twice, which uses up a link that only works once.
    /// </summary>
    public bool IsLoadedByEngine { get; set; }
    /// <summary>
    /// It can go to another window: its page is running, or hasn't been loaded yet. Not while its engine starts, which is tied
    /// to the window it started in, nor from full screen.
    /// </summary>
    public bool CanChangeWindow => _outlivesFirstWindow && !IsLoadedByEngine && (View is null || Core is { ContainsFullScreenElement: false });
    /// <summary>A private-window tab: in-memory profile; nothing goes to history, favicons, downloads or the session.</summary>
    public bool IsPrivate => Owner?.IsPrivate == true;

    /// <summary>Dialogs shown by the current page, and whether the user asked to stop them (reset on navigation).</summary>
    public int DialogCount { get; set; }
    public bool DialogsBlocked { get; set; }

    /// <summary>Set HALCYON_BLOCK_LOG to a file path to log every blocked request (debugging filter lists).</summary>
    private static readonly string? BlockLog = Environment.GetEnvironmentVariable("HALCYON_BLOCK_LOG");

    public event Action<BrowserTab, CoreWebView2NewWindowRequestedEventArgs>? NewWindowRequested;
    public event Action<BrowserTab>? CloseRequested;
    /// <summary>The tab was only opened for a file, which is downloading: there's no page in it.</summary>
    public event Action<BrowserTab>? OnlyDownloaded;
    public event Action<BrowserTab, bool>? FullScreenChanged;

    /// <summary>When this tab was asked for, and which stages of its first page were timed (PerfLog).</summary>
    internal long OpenedAt { get; } = System.Diagnostics.Stopwatch.GetTimestamp();
    internal HashSet<string> PerfStages { get; } = [];
    /// <summary>How long looking at each request of this page took, and whose page it is (PerfLog).</summary>
    internal List<long> RequestTicks { get; } = [];
    private string? _requestsOf;

    public BrowserTab(string? url, string? title = null)
    {
        _pendingUrl = url;
        if (url is not null)
        {
            Url = url;
            DisplayUrl = Omnibox.Display(url);
            IsInternal = InternalPages.IsInternal(url);
            InternalPage = InternalPages.PageName(url);
            Favicon = FaviconCache.Get(url);
        }
        if (!string.IsNullOrEmpty(title)) Title = title;
        else if (IsInternal) Title = InternalPages.Title(InternalPage);
        else if (url is not null && !IsInternal && Uri.TryCreate(url, UriKind.Absolute, out var u)) Title = u.Host;
    }

    /// <summary>Creates the control. The caller must put it in the visual tree before <see cref="InitializeAsync"/>.</summary>
    public WebView2 CreateView()
    {
        View ??= NewView();
        return View;
    }

    public static WebView2 NewView()
    {
        var view = new WebView2
        {
            DefaultBackgroundColor = System.Drawing.Color.Transparent,
            Visibility = Visibility.Collapsed,
        };
        System.Windows.Automation.AutomationProperties.SetName(view, "Web page");
        return view;
    }

    /// <summary>The scripts every page needs, already registered on a spare view's engine (<see cref="PrepareScriptsAsync"/>).</summary>
    internal sealed record PreparedScripts(string Appearance, string AppearanceId);
    private PreparedScripts? _prepared;

    /// <summary>
    /// Takes a view whose engine is already running and whose page scripts are registered (a window's spare, see
    /// MainWindow), saving both waits.
    /// </summary>
    public void UseView(WebView2 view, PreparedScripts scripts)
    {
        if (View is not null) return;
        View = view;
        _prepared = scripts;
    }

    /// <summary>Registers the vault, link and appearance scripts on a fresh engine, before any page loads.</summary>
    internal static async Task<PreparedScripts> PrepareScriptsAsync(CoreWebView2 core)
    {
        var appearance = WebAppearance.Script();
        var ids = await Task.WhenAll(core.AddScriptToExecuteOnDocumentCreatedAsync(VaultService.PageScript),
                                     core.AddScriptToExecuteOnDocumentCreatedAsync(LinkScript),
                                     core.AddScriptToExecuteOnDocumentCreatedAsync(appearance));
        return new PreparedScripts(appearance, ids[2]);
    }

    /// <summary>Starts the engine for a view that's in the visual tree: a private window's views get the in-memory profile.</summary>
    public static async Task StartEngineAsync(WebView2 view, bool isPrivate)
    {
        await EnsureEngineAsync(view, isPrivate);
        LetPagesCloseOnlyTheirTab(view);
        OutliveFirstWindow(view);
    }

    private static bool _outlivesFirstWindow = true;

    /// <summary>
    /// The WebView2 control ends the page when the window it started in closes, even if the page is in another one by then.
    /// Taken off as well: Halcyon closes the views in a window itself (MainWindow.Closed). If a new WebView2 package names these
    /// differently, tabs stay in their window (<see cref="CanChangeWindow"/>) rather than lose their page later.
    /// </summary>
    private static void OutliveFirstWindow(WebView2 view)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        if (typeof(WebView2).GetField("m_webview2Base", hidden)?.GetValue(view) is { } inner
            && inner.GetType().GetField("_parentWindow", hidden) is { } window
            && inner.GetType().GetMethod("ParentWindow_Closed", hidden) is { } endsPage)
        {
            if (window.GetValue(inner) is Window first) first.Closed -= endsPage.CreateDelegate<EventHandler>(inner);
            window.SetValue(inner, null); // or a closed window would stay in memory for as long as the page
        }
        else _outlivesFirstWindow = false;
    }

    /// <summary>
    /// When a page closes itself, the WebView2 control closes the whole window it's in, before Halcyon hears of it. There's no
    /// setting for that, so its own handler is taken off, and WindowCloseRequested (in <see cref="Configure"/>) closes the tab.
    /// If a new WebView2 package names these differently, tests/page-close.ps1 fails.
    /// </summary>
    private static void LetPagesCloseOnlyTheirTab(WebView2 view)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            if (view.CoreWebView2 is { } core
                && typeof(WebView2).GetField("m_webview2Base", hidden)?.GetValue(view) is { } inner
                && inner.GetType().GetMethod("CoreWebView2_WindowCloseRequested", hidden) is { } closesWindow)
                core.WindowCloseRequested -= closesWindow.CreateDelegate<EventHandler<object>>(inner);
        }
        catch (InvalidOperationException) { } // the tab was closed while its engine started
    }

    private static Task EnsureEngineAsync(WebView2 view, bool isPrivate)
    {
        if (!isPrivate) return view.EnsureCoreWebView2Async(AppServices.WebEnv);
        // Same browser process, but an in-memory profile: cookies, cache and storage vanish with the last private tab.
        var options = AppServices.WebEnv.CreateCoreWebView2ControllerOptions();
        options.IsInPrivateModeEnabled = true;
        options.ProfileName = "Private";
        return view.EnsureCoreWebView2Async(AppServices.WebEnv, options);
    }

    /// <param name="navigate">False when this tab will receive a popup via NewWindowRequested.</param>
    public async Task InitializeAsync(bool navigate = true)
    {
        if (_initialized || View is null) return;
        if (View.CoreWebView2 is null) await StartEngineAsync(View, IsPrivate);
        if (View?.CoreWebView2 is not { } core) return; // the tab was closed while its engine started
        _initialized = true;
        PerfLog.Stage(this, "view");
        Configure(core);
        if (_prepared is { } p)
        {
            // A spare view: its scripts are in already. Only the appearance can have changed since (theme, settings).
            _prepared = null;
            _aeroScriptId = p.AppearanceId;
            if (p.Appearance == WebAppearance.Script()) core.Profile.PreferredColorScheme = WebAppearance.ColorScheme;
            else await RefreshAppearanceAsync();
        }
        // All before the first page, and at the same time rather than one after the other.
        else await Task.WhenAll(core.AddScriptToExecuteOnDocumentCreatedAsync(VaultService.PageScript),
                                core.AddScriptToExecuteOnDocumentCreatedAsync(LinkScript), RefreshAppearanceAsync());
        PerfLog.Stage(this, "scripts");
        if (navigate && _pendingUrl is not null) Navigate(_pendingUrl);
        _pendingUrl = null;
    }

    public void Navigate(string url)
    {
        url = InternalPages.FromLegacy(url); // an old https://halcyon.local address, e.g. from an imported bookmarks file
        if (Core is null) { _pendingUrl = url; Url = url; DisplayUrl = Omnibox.Display(url); return; }
        // A bookmarklet (javascript: address) runs in the page that's open, and coming from here the page's own script policy
        // doesn't stop it. Fine on a website, never on Halcyon's own pages, which can ask the app for things.
        if (InternalPages.IsInternal(Core.Source) && InternalPages.IsScript(url)) return;
        _hostNavigationUrl = url;
        try { Core.Navigate(url); }
        catch (ArgumentException) { Core.Navigate(Omnibox.Resolve(url, AppServices.Settings.Current.SearchTemplate)!); }
    }

    private static async Task EnableSecurityEventsAsync(CoreWebView2 core)
    {
        try { await core.CallDevToolsProtocolMethodAsync("Security.enable", "{}"); }
        catch (Exception) { /* old runtime: the site info just shows less */ }
    }

    private void Configure(CoreWebView2 core)
    {
        var s = core.Settings;
        s.IsStatusBarEnabled = false; // Halcyon draws its own (StatusText)
        s.AreDevToolsEnabled = true;
        s.IsZoomControlEnabled = true;
        s.IsPasswordAutosaveEnabled = false; // passwords go to Halcyon's own vault (VaultService), which you can see and export
        s.IsGeneralAutofillEnabled = AppServices.Settings.Current.AddressAutofill;
        s.AreBrowserAcceleratorKeysEnabled = true;
        s.IsSwipeNavigationEnabled = true;
        s.IsBuiltInErrorPageEnabled = false; // Halcyon draws its own (ErrorPage)
        s.AreDefaultScriptDialogsEnabled = false; // and its own alert/confirm/prompt (WebUi)
        ApplyTrackingPrevention(core);
        s.IsReputationCheckingRequired = AppServices.Settings.Current.SmartScreen;
        // Halcyon's pages (halcyon://settings/ …) are served by OnWebResourceRequested → InternalFileResponse, with no-store.

        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
            CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += OnWebResourceRequested;

        _leaving = null;
        _held.Clear();
        core.NavigationStarting += OnNavigationStarting;
        core.NavigationStarting += (_, e) => // after the one above, which may cancel it
        {
            if (e.Cancel) return;
            _leaving = _newest = e.NavigationId;
            AllowDevTools(e.Uri);
        };
        // Halcyon's pages are never shown inside a frame, so no website can frame one to trick you into clicking it.
        core.FrameNavigationStarting += (_, e) => { if (InternalPages.IsInternal(e.Uri)) e.Cancel = true; };
        core.NavigationCompleted += OnNavigationCompleted;
        var view = View!;
        core.ContentLoading += (_, e) =>
        {
            if (e.NavigationId == _leaving) LeftPage(); // another document is here now
            if (core.Source is not ("about:blank" or "")) _hadPage = true;
            ZoomForPage(core.Source);
            SetBackground(view, core.Source);
            AllowDevTools(core.Source);
            OnContentLoading(e);
        };
        core.SourceChanged += (_, _) => UpdateFromSource();
        core.HistoryChanged += (_, _) => _ = SyncHistoryAsync();
        core.DocumentTitleChanged += OnTitleChanged;
        core.FaviconChanged += async (_, _) => await LoadFaviconAsync();
        core.NewWindowRequested += (_, e) => OnNewWindowRequested(e); // popup blocking (BrowserTab.Popups.cs)
        core.WindowCloseRequested += (_, _) => Post(() => CloseRequested?.Invoke(this)); // not from inside the engine's event: closing disposes the view
        core.IsDocumentPlayingAudioChanged += (_, _) => IsAudible = core.IsDocumentPlayingAudio;
        core.IsMutedChanged += (_, _) => IsMuted = core.IsMuted;
        core.ContainsFullScreenElementChanged += (_, _) => FullScreenChanged?.Invoke(this, core.ContainsFullScreenElement);
        core.WebMessageReceived += (_, e) =>
        {
            if (InternalPages.IsInternal(e.Source)) PageBridge.Handle(this, e);
            else if (!TakeBackgroundClick(e)) VaultService.OnPageMessage(this, e); // websites can only report their own login forms
        };
        core.FrameCreated += (_, e) => WatchFrame(e.Frame);
        core.ProcessFailed += (_, e) => OnProcessFailed(view, e); // BrowserTab.Crashes.cs
        view.ZoomFactorChanged += (_, _) => OnZoomFactorChanged(view); // BrowserTab.Zoom.cs
        core.DownloadStarting += (_, _) =>
        {
            _downloadInNavigation = true;
            if (!_hadPage && NavHistory.Entries.Count == 0) Post(() => _ = LeaveIfEmptyAsync(core)); // after the download has been set up
        };
        core.ScriptDialogOpening += (_, e) =>
        {
            if (View == view) WebUi.OnScriptDialog(this, e);
            else if (e.Kind == CoreWebView2ScriptDialogKind.Beforeunload) e.Accept(); // the tab is closed (GiveUpView): nothing to ask
        };
        core.BasicAuthenticationRequested += (_, e) => WebUi.OnBasicAuth(this, e);
        core.PermissionRequested += (_, e) => WebUi.OnPermission(this, e);
        core.ContextMenuRequested += (_, e) => WebUi.OnContextMenu(this, e);
        core.StatusBarTextChanged += (_, _) => StatusText = core.StatusBarText ?? "";
        core.GetDevToolsProtocolEventReceiver("Security.visibleSecurityStateChanged").DevToolsProtocolEventReceived +=
            (_, e) => Security = SecurityDetails.Parse(e.ParameterObjectAsJson);
        _ = EnableSecurityEventsAsync(core);
        AppServices.Downloads.Attach(core, IsPrivate, item => Owner?.OnDownloadStarted(item));
    }

    /// <summary>This tab has shown a page at some point.</summary>
    private bool _hadPage;

    /// <summary>A download started before any page: unless a script wrote something into the blank page, the tab has done its job.</summary>
    private async Task LeaveIfEmptyAsync(CoreWebView2 core)
    {
        try
        {
            var empty = await core.ExecuteScriptAsync("!document.body?.hasChildNodes()").WaitAsync(TimeSpan.FromSeconds(3));
            // The navigation that became a download still has to end: another one started before that gets the error page for it.
            for (var i = 0; i < 60 && IsLoading; i++) await Task.Delay(50);
            if (empty == "true" && !_hadPage && core == Core) OnlyDownloaded?.Invoke(this);
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or System.Runtime.InteropServices.COMException) { } // can't tell: it stays
    }

    // ---- Messages to Halcyon's own pages ---------------------------------------------------------

    /// <summary>The navigation under way, until its document takes over or it ends without one (a download, a stop).</summary>
    private ulong? _leaving;
    private ulong _newest;
    private readonly List<(string Page, string Json)> _held = [];

    /// <summary>
    /// Sends a message to the internal page it's for ("settings", ...), and nowhere else. A message goes to whatever document the
    /// tab has when it arrives, so while the page is being left it's held: until the page turns out to stay, or for good.
    /// </summary>
    internal void PostToPage(string? page, string json)
    {
        if (page is null || Core is not { } core) return;
        if (_leaving is not null) { _held.Add((page, json)); return; }
        if (InternalPages.PageName(core.Source) == page) core.PostWebMessageAsJson(json);
    }

    /// <summary>
    /// What's behind a page that sets no background: white, as websites expect, or their black text would be on the theme's
    /// colour. Halcyon's own pages let the window show through until they're drawn, so they don't flash white.
    /// </summary>
    private static void SetBackground(WebView2 view, string url)
    {
        var color = InternalPages.IsInternal(url) ? System.Drawing.Color.Transparent : System.Drawing.Color.White;
        if (view.DefaultBackgroundColor.ToArgb() != color.ToArgb()) view.DefaultBackgroundColor = color;
    }

    /// <summary>Not on the Passwords page: with the vault open, their console could read every password at once.</summary>
    private void AllowDevTools(string url)
    {
        if (Core is { } core) core.Settings.AreDevToolsEnabled = InternalPages.PageName(url) != "passwords";
    }

    /// <summary>What was blocked on the page that's being left, in case it stays.</summary>
    private int _blockedBefore;

    /// <summary>Another document has taken over: what was known about the last page doesn't count any more.</summary>
    private void LeftPage()
    {
        PerfLog.Requests(this, _requestsOf ?? "?");
        _leaving = null;
        _held.Clear();
        DialogCount = 0;
        DialogsBlocked = false;
        BlockedPopups = null;
        HasLoginForm = false;
        HasNewPasswordField = false;
        AutoFillDone = false;
        IsReaderable = false;
    }

    /// <summary>The navigation ended without a document (a download, a stop, an empty answer): the page is still there.</summary>
    private void StayedOnPage()
    {
        _leaving = null;
        BlockedCount += _blockedBefore;
        if (Core is { } core)
        {
            AllowDevTools(core.Source);
            if (Uri.TryCreate(core.Source, UriKind.Absolute, out var u) && u.Scheme is "http" or "https") Host = u.Host;
        }
        var held = _held.ToList();
        _held.Clear();
        foreach (var (page, json) in held) PostToPage(page, json);
    }

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (!PerfLog.On) { AnswerRequest(e); return; }
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        AnswerRequest(e);
        if (RequestTicks.Count == 0) _requestsOf = Host;
        RequestTicks.Add(System.Diagnostics.Stopwatch.GetTimestamp() - start);
    }

    private void AnswerRequest(CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (TryServeInsecureWarning(e) || TryServeCrashPage(e)) return;
        var uri = e.Request.Uri;
        if (InternalPages.IsInternal(uri))
        {
            // Pages themselves are let through: which navigations may reach them is decided in (Frame)NavigationStarting.
            // Their files only load into Halcyon's own pages: a website's <img> or <script> pointing at halcyon:// gets
            // nothing (the engine lets requests without an Origin header through to the scheme).
            var allowed = e.ResourceContext == CoreWebView2WebResourceContext.Document
                          || Core?.Source is { } source && InternalPages.IsInternal(source);
            e.Response = allowed ? InternalFileResponse(uri) : NotFound();
            return;
        }
        if (InternalPages.FromLegacy(uri) != uri && e.ResourceContext == CoreWebView2WebResourceContext.Document)
        {
            e.Response = NotFound(); // the old https://halcyon.local address: never let it reach the network
            return;
        }
        // Never block the page the user asked for, only what it pulls in.
        if (e.ResourceContext == CoreWebView2WebResourceContext.Document && uri == _topNavigationUrl) return;
        if (!AppServices.AdBlock.ShouldBlock(uri, Host, TypeOf(e.ResourceContext))) return;
        if (BlockLog is not null) File.AppendAllText(BlockLog, $"{DateTime.Now:HH:mm:ss}\t{e.ResourceContext}\t{uri}\n");
        if (IsHotLoop(uri))
        {
            // Same blocked URL over and over: the page is in a retry loop. Answer slowly so it idles instead of spinning.
            var deferral = e.GetDeferral();
            var response = NeuteredResponse(e);
            _ = Task.Delay(TarpitDelay).ContinueWith(_ =>
            {
                try { e.Response = response; } catch (InvalidOperationException) { } catch (System.Runtime.InteropServices.COMException) { }
                deferral.Complete();
            }, TaskScheduler.FromCurrentSynchronizationContext());
            return;
        }
        e.Response = NeuteredResponse(e);
        BlockedCount++;
    }

    /// <summary>The engine's kind of request, as filter rules name it. A document that gets here is in a frame.</summary>
    private static RequestType TypeOf(CoreWebView2WebResourceContext context) => context switch
    {
        CoreWebView2WebResourceContext.Document => RequestType.Subdocument,
        CoreWebView2WebResourceContext.Script => RequestType.Script,
        CoreWebView2WebResourceContext.Image => RequestType.Image,
        CoreWebView2WebResourceContext.Stylesheet => RequestType.Stylesheet,
        CoreWebView2WebResourceContext.XmlHttpRequest or CoreWebView2WebResourceContext.Fetch or CoreWebView2WebResourceContext.EventSource => RequestType.XHR,
        CoreWebView2WebResourceContext.Media or CoreWebView2WebResourceContext.TextTrack => RequestType.Media,
        CoreWebView2WebResourceContext.Font => RequestType.Font,
        CoreWebView2WebResourceContext.Websocket => RequestType.WebSocket,
        CoreWebView2WebResourceContext.Ping => RequestType.Ping,
        _ => RequestType.Other,
    };

    private static CoreWebView2WebResourceResponse NotFound() =>
        AppServices.WebEnv.CreateWebResourceResponse(null, 404, "Not Found", "Cache-Control: no-store");

    /// <summary>
    /// Serves Halcyon's own pages from disk with Cache-Control: no-store, so an update never leaves stale
    /// halcyon.js/aero.css in the HTTP cache. halcyon://settings/ is Pages/settings.html; any other path is a shared
    /// file of the Pages folder (halcyon://settings/aero.css), and nothing outside it can be reached.
    /// </summary>
    private CoreWebView2WebResourceResponse InternalFileResponse(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u) || !InternalPages.Names.Contains(u.Host.ToLowerInvariant())) return NotFound();
        var path = Uri.UnescapeDataString(u.AbsolutePath).TrimStart('/');
        if (path.Length == 0) path = u.Host.ToLowerInvariant() + ".html";
        else if (path.EndsWith(".html", StringComparison.OrdinalIgnoreCase)) return NotFound(); // each page only at its own origin
        var root = Path.GetFullPath(AppServices.PagesFolder) + Path.DirectorySeparatorChar;
        var file = Path.GetFullPath(Path.Combine(root, path));
        if (!file.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(file)) return NotFound();

        var type = Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".html" => "text/html; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".svg" => "image/svg+xml",
            ".png" => "image/png",
            ".ico" => "image/x-icon",
            ".json" => "application/json",
            ".woff2" => "font/woff2",
            _ => "application/octet-stream",
        };
        var bytes = File.ReadAllBytes(file);
        // Only the scripts in Halcyon's own files run (each marked with a word that's new every time): never a javascript:
        // address, such as a bookmark from a crafted backup, or anything that found its way into the page's text.
        var policy = "frame-ancestors 'none'";
        if (type.StartsWith("text/html"))
        {
            var nonce = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
            bytes = System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(WithTheme(bytes)).Replace("<script", $"<script nonce=\"{nonce}\""));
            policy += $"; script-src 'nonce-{nonce}'; object-src 'none'; base-uri 'none'";
        }
        return AppServices.WebEnv.CreateWebResourceResponse(new MemoryStream(bytes), 200, "OK",
            $"Content-Type: {type}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n"
            + $"Content-Security-Policy: {policy}");
    }

    /// <summary>
    /// Puts the theme straight into the page's &lt;html&gt; tag, so it's drawn in the right colours from the first frame
    /// instead of after asking the host (halcyon.js still follows live theme changes).
    /// </summary>
    private byte[] WithTheme(byte[] html)
    {
        var text = System.Text.Encoding.UTF8.GetString(html);
        var at = text.IndexOf("<html", StringComparison.OrdinalIgnoreCase);
        if (at < 0) return html;
        var theme = IsPrivate ? "night" : ThemeManager.Current.ToLowerInvariant();
        var attrs = $" data-theme=\"{System.Net.WebUtility.HtmlEncode(theme)}\""
                    + (IsPrivate ? " data-private" : "")
                    + (AppServices.Settings.Current.SoundEffects ? " data-sounds" : "");
        return System.Text.Encoding.UTF8.GetBytes(text.Insert(at + "<html".Length, attrs));
    }

    private static readonly TimeSpan TarpitDelay = TimeSpan.FromSeconds(30);
    private readonly Dictionary<string, (int Count, DateTime Since)> _blockHits = new();

    private bool IsHotLoop(string url)
    {
        var now = DateTime.UtcNow;
        // Once hot, a URL stays hot until the next navigation.
        if (!_blockHits.TryGetValue(url, out var hit) || (hit.Count <= 5 && now - hit.Since > TimeSpan.FromSeconds(10))) hit = (0, now);
        _blockHits[url] = hit = (hit.Count + 1, hit.Since);
        if (_blockHits.Count > 2000) _blockHits.Clear();
        return hit.Count > 5;
    }

    private static readonly byte[] TransparentGif =
        Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");

    /// <summary>
    /// Answer blocked requests with a harmless stand-in (like uBlock's redirect resources) rather than an error:
    /// ad scripts often retry failed requests in a tight loop, which burns CPU. The CORS headers matter,
    /// otherwise a cross-origin XHR still "fails" and gets retried.
    /// </summary>
    private static CoreWebView2WebResourceResponse NeuteredResponse(CoreWebView2WebResourceRequestedEventArgs e)
    {
        var path = e.Request.Uri.Split('?', '#')[0];
        var (type, body) = e.ResourceContext switch
        {
            CoreWebView2WebResourceContext.Script => ("application/javascript", Array.Empty<byte>()),
            CoreWebView2WebResourceContext.Image => ("image/gif", TransparentGif),
            CoreWebView2WebResourceContext.Stylesheet => ("text/css", Array.Empty<byte>()),
            CoreWebView2WebResourceContext.Document => ("text/html", Array.Empty<byte>()),
            CoreWebView2WebResourceContext.XmlHttpRequest or CoreWebView2WebResourceContext.Fetch
                when path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) => ("application/json", "{}"u8.ToArray()),
            CoreWebView2WebResourceContext.XmlHttpRequest or CoreWebView2WebResourceContext.Fetch
                or CoreWebView2WebResourceContext.Ping => ("text/plain", Array.Empty<byte>()),
            _ => (null, null),
        };
        if (type is null) return AppServices.WebEnv.CreateWebResourceResponse(null, 403, "Blocked", "");

        var origin = e.Request.Headers.Contains("Origin") ? e.Request.Headers.GetHeader("Origin") : null;
        var headers = $"Content-Type: {type}\r\nCache-Control: max-age=86400\r\n" + (origin is null or "null"
            ? "Access-Control-Allow-Origin: *"
            : $"Access-Control-Allow-Origin: {origin}\r\nAccess-Control-Allow-Credentials: true\r\nVary: Origin");
        return AppServices.WebEnv.CreateWebResourceResponse(new MemoryStream(body!), 200, "OK", headers);
    }

    private async void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        PerfLog.Stage(this, "nav");
        if (HandleHttpsOnly(e)) return; // plain http: loaded over HTTPS instead, or the warning (BrowserTab.Https.cs)
        // Web content may not navigate into the privileged internal pages (like chrome:// in Chrome).
        var fromInternal = Core?.Source is { } source && InternalPages.IsInternal(source);
        if (InternalPages.IsInternal(e.Uri) && !fromInternal && e.Uri != _hostNavigationUrl
            && e.NavigationKind == CoreWebView2NavigationKind.NewDocument)
        {
            e.Cancel = true;
            return;
        }
        _hostNavigationUrl = null;
        _crashPageShown = false;
        _blockHits.Clear();
        if (_enginePagesFor is not null && !e.IsRedirected && e.Uri != _enginePagesFor && Core is { } c)
        {
            _enginePagesFor = null;
            c.Settings.IsBuiltInErrorPageEnabled = false; // back to Halcyon's own error pages
        }
        // The first navigation to start after a history Load (or a restore) is that load.
        if (NavHistory.AwaitingLoad && _historyLoadNavigationId == 0) _historyLoadNavigationId = e.NavigationId;
        _downloadInNavigation = false;
        // What belongs to the page itself goes when the next one arrives (LeftPage): this may turn out to be a download.
        if (!e.IsRedirected)
        {
            if (PendingLogin is { Generated: false } offer && DateTime.UtcNow - offer.At > TimeSpan.FromMinutes(5)) PendingLogin = null;
            _blockedBefore = _leaving is null ? BlockedCount : _blockedBefore + BlockedCount;
            BlockedCount = 0;
        }
        IsLoading = true;
        _topNavigationUrl = e.Uri;
        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
        {
            Host = u.Host;
            await UpdateCosmeticScriptAsync(u.Host);
        }
    }

    /// <summary>Registers (per site) a document-start script that adopts the element-hiding stylesheet.</summary>
    private async Task UpdateCosmeticScriptAsync(string host)
    {
        var core = Core;
        if (core is null || host == _cosmeticHost) return;
        _cosmeticHost = host;
        if (_cosmeticScriptId is not null) core.RemoveScriptToExecuteOnDocumentCreated(_cosmeticScriptId);
        _cosmeticScriptId = null;

        var css = AppServices.AdBlock.CosmeticCss(host);
        if (css.Length == 0) return;
        var script = $$"""
            (() => {
              if (location.protocol !== 'https:' && location.protocol !== 'http:') return;
              try {
                const sheet = new CSSStyleSheet();
                sheet.replaceSync({{System.Text.Json.JsonSerializer.Serialize(css)}});
                const add = () => { if (!document.adoptedStyleSheets.includes(sheet)) document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet]; };
                add();
                document.addEventListener('DOMContentLoaded', add, { once: true });
              } catch {}
            })();
            """;
        _cosmeticScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(script);
    }

    /// <summary>Re-applies light/dark preference and the Aero touches stylesheet (theme or settings changed).</summary>
    public async Task RefreshAppearanceAsync()
    {
        if (Core is not { } core) return;
        core.Profile.PreferredColorScheme = WebAppearance.ColorScheme;
        var script = WebAppearance.Script();
        if (_aeroScriptId is not null) core.RemoveScriptToExecuteOnDocumentCreated(_aeroScriptId);
        _aeroScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(script);
        if (!IsSuspended) _ = core.ExecuteScriptAsync(script); // update the page already on screen
    }

    private async Task CaptureAfterSettleAsync()
    {
        await Task.Delay(900); // let late images and fonts arrive
        if (IsSelected) await CapturePreviewAsync();
    }

    /// <summary>
    /// Takes a snapshot for the Tab Overview. Only works while the page is on screen (hidden WebViews don't
    /// paint), so it's called after loads, when leaving a tab, and just before the overview opens.
    /// </summary>
    public async Task CapturePreviewAsync()
    {
        if (Core is not { } core || View is not { IsVisible: true }) return;
        using var ms = new MemoryStream();
        try { await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, ms); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException) { return; }
        if (ms.Length == 0) return;
        ms.Position = 0;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 720;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            Preview = bmp;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or IOException) { }
    }

    private async Task ProbeReaderAsync()
    {
        if (Core is not { } core) return;
        try { IsReaderable = await core.ExecuteScriptAsync(Reader.ProbeScript) == "true"; }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { IsReaderable = false; }
    }

    /// <summary>Extracts the article and shows it in halcyon://reader. Returns false if nothing readable was found.</summary>
    public async Task<bool> OpenReaderAsync()
    {
        if (Core is not { } core || IsInternal) return false;
        string json;
        try { json = await core.ExecuteScriptAsync(Reader.ExtractScript); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { return false; }
        var article = System.Text.Json.Nodes.JsonNode.Parse(json);
        if (article is null) return false;
        ReaderArticle = article;
        ReaderSourceUrl = core.Source;
        Navigate(InternalPages.Url("reader") + "?url=" + Uri.EscapeDataString(core.Source));
        return true;
    }

    /// <summary>The engine's own tracking prevention, at the level chosen in Settings (the profile is shared, so this is per profile).</summary>
    public static void ApplyTrackingPrevention(CoreWebView2 core)
    {
        var level = AppServices.Settings.Current.TrackingPrevention == "strict"
            ? CoreWebView2TrackingPreventionLevel.Strict : CoreWebView2TrackingPreventionLevel.Balanced;
        try { if (core.Profile.PreferredTrackingPreventionLevel != level) core.Profile.PreferredTrackingPreventionLevel = level; }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
    }

    /// <summary>Call after the allow-list or filter lists change.</summary>
    public void ResetCosmetics() => _cosmeticHost = null;

    // ---- Back/forward history that survives restarts -----------------------------------------

    /// <summary>Halcyon's own record of this tab's back/forward list (see <see cref="TabHistory"/>); saved with the session.</summary>
    public TabHistory NavHistory { get; } = new();

    /// <summary>Restores a saved back/forward list; the tab opens on the saved current page.</summary>
    public void RestoreHistory(IReadOnlyList<NavEntry> entries, int index)
    {
        if (NavHistory.Restore(entries, index) is not { } current) return;
        _pendingUrl = current.Url;
        Url = current.Url;
        DisplayUrl = Omnibox.Display(current.Url);
        IsInternal = InternalPages.IsInternal(current.Url);
        InternalPage = InternalPages.PageName(current.Url);
        if (!string.IsNullOrWhiteSpace(current.Title)) Title = current.Title;
        UpdateNavState();
    }

    public void GoBack() => Step(NavHistory.Back(), back: true);
    public void GoForward() => Step(NavHistory.Forward(), back: false);

    /// <summary>Set HALCYON_HISTORY_LOG to a file path to trace back/forward bookkeeping (debugging).</summary>
    private static readonly string? HistoryLog = Environment.GetEnvironmentVariable("HALCYON_HISTORY_LOG");
    private void LogHistory(string what) { if (HistoryLog is not null) File.AppendAllText(HistoryLog, $"{DateTime.Now:HH:mm:ss.fff} [{Title}] {what} | model: {string.Join(" > ", NavHistory.Entries.Select(e => e.Url))} @{NavHistory.Index} awaiting={NavHistory.AwaitingLoad}\n"); }

    private void Step(NavStep step, bool back)
    {
        LogHistory((back ? "Back" : "Forward") + " -> " + step);
        switch (step)
        {
            case NavStep.Native when Core is { } core:
                if (back) core.GoBack(); else core.GoForward();
                break;
            case NavStep.Load load:
                Navigate(load.Entry.Url); // the browser doesn't have this entry: load it (history reset afterwards)
                break;
        }
        UpdateNavState();
    }

    private void UpdateNavState()
    {
        CanGoBack = NavHistory.CanGoBack;
        CanGoForward = NavHistory.CanGoForward;
    }

    private async Task SyncHistoryAsync()
    {
        if (Core is not { } core || NavHistory.AwaitingLoad) return;
        if (await ReadBrowserHistoryAsync(core) is not { } snap) return;
        NavHistory.OnBrowserHistory(snap.Entries, snap.Index);
        LogHistory($"sync browser=[{string.Join(" > ", snap.Entries.Select(e => e.Url))}] @{snap.Index}");
        UpdateNavState();
    }

    /// <summary>A remembered page finished loading: trim the browser's history to just this page, then sync.</summary>
    private async Task FinishHistoryLoadAsync(CoreWebView2 core)
    {
        try { await core.CallDevToolsProtocolMethodAsync("Page.resetNavigationHistory", "{}"); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException) { LogHistory("reset FAILED: " + ex.Message); }
        var snap = await ReadBrowserHistoryAsync(core);
        NavHistory.CompleteLoad(snap?.Entries ?? [], snap?.Index ?? 0);
        LogHistory($"load done, browser after reset=[{string.Join(" > ", (snap?.Entries ?? []).Select(e => e.Url))}] @{snap?.Index}");
        UpdateNavState();
    }

    /// <summary>The browser's real back/forward list, via the DevTools protocol (skips the blank start page).</summary>
    private static async Task<(List<NavEntry> Entries, int Index)?> ReadBrowserHistoryAsync(CoreWebView2 core)
    {
        try
        {
            var json = await core.CallDevToolsProtocolMethodAsync("Page.getNavigationHistory", "{}");
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var current = doc.RootElement.GetProperty("currentIndex").GetInt32();
            var list = new List<NavEntry>();
            var index = 0;
            var i = 0;
            foreach (var e in doc.RootElement.GetProperty("entries").EnumerateArray())
            {
                var url = e.GetProperty("url").GetString() ?? "";
                if (url is "about:blank" or "") { i++; continue; }
                if (i == current) index = list.Count;
                list.Add(new NavEntry(url, e.TryGetProperty("title", out var t) ? t.GetString() ?? "" : ""));
                i++;
            }
            if (current >= i || list.Count == 0) index = Math.Max(0, list.Count - 1);
            return (list, index);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException
                                       or System.Text.Json.JsonException or KeyNotFoundException or ArgumentException)
        {
            return null;
        }
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        IsLoading = false;
        // A page that fails to load still gets a document (an empty one, for the error page). Without one, nothing went wrong.
        var stayed = e.NavigationId == _leaving
                     && e.WebErrorStatus is CoreWebView2WebErrorStatus.ConnectionAborted or CoreWebView2WebErrorStatus.OperationCanceled;
        if (e.NavigationId == _leaving) StayedOnPage();
        PerfLog.Stage(this, "loaded");
        var core = Core;
        if (core is null) return;
        if (!NavHistory.AwaitingLoad) _ = SyncHistoryAsync();
        else if (e.NavigationId == _historyLoadNavigationId)
        {
            _historyLoadNavigationId = 0;
            _ = FinishHistoryLoadAsync(core);
        }
        // else: an older navigation finishing while the remembered page loads; wait for ours.
        if (HandleUpgradeCompleted(e, stayed)) return; // the secure version failed: the warning page is on its way
        if (e.IsSuccess && Uri.TryCreate(core.Source, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && !IsInternal
            && !IsShowingInsecureWarning(core.Source) && !_crashPageShown)
        {
            if (!IsPrivate) AppServices.Db.History.AddVisit(core.Source, core.DocumentTitle ?? "");
            _ = ProbeReaderAsync();
        }
        if (e.IsSuccess) _ = CaptureAfterSettleAsync();
        else if (stayed && _hadPage) { }
        else if (_enginePagesFor is not null) { } // the engine is showing its own page (SmartScreen's warning)
        else if (e.WebErrorStatus == CoreWebView2WebErrorStatus.Unknown && AppServices.Settings.Current.SmartScreen && !_downloadInNavigation
                 && (_topNavigationUrl ?? core.Source) is { } blocked && blocked.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            // Most likely SmartScreen stopped a phishing or malware site. Its warning (with "continue anyway") is one of
            // the engine's own pages, which Halcyon normally replaces: let the engine show it, for this address only.
            _enginePagesFor = blocked;
            core.Settings.IsBuiltInErrorPageEnabled = true;
            core.Navigate(blocked);
        }
        else if (!e.IsSuccess && !_downloadInNavigation && ErrorPage.ShouldShow(e.WebErrorStatus)
                 // document.open() while writing our error page reports itself as an aborted navigation: ignore it
                 && !(e.WebErrorStatus == CoreWebView2WebErrorStatus.ConnectionAborted && DateTime.UtcNow - _errorPageWrittenAt < TimeSpan.FromSeconds(3)))
            _ = ShowErrorPageAsync(e.WebErrorStatus, _topNavigationUrl ?? core.Source);
    }

    /// <summary>
    /// Writes the Aero error page into the failed document itself, so the address bar keeps the real URL and
    /// Back/Reload behave like any browser (no extra history entry).
    /// </summary>
    private async Task ShowErrorPageAsync(CoreWebView2WebErrorStatus status, string url)
    {
        if (status == CoreWebView2WebErrorStatus.ConnectionAborted)
        {
            // Also what a download looks like, when it's the first thing in a tab: the engine says so just after this.
            var failed = _newest;
            await Task.Delay(300);
            if (_downloadInNavigation || IsLoading || _newest != failed) return; // the last one: another page is here by now
        }
        if (Core is not { } core) return;
        var html = ErrorPage.Build(status, url);
        _errorPageWrittenAt = DateTime.UtcNow;
        try
        {
            var result = await core.ExecuteScriptAsync(
                $"(() => {{ document.open(); document.write({System.Text.Json.JsonSerializer.Serialize(html)}); document.close(); return location.href; }})()");
            if (result is "null" or "") core.NavigateToString(html);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            core.NavigateToString(html);
        }
        Title = "Can't load page";
    }

    private void UpdateFromSource()
    {
        var core = Core;
        if (core is null) return;
        Url = core.Source;
        DisplayUrl = Omnibox.Display(Url);
        IsInternal = InternalPages.IsInternal(Url);
        IsInReader = Url.StartsWith(InternalPages.Url("reader"), StringComparison.OrdinalIgnoreCase);
        InternalPage = InternalPages.PageName(Url);
        if (IsInternal) { Favicon = null; _faviconHost = null; }
        else if (Uri.TryCreate(Url, UriKind.Absolute, out var site) && site.Host != _faviconHost)
        {
            // New site: show its remembered icon right away (FaviconChanged replaces it if the site has a new one).
            Favicon = FaviconCache.Get(Url);
            _faviconHost = site.Host;
        }
        IsSecure = Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !IsInternal;
        RefreshBookmarkState();
        if (Uri.TryCreate(Url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https") Host = u.Host;
    }

    public void RefreshBookmarkState() =>
        IsBookmarked = !IsInternal && !string.IsNullOrEmpty(Url) && AppServices.Db.Bookmarks.Find(Url) is not null;

    private void OnTitleChanged(object? sender, object e)
    {
        var t = Core?.DocumentTitle;
        Title = string.IsNullOrWhiteSpace(t) ? (Host ?? "New Tab") : t;
        if (!IsPrivate && !IsInternal && !_crashPageShown && !string.IsNullOrWhiteSpace(t) && Url.StartsWith("http")) AppServices.Db.History.UpdateTitle(Url, t);
        _ = SyncHistoryAsync(); // so the saved back/forward list carries real page titles
    }

    private async Task LoadFaviconAsync()
    {
        var core = Core;
        if (core is null) return;
        if (IsInternal) return;
        if (string.IsNullOrEmpty(core.FaviconUri)) { Favicon = FaviconCache.Get(core.Source); return; } // none (yet): keep the remembered one
        try
        {
            await using var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            if (stream is null || stream.Length == 0) { Favicon = null; return; }
            var copy = new MemoryStream();
            await stream.CopyToAsync(copy);
            Favicon = FaviconCache.Put(core.Source, copy.ToArray(), remember: !IsPrivate); // remembered for restored tabs and next visits
            _faviconHost = Host;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or System.Runtime.InteropServices.COMException or FileFormatException)
        {
            Favicon = null;
        }
    }

    // ---- Lifecycle -------------------------------------------------------------------------

    public async Task<bool> TrySuspendAsync()
    {
        var core = Core;
        if (core is null || IsSuspended || IsSelected || IsAudible || core.IsSuspended) return false;
        try
        {
            IsSuspended = await core.TrySuspendAsync();
        }
        catch (InvalidOperationException) { IsSuspended = false; } // e.g. still visible
        return IsSuspended;
    }

    public void Resume()
    {
        if (Core is { IsSuspended: true } core) core.Resume();
        IsSuspended = false;
    }

    public void ToggleMute()
    {
        if (Core is { } core) core.IsMuted = !core.IsMuted;
    }

    /// <summary>
    /// The tab is closing while something downloads from it: gives up its view, silent and blank, for the window to keep until
    /// that's done. The page itself is gone, as with any closed tab.
    /// </summary>
    public WebView2? GiveUpView()
    {
        if (View is not { } view || Core is not { } core) return null;
        View = null;
        _initialized = false;
        try
        {
            core.IsMuted = true;
            core.Navigate("about:blank");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        return view;
    }

    public void Close()
    {
        View?.Dispose();
        View = null;
        _initialized = false;
    }
}
