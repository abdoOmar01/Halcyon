using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Halcyon.App.Services;
using Halcyon.Core;

namespace Halcyon.App.Browser;

/// <summary>
/// RPC between internal pages (halcyon://settings/ and the rest) and the host.
/// Page → host: {"id": 1, "type": "history.list", "args": {...}}
/// Host → page: {"id": 1, "result": ...} or {"id": 1, "error": "..."}; pushes: {"event": "theme", "data": ...}
/// Only messages whose source is the internal origin are honoured.
/// </summary>
internal static class PageBridge
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async void Handle(BrowserTab tab, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!InternalPages.IsInternal(e.Source) || tab.Core is null) return;
        var page = InternalPages.PageName(e.Source);

        JsonNode? msg;
        try { msg = JsonNode.Parse(e.WebMessageAsJson); }
        catch (JsonException) { return; }
        var id = msg?["id"]?.GetValue<int>() ?? 0;
        var type = msg?["type"]?.GetValue<string>() ?? "";
        var args = msg?["args"] as JsonObject ?? [];

        // The engine tells pages nothing while one of its events is being handled, and a file dialog would keep this one going:
        // the Passwords page couldn't clear itself if the vault locked meanwhile.
        await System.Windows.Threading.Dispatcher.Yield();
        if (tab.Core is null) return;

        object? result;
        string? error = null;
        try { result = await Dispatch(tab, page, type, args); }
        catch (Exception ex) { result = null; error = ex.Message; }

        tab.PostToPage(page, JsonSerializer.Serialize(new { id, result, error }, Json));
    }

    public static void Push(BrowserTab tab, string evt, object? data)
    {
        if (tab.Core is { } core && InternalPages.PageName(core.Source) is { } page)
            tab.PostToPage(page, JsonSerializer.Serialize(new { @event = evt, data }, Json));
    }

    private static string Str(JsonObject a, string key) => a[key]?.GetValue<string>() ?? "";
    private static long Long(JsonObject a, string key) => a[key]?.GetValue<long>() ?? 0;
    private static long? OptLong(JsonObject a, string key) => a[key] is JsonValue v && v.TryGetValue<long>(out var n) ? n : null;

    /// <param name="page">The internal page that asks ("settings", ...), from the message's source.</param>
    private static async Task<object?> Dispatch(BrowserTab tab, string? page, string type, JsonObject a)
    {
        // Passwords are only for the Passwords page: a flaw in any other page can't reach them.
        if (type.StartsWith("vault.", StringComparison.Ordinal) && page != "passwords") throw new InvalidOperationException("Only the Passwords page can do that.");
        var shell = tab.Owner ?? throw new InvalidOperationException("Tab has no window");
        var db = AppServices.Db;
        var settings = AppServices.Settings;

        switch (type)
        {
            case "theme": return ThemeInfo(tab);

            // The page has drawn what it asked for at load (halcyon.js). Only timed with HALCYON_PERF_LOG.
            case "perf": PerfLog.Stage(tab, "ready"); return null;

            case "navigate":
            {
                var url = Omnibox.Resolve(Str(a, "text"), settings.Current.SearchTemplate);
                if (url is null) return false;
                if (a["newTab"]?.GetValue<bool>() == true) shell.OpenTab(url, background: true);
                else tab.Navigate(url);
                return true;
            }

            // The New Tab search box's dropdown: the same list as the address bar. The page asks once at once
            // (history and bookmarks), then again with web=true after a pause in typing.
            case "suggest":
            {
                var text = Str(a, "text");
                var rows = SuggestionBuilder.Local(text, tab);
                if (a["web"]?.GetValue<bool>() == true && rows.Count > 0)
                    rows = SuggestionBuilder.Merge(rows, SuggestionBuilder.Web(text, await SuggestService.GetAsync(text, CancellationToken.None)));
                return rows.Take(SuggestionBuilder.MaxRows).Select(s => new { text = s.Text, detail = s.Detail, url = s.Url, kind = s.Kind, tab = s.Tab?.Id }).ToList();
            }

            // A "Switch to tab" row. Only tabs this one may find; if it has been closed since, its address opens here.
            case "tab.switch":
            {
                if (page != "newtab") throw new InvalidOperationException("Only the New Tab page can do that.");
                var id = Long(a, "id");
                if (WindowManager.TabsInReach(tab).FirstOrDefault(t => t.Id == id) is { } open && WindowManager.SwitchTo(open, tab)) return true;
                if (Omnibox.Resolve(Str(a, "url"), settings.Current.SearchTemplate) is { } address) tab.Navigate(address);
                return false;
            }

            case "topSites":
            {
                var bookmarks = db.Bookmarks.Links().Take(8).Select(b => new { url = b.Url, title = b.Title, bookmark = true });
                var top = db.History.TopSites(16).Select(s => new { url = s.Url, title = s.Title, bookmark = false });
                return bookmarks.Concat(top).DistinctBy(s => s.url).Take(12)
                    .Select(s => new { s.url, s.title, s.bookmark, icon = FaviconCache.DataUri(s.url) }).ToList();
            }

            case "history.list":
                return db.History.Recent(Str(a, "q"), (int)Math.Clamp(Long(a, "limit"), 1, 500), (int)Long(a, "offset"));
            case "history.delete": db.History.Delete(Long(a, "id")); return true;
            case "history.clear": db.History.Clear(); return true;

            case "bookmarks.list": return db.Bookmarks.All();
            case "bookmarks.add": return db.Bookmarks.Add(Str(a, "url"), Str(a, "title"), OptLong(a, "parentId"));
            case "bookmarks.addFolder": return db.Bookmarks.AddFolder(Str(a, "title"), OptLong(a, "parentId"));
            case "bookmarks.rename": db.Bookmarks.Rename(Long(a, "id"), Str(a, "title")); return true;
            case "bookmarks.edit": db.Bookmarks.Update(Long(a, "id"), Str(a, "title"), Str(a, "url")); return true;
            case "bookmarks.move": return db.Bookmarks.Move(Long(a, "id"), OptLong(a, "parentId"), OptLong(a, "beforeId"));
            case "bookmarks.remove": db.Bookmarks.Remove(Long(a, "id")); return true;
            case "bookmarks.countInside": return db.Bookmarks.CountInside(Long(a, "id"));

            case "data.browsers": return YourData.Browsers();
            case "data.importBrowser":
                return await YourData.ImportFromBrowserAsync((int)Long(a, "index"), Bool(a, "bookmarks", true), Bool(a, "history", false));
            case "data.importBookmarksFile": return await YourData.ImportBookmarksFileAsync(OwnerWindow(tab));
            case "data.exportBookmarks": return await YourData.ExportBookmarksAsync(OwnerWindow(tab));
            case "data.exportHistory": return await YourData.ExportHistoryAsync(OwnerWindow(tab));
            case "data.exportSettings": return await YourData.ExportSettingsAsync(OwnerWindow(tab));
            case "data.backup": return await YourData.BackupAsync(OwnerWindow(tab));
            case "data.restore": return YourData.Restore(OwnerWindow(tab));

            case "downloads.list":
                return AppServices.Downloads.Items.Select(d => new
                {
                    id = d.Id, url = d.Url, fileName = d.FileName, path = d.FilePath,
                    state = d.State, status = d.Status, percent = d.Percent, exists = File.Exists(d.FilePath),
                }).ToList();
            case "downloads.open": FindDownload(a)?.OpenCommand.Execute(null); return true;
            case "downloads.show": FindDownload(a)?.ShowInFolderCommand.Execute(null); return true;
            case "downloads.cancel": FindDownload(a)?.CancelCommand.Execute(null); return true;
            case "downloads.clear": AppServices.Downloads.ClearFinished(); return true;

            case "settings.get": return SettingsInfo();
            case "settings.set":
                ApplySetting(Str(a, "key"), a["value"]);
                return SettingsInfo();
            case "https.unexcept":
                AppServices.Settings.Update(s => s.HttpsOnlyExceptions.Remove(HttpsOnly.HostKey(Str(a, "host"))));
                return SettingsInfo();
            case "popups.unallow":
                AppServices.Settings.Update(s => s.PopupAllowList.Remove(HttpsOnly.HostKey(Str(a, "host"))));
                return SettingsInfo();
            case "zoom.forget":
                AppServices.Settings.Update(s => s.SiteZoom.Remove(Str(a, "host")));
                return SettingsInfo();
            case "settings.pickFolder":
            {
                var dlg = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = settings.Current.DownloadDirectory };
                if (dlg.ShowDialog() == true) settings.Update(s => s.DownloadFolder = dlg.FolderName);
                return SettingsInfo();
            }
            case "adblock.update":
                await AppServices.AdBlock.LoadAndRefreshAsync(force: true);
                shell.ResetCosmetics();
                return SettingsInfo();
            case "adblock.allow":
                AppServices.AdBlock.SetSiteAllowed(Str(a, "host"), a["allowed"]?.GetValue<bool>() ?? false);
                shell.ResetCosmetics();
                return SettingsInfo();

            case "data.clear":
            {
                var kinds = Str(a, "what") switch
                {
                    "cache" => CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage,
                    "cookies" => CoreWebView2BrowsingDataKinds.Cookies | CoreWebView2BrowsingDataKinds.AllDomStorage,
                    _ => CoreWebView2BrowsingDataKinds.AllProfile,
                };
                await tab.Core!.Profile.ClearBrowsingDataAsync(kinds);
                if (Str(a, "what") == "all") db.History.Clear();
                return true;
            }

            case "permissions.list":
            {
                var settingsList = await tab.Core!.Profile.GetNonDefaultPermissionSettingsAsync();
                return settingsList.Select(p => new
                {
                    origin = p.PermissionOrigin,
                    kind = (int)p.PermissionKind,
                    name = WebUi.Name(p.PermissionKind),
                    state = p.PermissionState == CoreWebView2PermissionState.Allow ? "Allowed" : "Blocked",
                }).OrderBy(p => p.origin).ToList();
            }
            case "permissions.reset":
                await tab.Core!.Profile.SetPermissionStateAsync((CoreWebView2PermissionKind)(int)Long(a, "kind"), Str(a, "origin"),
                    CoreWebView2PermissionState.Default);
                return true;

            case "vault.state": return VaultState();
            case "vault.create":
            {
                var pw = Str(a, "password");
                if (VaultService.Exists) throw new InvalidOperationException("There already is a vault.");
                if (pw.Length < 8) throw new InvalidOperationException("Use at least 8 characters.");
                var (added, unreadable) = await VaultService.CreateAsync(pw);
                return new { state = VaultState(), imported = added, unreadable };
            }
            case "vault.unlock": return new { ok = await VaultService.UnlockAsync(Str(a, "password")), state = VaultState() };
            case "vault.lock": VaultService.Lock(); return VaultState();
            case "vault.list":
                return (VaultService.Peek ?? throw new VaultLockedException()).Logins.OrderBy(l => HostOf(l.Origin)).ThenBy(l => l.Username).Select(l => new
                {
                    id = l.Id, origin = l.Origin, host = HostOf(l.Origin), username = l.Username, note = l.Note,
                    updated = l.Updated, lastUsed = l.LastUsed,
                }).ToList();
            case "vault.reveal": return FindLogin(a).Password;
            case "vault.copy":
            {
                var l = FindLogin(a);
                VaultService.CopySecret(Str(a, "what") == "username" ? l.Username : l.Password);
                return true;
            }
            case "vault.copyText": VaultService.CopySecret(Str(a, "text")); return true;
            case "vault.save":
            {
                var v = OpenVault();
                var url = Str(a, "url").Trim();
                if (!url.Contains("://")) url = "https://" + url;
                if (Vault.OriginOf(url) is null) throw new InvalidOperationException("Enter the site's web address, like example.com.");
                if (Str(a, "password").Length == 0) throw new InvalidOperationException("The password is empty.");
                var id = Str(a, "id");
                if (id.Length > 0 && v.Logins.FirstOrDefault(l => l.Id == id) is { } old)
                    v.Update(old with { Origin = url, Username = Str(a, "username"), Password = Str(a, "password"), Note = Str(a, "note") });
                else v.Upsert(url, Str(a, "username"), Str(a, "password"), Str(a, "note"));
                VaultService.NotifyChanged();
                return true;
            }
            case "vault.delete": OpenVault().Remove(Str(a, "id")); VaultService.NotifyChanged(); return true;
            case "vault.generate":
                return PasswordGenerator.Generate((int)Math.Clamp(Long(a, "length"), 8, 128),
                    Bool(a, "upper", true), Bool(a, "digits", true), Bool(a, "symbols", true));
            case "vault.import":
            {
                OpenVault();
                var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Password files (*.csv)|*.csv|All files|*.*", Title = "Import passwords", InitialDirectory = YourData.Documents };
                if (dlg.ShowDialog(OwnerWindow(tab)) != true) return new { cancelled = true };
                var (entries, err) = PasswordCsv.Read(await File.ReadAllTextAsync(dlg.FileName));
                if (err is not null) return new { error = err };
                // Asked for only now: the vault may have locked while the dialog was open.
                var (added, updated) = OpenVault().Merge(entries.Select(x => (x.Url, x.Username, x.Password, x.Note)));
                VaultService.NotifyChanged();
                return new { added, updated, skipped = entries.Count - added - updated };
            }
            case "vault.export":
            {
                OpenVault();
                if (!await VaultService.CheckPasswordAsync(Str(a, "password"))) return new { error = "That isn't the master password." };
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    Filter = "Password file (*.csv)|*.csv", Title = "Export passwords",
                    FileName = $"Halcyon passwords {DateTime.Now:yyyy-MM-dd}.csv",
                    InitialDirectory = YourData.Documents,
                };
                if (dlg.ShowDialog(OwnerWindow(tab)) != true) return new { cancelled = true };
                var logins = OpenVault().Logins.ToList(); // only now: the vault may have locked while the dialog was open
                await File.WriteAllTextAsync(dlg.FileName, PasswordCsv.Write(logins), new System.Text.UTF8Encoding(false));
                return new { path = dlg.FileName, count = logins.Count };
            }
            case "vault.changePassword":
            {
                OpenVault();
                if (!await VaultService.CheckPasswordAsync(Str(a, "current"))) throw new InvalidOperationException("The current master password isn't right.");
                if (Str(a, "next").Length < 8) throw new InvalidOperationException("Use at least 8 characters.");
                await VaultService.ChangePasswordAsync(Str(a, "next"));
                return true;
            }
            case "vault.unnever": OpenVault().SetNeverSave(Str(a, "origin"), false); VaultService.NotifyChanged(); return VaultState();
            case "vault.importEngine":
            {
                OpenVault();
                var (added, updated, unreadable, error) = VaultService.ImportFromEngine();
                return new { added, updated, unreadable, error };
            }

            case "vault.oldCopies":
                return await VaultService.OldCopiesAsync() is { } copies
                    ? new { count = copies.Count, missing = copies.Missing, unreadable = copies.Unreadable, canDelete = copies.CanDelete }
                    : null;
            case "vault.deleteOldCopies": OpenVault(); await VaultService.DeleteOldCopiesAsync(); return true;

            case "reader.get":
                return new { url = tab.ReaderSourceUrl, article = tab.ReaderArticle };

            case "about":
                return new
                {
                    version = typeof(PageBridge).Assembly.GetName().Version?.ToString(3),
                    engine = AppServices.WebEnv.BrowserVersionString,
                    dataFolder = AppPaths.Root,
                    errors = CrashReporter.Info(),
                };
            case "errors.show": CrashReporter.Show(); return true;
            case "errors.delete": CrashReporter.Delete(); return CrashReporter.Info();
            case "update.get": return UpdateInfo();
            case "update.check":
                _ = AppServices.Updater.CheckAsync();
                return UpdateInfo();
            case "update.restart":
                // After this call has been answered: it closes the page that made it.
                _ = System.Windows.Application.Current.Dispatcher.BeginInvoke(() => (OwnerWindow(tab) as MainWindow)?.RestartToUpdate());
                return true;
            case "defaultBrowser.get": return DefaultBrowserInfo();
            case "defaultBrowser.choose": DefaultBrowser.OpenWindowsSettings(); return DefaultBrowserInfo();
            case "openDataFolder":
                Process.Start("explorer.exe", $"\"{AppPaths.Root}\"");
                return true;

            default: throw new InvalidOperationException($"Unknown request '{type}'");
        }
    }

    private static bool Bool(JsonObject a, string key, bool fallback) =>
        a[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;

    private static string HostOf(string origin) => Uri.TryCreate(origin, UriKind.Absolute, out var u) ? u.Host : origin;

    private static System.Windows.Window? OwnerWindow(BrowserTab tab) =>
        tab.View is { } view ? System.Windows.Window.GetWindow(view) : System.Windows.Application.Current.MainWindow;

    private static Vault OpenVault() => VaultService.Current ?? throw new VaultLockedException();

    private static Login FindLogin(JsonObject a) =>
        OpenVault().Logins.FirstOrDefault(l => l.Id == Str(a, "id")) ?? throw new InvalidOperationException("That login is gone.");

    private static object VaultState()
    {
        var s = AppServices.Settings.Current;
        var v = VaultService.Peek;
        return new
        {
            exists = VaultService.Exists,
            unlocked = v is not null,
            count = v?.Logins.Count ?? 0,
            never = v?.NeverSave.ToList() ?? [],
            autoFill = s.VaultAutoFill,
            autoLockMinutes = s.VaultAutoLockMinutes,
            lockWithWindows = s.VaultLockWithWindows,
            addressAutofill = s.AddressAutofill,
        };
    }

    private static DownloadItem? FindDownload(JsonObject a)
    {
        var id = Long(a, "id");
        return AppServices.Downloads.Items.FirstOrDefault(d => d.Id == id);
    }

    /// <summary>The palette a page should use. Private windows always get the dark violet "private" look.</summary>
    public static object ThemeInfo(BrowserTab tab) => tab.IsPrivate
        ? new { name = "night", dark = true, accent = "#b48cff", glow = "#c27cff", @private = true, sounds = AppServices.Settings.Current.SoundEffects }
        : new
        {
            name = ThemeManager.Current.ToLowerInvariant(),
            dark = ThemeManager.IsDark,
            accent = ThemeManager.Css("AccentColor"),
            glow = ThemeManager.Css("GlowColor"),
            @private = false,
            sounds = AppServices.Settings.Current.SoundEffects,
        };

    private static object UpdateInfo()
    {
        var u = AppServices.Updater;
        return new
        {
            state = u.State.ToString(), version = u.Version, progress = u.Progress, error = u.Error,
            lastCheck = u.LastCheck?.ToLocalTime().ToString("g"), releases = Updater.Repository + "/releases",
        };
    }

    private static object DefaultBrowserInfo() => new
    {
        installed = DefaultBrowser.CanRegister, isDefault = DefaultBrowser.IsDefault, releases = Updater.Repository + "/releases/latest",
    };

    private static object SettingsInfo()
    {
        var s = AppServices.Settings.Current;
        var ab = AppServices.AdBlock;
        return new
        {
            searchEngine = s.SearchEngine,
            searchEngines = SearchEngine.All.Select(e => e.Name),
            searchSuggestions = s.SearchSuggestions,
            soundEffects = s.SoundEffects,
            suggestionsAvailable = SearchEngine.ByName(s.SearchEngine).SuggestTemplate is not null,
            homePage = s.HomePage,
            theme = s.Theme,
            aeroWebTouches = s.AeroWebTouches,
            tabLayout = s.TabLayout,
            colorScheme = s.ColorScheme,
            themes = Settings.Themes,
            adBlock = s.AdBlock,
            adBlockAllowList = s.AdBlockAllowList,
            adBlockRules = ab.RuleCount,
            adBlockUpdated = ab.ListsUpdated?.ToString("g"),
            restoreSession = s.RestoreSession,
            autoUpdate = s.AutoUpdate,
            showBookmarksBar = s.ShowBookmarksBar,
            suspendTabsAfterMinutes = s.SuspendTabsAfterMinutes,
            downloadFolder = s.DownloadDirectory,
            httpsOnly = s.HttpsOnly,
            smartScreen = s.SmartScreen,
            httpsOnlyExceptions = s.HttpsOnlyExceptions,
            popupAllowList = s.PopupAllowList,
            siteZoom = s.SiteZoom.Select(z => new { host = z.Key, percent = ZoomLevels.Clamp(z.Value) }),
            trackingPrevention = s.TrackingPrevention,
            notificationPrompts = s.NotificationPrompts,
            clearHistoryOnExit = s.ClearHistoryOnExit,
            clearCookiesOnExit = s.ClearCookiesOnExit,
            clearCacheOnExit = s.ClearCacheOnExit,
            clearDownloadsOnExit = s.ClearDownloadsOnExit,
        };
    }

    private static void ApplySetting(string key, JsonNode? v)
    {
        AppServices.Settings.Update(s =>
        {
            switch (key)
            {
                case "searchEngine": s.SearchEngine = SearchEngine.ByName(v?.GetValue<string>()).Name; break;
                case "homePage": s.HomePage = string.IsNullOrWhiteSpace(v?.GetValue<string>()) ? InternalPages.NewTabDisplay : v!.GetValue<string>().Trim(); break;
                case "theme": s.Theme = v?.GetValue<string>() ?? "Sky"; break;
                case "adBlock": s.AdBlock = v?.GetValue<bool>() ?? true; break;
                case "searchSuggestions": s.SearchSuggestions = v?.GetValue<bool>() ?? true; break;
                case "vaultAutoFill": s.VaultAutoFill = v?.GetValue<bool>() ?? true; break;
                case "vaultAutoLockMinutes": s.VaultAutoLockMinutes = Math.Clamp(v?.GetValue<int>() ?? 0, 0, 1440); break;
                case "vaultLockWithWindows": s.VaultLockWithWindows = v?.GetValue<bool>() ?? true; break;
                case "addressAutofill": s.AddressAutofill = v?.GetValue<bool>() ?? true; break;
                case "soundEffects": s.SoundEffects = v?.GetValue<bool>() ?? true; break;
                case "tabLayout": s.TabLayout = v?.GetValue<string>() == "compact" ? "compact" : "classic"; break;
                case "aeroWebTouches": s.AeroWebTouches = v?.GetValue<bool>() ?? true; break;
                case "colorScheme": s.ColorScheme = v?.GetValue<string>() == "system" ? "system" : "theme"; break;
                case "restoreSession": s.RestoreSession = v?.GetValue<bool>() ?? true; break;
                case "autoUpdate": s.AutoUpdate = v?.GetValue<bool>() ?? true; break;
                case "showBookmarksBar": s.ShowBookmarksBar = v?.GetValue<bool>() ?? true; break;
                case "smartScreen": s.SmartScreen = v?.GetValue<bool>() ?? true; break;
                case "httpsOnly": s.HttpsOnly = v?.GetValue<bool>() ?? true; break;
                case "trackingPrevention": s.TrackingPrevention = v?.GetValue<string>() == "strict" ? "strict" : "balanced"; break;
                case "notificationPrompts": s.NotificationPrompts = v?.GetValue<bool>() ?? false; break;
                case "clearHistoryOnExit": s.ClearHistoryOnExit = v?.GetValue<bool>() ?? false; break;
                case "clearCookiesOnExit": s.ClearCookiesOnExit = v?.GetValue<bool>() ?? false; break;
                case "clearCacheOnExit": s.ClearCacheOnExit = v?.GetValue<bool>() ?? false; break;
                case "clearDownloadsOnExit": s.ClearDownloadsOnExit = v?.GetValue<bool>() ?? false; break;
                case "suspendTabsAfterMinutes": s.SuspendTabsAfterMinutes = Math.Clamp(v?.GetValue<int>() ?? 5, 0, 240); break;
                default: throw new InvalidOperationException($"Unknown setting '{key}'");
            }
        });
    }
}
