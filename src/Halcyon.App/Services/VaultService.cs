using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Halcyon.App.Browser;
using Halcyon.App.Controls;
using Halcyon.Core;

namespace Halcyon.App.Services;

/// <summary>A login a page just submitted, waiting for the user to save it (or not).</summary>
/// <param name="Generated">Halcyon made the password ("Use a strong password"), so until it's saved this may be the only copy.</param>
internal sealed record LoginOffer(string Origin, string Username, string Password, bool IsUpdate, bool Generated = false)
{
    public DateTime At { get; } = DateTime.UtcNow;
    public string Host => Uri.TryCreate(Origin, UriKind.Absolute, out var u) ? u.Host : Origin;
}

/// <summary>
/// The password vault while Halcyon runs: unlocking (master password), noticing logins on pages, offering to save them,
/// and filling them back in. Pages can only ever hand logins in, for their own origin; nothing secret is ever sent to a page
/// by message. Filling writes into the page's fields from a world the page can't touch, after checking there that the page is the
/// login's site, and by itself only once the user clicks or tabs into a login field.
/// </summary>
internal static class VaultService
{
    /// <summary>The vault file. HALCYON_VAULT_PATH points it elsewhere, for testing without touching the real one.</summary>
    public static string FilePath { get; } =
        Environment.GetEnvironmentVariable("HALCYON_VAULT_PATH") is { Length: > 0 } test ? test : Path.Combine(AppPaths.Root, "vault.hcv");

    private static Vault? _vault;
    private static DateTime _lastUse;
    private static DispatcherTimer? _lockTimer;
    /// <summary>"Never for this site" before a vault exists: remembered until Halcyon closes.</summary>
    private static readonly HashSet<string> SessionNever = [];

    /// <summary>Locked, unlocked, created, or the logins changed.</summary>
    public static event Action? StateChanged;
    /// <summary>A page submitted a login worth saving. The bool: open the flyout by itself (false while the vault is locked).</summary>
    public static event Action<BrowserTab, bool>? LoginOffered;

    public static bool Exists => Vault.Exists(FilePath);
    public static bool IsUnlocked => _vault is not null;

    /// <summary>The open vault (and counts as using it, for auto-lock), or null while locked.</summary>
    public static Vault? Current
    {
        get
        {
            if (_vault is not null) _lastUse = DateTime.UtcNow;
            return _vault;
        }
    }

    /// <summary>The open vault without counting as use. For anything a website or a timer can cause, so those can't hold off auto-lock.</summary>
    public static Vault? Peek => _vault;

    public static void NotifyChanged() => StateChanged?.Invoke();

    // ---- Locking ----------------------------------------------------------------------------

    /// <summary>Unlocks with the master password. The key derivation is deliberately slow, so it runs off the UI thread.</summary>
    public static async Task<bool> UnlockAsync(string password)
    {
        if (_vault is not null) return true;
        WatchWindows();
        var locks = _windowsLocks;
        var path = FilePath;
        Vault? vault;
        try { vault = await Task.Run(() => Vault.Unlock(path, password)); }
        catch (Exception e) when (IsFileProblem(e)) { throw new InvalidOperationException(Explain(e), e); }
        if (vault is null) return false;
        if (locks != _windowsLocks) { vault.Lock(); throw new VaultLockedException(); } // checking takes a moment: don't open behind the lock screen
        if (_vault is not null) { vault.Lock(); return true; } // unlocked meanwhile, in another window
        Opened(vault);
        return true;
    }

    /// <summary>Is this the master password? (Asked again before exporting.)</summary>
    public static async Task<bool> CheckPasswordAsync(string password)
    {
        var path = FilePath;
        try { return await Task.Run(() => Vault.Unlock(path, password) is { } v && Forget(v)); }
        catch (Exception e) when (IsFileProblem(e)) { throw new InvalidOperationException(Explain(e), e); }
        static bool Forget(Vault v) { v.Lock(); return true; }
    }

    /// <summary>Creates the vault, then brings over what the engine saved before (once).</summary>
    public static async Task<(int Added, int Unreadable)> CreateAsync(string password)
    {
        WatchWindows();
        var locks = _windowsLocks;
        var path = FilePath;
        var vault = await Task.Run(() => Vault.Create(path, password));
        if (locks != _windowsLocks) { vault.Lock(); throw new VaultLockedException(); } // it's there, but locked
        Opened(vault);
        if (AppServices.Settings.Current.EdgePasswordsImported) return (0, 0);
        var r = ImportFromEngine();
        return (r.Added + r.Updated, r.Unreadable);
    }

    public static async Task ChangePasswordAsync(string newPassword)
    {
        if (_vault is not { } v) throw new InvalidOperationException("The vault is locked.");
        await Task.Run(() => v.ChangePassword(newPassword));
        Touch();
    }

    /// <summary>The vault file couldn't be read or written (as opposed to a wrong password).</summary>
    private static bool IsFileProblem(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException;

    private static string Explain(Exception e) => e is InvalidDataException or JsonException
        ? "The password file (vault.hcv) is damaged. " + (Vault.LooksWhole(FilePath + ".bak")
            ? "The copy from before its last change is next to it in Halcyon's data folder, as vault.hcv.bak: keep a copy of that one."
            : "The copy next to it in Halcyon's data folder (vault.hcv.bak) is missing or damaged too. A backup of Halcyon may still have your passwords. " +
              "To start over with an empty vault, move both files out of that folder.")
        : $"The password file couldn't be used: {e.Message}";

    /// <summary>Remembers that a login was just used. Only for sorting, so a file that can't be written right now doesn't matter.</summary>
    private static void MarkUsed(string id)
    {
        try { _vault?.MarkUsed(id); }
        catch (Exception e) when (IsFileProblem(e)) { }
    }

    /// <summary>Windows locked, the user switched or signed out, or the PC is going to sleep.</summary>
    private static void LockWithWindows()
    {
        if (Application.Current?.Dispatcher is not { } ui) return;
        if (!ui.CheckAccess()) { ui.BeginInvoke(LockWithWindows); return; }
        if (!AppServices.Settings.Current.VaultLockWithWindows) return;
        _windowsLocks++;
        if (_vault is not null) { Lock(); return; }
        ForgetOffers();
        StateChanged?.Invoke(); // a master password may be typed on the Passwords page
    }

    /// <summary>How often Windows has locked, to notice it happening while a master password is being checked.</summary>
    private static int _windowsLocks;
    private static bool _watching;

    /// <summary>From before the first unlock, so Windows locking in the middle of that one counts too.</summary>
    private static void WatchWindows()
    {
        if (_watching) return;
        _watching = true;
        Microsoft.Win32.SystemEvents.SessionSwitch += (_, e) =>
        {
            if (e.Reason is Microsoft.Win32.SessionSwitchReason.SessionLock or Microsoft.Win32.SessionSwitchReason.SessionLogoff
                or Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect or Microsoft.Win32.SessionSwitchReason.RemoteDisconnect) LockWithWindows();
        };
        Microsoft.Win32.SystemEvents.PowerModeChanged += (_, e) => { if (e.Mode == Microsoft.Win32.PowerModes.Suspend) LockWithWindows(); };
    }

    public static void Lock()
    {
        if (_vault is null) return;
        _vault.Lock();
        _vault = null;
        ForgetOffers();
        StateChanged?.Invoke();
    }

    private static void ForgetOffers()
    {
        foreach (var window in WindowManager.Windows) window.ForgetOffers();
    }

    private static void Opened(Vault vault)
    {
        _vault = vault;
        Touch();
        if (_lockTimer is null)
        {
            _lockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            _lockTimer.Tick += (_, _) =>
            {
                var minutes = AppServices.Settings.Current.VaultAutoLockMinutes;
                if (minutes > 0 && _vault is not null && DateTime.UtcNow - _lastUse > TimeSpan.FromMinutes(minutes)) Lock();
            };
            _lockTimer.Start();
        }
        StateChanged?.Invoke();
        // After what opened it: a new vault is about to get the old store's logins.
        Application.Current.Dispatcher.BeginInvoke(OfferToDeleteOldCopies, DispatcherPriority.ApplicationIdle);
    }

    private static void Touch() => _lastUse = DateTime.UtcNow;

    // ---- Asking the user ------------------------------------------------------------------------

    /// <summary>Unlocks (or, the first time, creates) the vault by asking in a glass dialog. False if the user backs out.</summary>
    public static bool EnsureUnlocked(Window? owner)
    {
        if (_vault is not null) { Touch(); return true; }
        WatchWindows();
        return Exists ? AskToUnlock(owner) : AskToCreate(owner);
    }

    private static bool AskToUnlock(Window? owner)
    {
        var path = FilePath;
        Vault? opened = null;
        var locks = 0;
        var r = AeroDialog.Show(owner, new AeroDialogOptions
        {
            Heading = "Unlock your passwords",
            Message = "Enter your Halcyon master password.",
            Icon = "IconKey",
            OkText = "Unlock",
            PasswordOnly = "Master password",
            Validate = res =>
            {
                locks = _windowsLocks;
                try { return (opened = Vault.Unlock(path, res.Password)) is null ? "That isn't the master password." : null; }
                catch (Exception e) when (IsFileProblem(e)) { return Explain(e); }
            },
        });
        if (!r.Ok || opened is null) return false;
        if (locks != _windowsLocks) { opened.Lock(); return false; }
        Opened(opened);
        return true;
    }

    private static bool AskToCreate(Window? owner)
    {
        var r = AeroDialog.Show(owner, new AeroDialogOptions
        {
            Heading = "Choose a master password",
            Message = "Halcyon keeps your passwords in an encrypted file on this PC, locked with this password.\n\n" +
                      "Nobody can reset it, not even Halcyon: if you forget it, the saved passwords are gone. " +
                      "Pick something long that you'll remember, and export a copy of your passwords now and then.",
            Icon = "IconKey",
            OkText = "Create",
            PasswordOnly = "Master password",
            ConfirmPassword = true,
            Validate = res => res.Password.Length < 8 ? "Use at least 8 characters." : null,
        });
        if (!r.Ok) return false;
        try { Opened(Vault.Create(FilePath, r.Password)); }
        catch (Exception e) when (IsFileProblem(e)) { ShowProblem(owner, e); return false; }
        if (!AppServices.Settings.Current.EdgePasswordsImported)
        {
            var (added, updated, unreadable, _) = ImportFromEngine();
            if (added + updated + unreadable > 0)
                AeroDialog.Show(owner, new AeroDialogOptions
                {
                    Heading = "Passwords brought over",
                    Icon = "IconKey",
                    Message = $"{Count(added + updated, "password")} saved earlier in Halcyon {(added + updated == 1 ? "is" : "are")} now in your vault." +
                              (unreadable > 0 ? $"\n{Count(unreadable, "password")} couldn't be read; save {(unreadable == 1 ? "it" : "them")} again when you sign in." : ""),
                    CancelText = null,
                });
        }
        return true;
    }

    private static void ShowProblem(Window? owner, Exception e) =>
        AeroDialog.Show(owner, new AeroDialogOptions { Heading = "That wasn't saved", Icon = "IconKey", Message = Explain(e), CancelText = null });

    private static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";

    // ---- The engine's old password store --------------------------------------------------------

    /// <summary>The logins the engine (WebView2) saved in Halcyon's profile, or null if it has no store. Only Halcyon's own profile is read.</summary>
    private static EdgeLoginImport.Result? ReadEngineStore(out bool hasKey)
    {
        hasKey = false;
        var root = Path.Combine(AppPaths.WebData, "EBWebView");
        var localState = Path.Combine(root, "Local State");
        var loginData = Path.Combine(root, "Default", "Login Data");
        if (!File.Exists(localState) || !File.Exists(loginData)) return null;
        string json;
        using (var f = new FileStream(localState, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(f))
            json = reader.ReadToEnd();
        var key = EdgeLoginImport.KeyFromLocalState(json, b => ProtectedData.Unprotect(b, null, DataProtectionScope.CurrentUser));
        hasKey = key is not null;
        var r = EdgeLoginImport.Read(loginData, key ?? new byte[32]); // without the key they're all counted as unreadable
        if (key is not null) CryptographicOperations.ZeroMemory(key);
        return r;
    }

    private static bool IsStoreProblem(Exception e) =>
        e is IOException or UnauthorizedAccessException or CryptographicException or Microsoft.Data.Sqlite.SqliteException;

    /// <summary>
    /// Copies the logins in the engine's store into the vault. Ones the vault has already stay as they are: the engine's are older.
    /// </summary>
    public static (int Added, int Updated, int Unreadable, string? Error) ImportFromEngine()
    {
        if (_vault is not { } vault) return (0, 0, 0, "The vault is locked.");
        try
        {
            if (ReadEngineStore(out var hasKey) is not { } r) return (0, 0, 0, null);
            if (!hasKey) return (0, 0, 0, "The engine's password key couldn't be read.");
            var (added, updated) = vault.Merge(r.Logins.Select(l => (l.Url, l.Username, l.Password, l.Note)), keepExisting: true);
            AppServices.Settings.Update(s => s.EdgePasswordsImported = true);
            StateChanged?.Invoke();
            return (added, updated, r.Unreadable, null);
        }
        catch (Exception e) when (IsStoreProblem(e)) { return (0, 0, 0, e.Message); }
    }

    /// <summary>
    /// The passwords still in the engine's store, next to the vault but not protected by the master password. Null while the
    /// vault is locked (there's nothing to compare them with) or if the store can't be read right now.
    /// </summary>
    public static async Task<EdgeLoginImport.OldCopies?> OldCopiesAsync()
    {
        if (Peek is not { } vault) return null;
        var logins = vault.Logins.ToList();
        try { return await Task.Run(() => ReadEngineStore(out _) is { } r ? EdgeLoginImport.Compare(r, logins) : new(0, 0, 0)); }
        catch (Exception e) when (IsStoreProblem(e)) { return null; }
    }

    /// <summary>
    /// Has the engine delete the passwords in its own store, if every one of them is in the vault (checked again now).
    /// Throws, saying why, if they weren't deleted.
    /// </summary>
    public static async Task DeleteOldCopiesAsync()
    {
        if (await OldCopiesAsync() is not { } copies) throw new InvalidOperationException("The old copies couldn't be checked, so nothing was deleted.");
        if (copies.Count == 0) return;
        if (!copies.CanDelete) throw new InvalidOperationException("Some of the old copies aren't in your vault, so nothing was deleted.");
        // A private window's profile is another one.
        if (WindowManager.Windows.Select(w => w.NormalProfile).FirstOrDefault(p => p is not null) is not { } profile)
            throw new InvalidOperationException("Open a normal window first.");
        await profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.PasswordAutosave);
        for (var i = 0; i < 10; i++) // the engine writes its file a moment later
        {
            if (await OldCopiesAsync() is { Count: 0 }) return;
            await Task.Delay(500);
        }
        throw new InvalidOperationException("The web engine didn't delete them. Restart Halcyon and try again.");
    }

    private static bool _offering;

    /// <summary>Asks, once ever, whether to delete the engine's old copies: some time after the vault opens, when nothing else is going on.</summary>
    private static async void OfferToDeleteOldCopies()
    {
        if (_offering || AppServices.Settings.Current.EngineCopiesAsked) return;
        _offering = true;
        try
        {
            if (await OldCopiesAsync() is not { CanDelete: true }) return;
            // Not in the middle of saving or filling, over another dialog, or in a private window.
            for (var i = 0; i < 300 && Peek is not null; i++)
            {
                await Task.Delay(2000);
                if (Application.Current.Windows.OfType<AeroDialog>().Any()) continue;
                if (WindowManager.Windows.FirstOrDefault(w => w is { IsActive: true, IsPrivate: false, IsEnabled: true }) is not { } owner) continue;
                if (await OldCopiesAsync() is not { CanDelete: true } copies) return; // again: that was a while ago
                var one = copies.Count == 1;
                var yes = AeroDialog.Show(owner, new AeroDialogOptions
                {
                    Heading = "Delete old password copies?",
                    Icon = "IconKey",
                    Message = $"{Count(copies.Count, "password")} that Halcyon brought into your vault {(one ? "is" : "are")} also still in the web engine's old store. " +
                              $"Your master password doesn't protect {(one ? "that copy" : "those copies")}.\n\n" +
                              $"{(one ? "It is" : "All of them are")} in your vault. Deleting the old {(one ? "copy" : "copies")} can't be undone, so be sure you know your master password.",
                    OkText = one ? "Delete old copy" : "Delete old copies",
                    CancelText = "Keep",
                }).Ok;
                AppServices.Settings.Update(s => s.EngineCopiesAsked = true);
                if (yes)
                {
                    try { await DeleteOldCopiesAsync(); }
                    catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException)
                    {
                        AeroDialog.Show(owner, new AeroDialogOptions { Heading = "The old copies weren't deleted", Icon = "IconKey", Message = e.Message, CancelText = null });
                    }
                }
                StateChanged?.Invoke(); // the Passwords page shows whether there are any
                return;
            }
        }
        finally { _offering = false; }
    }

    // ---- Pages ----------------------------------------------------------------------------------

    /// <summary>
    /// Runs in every web page (top frame only): reports login forms, and the username and password when one is submitted.
    /// It shares the page's world, so whatever it sends is treated as the page's word, for the page's own origin only.
    /// </summary>
    public const string PageScript = """
        (() => {
          if (!/^https?:$/.test(location.protocol) || window.top !== window) return;
          if (window.__halcyonVault) return;
          Object.defineProperty(window, '__halcyonVault', { value: true });
          const send = (m) => { try { window.chrome.webview.postMessage(Object.assign({ halcyon: 'vault' }, m)); } catch {} };
          const vis = (el) => el.getClientRects().length > 0;
          const textish = (i) => /^(text|email|tel|)$/i.test(i.getAttribute('type') || '');
          const passwords = (root) => [...(root || document).querySelectorAll('input[type=password]')].filter(vis);

          let seen = false, timer = 0;
          const scan = () => {
            if (seen) return;
            const pws = passwords();
            if (!pws.length) return;
            seen = true;
            send({ type: 'form', newPassword: pws.some((p) => p.autocomplete === 'new-password') || pws.length >= 2 });
          };
          const userBefore = (pw) => {
            const scope = pw.form ? [...pw.form.elements] : [...document.querySelectorAll('input')];
            const c = scope.filter((i) => i.tagName === 'INPUT' && vis(i) && textish(i) && i.value &&
              (i.compareDocumentPosition(pw) & Node.DOCUMENT_POSITION_FOLLOWING));
            return c.length ? c[c.length - 1].value : '';
          };

          let last = '';
          const capture = (root) => {
            const scope = root && root.querySelectorAll ? root : document;
            const pws = passwords(scope).filter((p) => p.value);
            if (!pws.length) {
              // A username-only step: the password comes on the next page.
              const u = [...scope.querySelectorAll('input')].find((i) => vis(i) && textish(i) && i.value &&
                /user|mail|login|account|identifier/i.test(`${i.autocomplete} ${i.type} ${i.name} ${i.id}`));
              if (u) send({ type: 'username', username: u.value.slice(0, 500) });
              return;
            }
            const pw = pws[pws.length - 1]; // on change-password forms, the new one is last
            const user = userBefore(pws[0]);
            const key = `${user}\u0000${pw.value}`;
            if (key === last) return;
            last = key;
            send({ type: 'submit', username: user.slice(0, 500), password: pw.value.slice(0, 1000) });
          };

          addEventListener('submit', (e) => capture(e.target), true);
          addEventListener('click', (e) => {
            const b = e.target instanceof Element && e.target.closest('button, input[type=submit], input[type=button], [role=button]');
            if (!b) return;
            const submitLike = b.matches('button[type=submit], button:not([type]), input[type=submit]') ||
              /log ?in|sign ?in|next|continue|submit|enter/i.test(b.textContent || b.value || '');
            if (submitLike) capture(b.form || b.closest('form'));
          }, true);
          addEventListener('keydown', (e) => {
            if (e.key === 'Enter' && e.target instanceof HTMLInputElement) capture(e.target.form);
          }, true);

          const start = () => {
            scan();
            new MutationObserver(() => { if (!seen) { clearTimeout(timer); timer = setTimeout(scan, 250); } })
              .observe(document.documentElement, { childList: true, subtree: true });
          };
          if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start, { once: true });
          else start();
        })();
        """;

    public static void OnPageMessage(BrowserTab tab, CoreWebView2WebMessageReceivedEventArgs e)
    {
        // The site is where the message came from, never what it says.
        if (Vault.OriginOf(e.Source) is not { } origin) return;
        JsonObject? m;
        try { m = JsonNode.Parse(e.WebMessageAsJson) as JsonObject; }
        catch (JsonException) { return; }
        if (m is null || Str(m, "halcyon") != "vault") return;

        switch (Str(m, "type"))
        {
            case "form":
                tab.HasLoginForm = true;
                // Sign-up and change-password forms get the strong-password offer instead of a login filled in by itself.
                if (m["newPassword"] is JsonValue nv && nv.TryGetValue<bool>(out var isNew) && isNew) tab.HasNewPasswordField = true;
                else _ = TryAutoFillAsync(tab);
                break;
            case "username":
                tab.LastUsername = (origin, Cap(Str(m, "username"), 500));
                break;
            case "submit":
                Offer(tab, origin, Cap(Str(m, "username"), 500), Cap(Str(m, "password"), 1000));
                break;
        }
    }

    private static string Str(JsonObject m, string key) => m[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    private static string Cap(string s, int max) => s.Length > max ? s[..max] : s;

    private static void Offer(BrowserTab tab, string origin, string username, string password)
    {
        if (tab.IsPrivate || password.Length == 0 || SessionNever.Contains(origin)) return;
        if (username.Length == 0 && tab.LastUsername is { } last && last.Origin == origin) username = last.User;

        var isUpdate = false;
        if (Peek is { } v)
        {
            if (v.IsNeverSave(origin)) return;
            var saved = v.Get(origin, username);
            if (saved is not null && saved.Password == password) { MarkUsed(saved.Id); return; }
            isUpdate = saved is not null;
        }
        if (tab.PendingLogin is { } p && p.Origin == origin && p.Username == username && p.Password == password) return;
        // Signing up sends the password Halcyon made, now with the username.
        var generated = tab.PendingLogin is { Generated: true } made && made.Origin == origin && made.Password == password;
        tab.PendingLogin = new LoginOffer(origin, username, password, isUpdate, generated);
        // While locked, just light up the key button rather than pop up at every sign-in.
        LoginOffered?.Invoke(tab, _vault is not null || !Exists);
    }

    /// <summary>Saves the pending login (unlocking or creating the vault first if needed).</summary>
    public static bool SaveOffer(BrowserTab tab, string username, Window? owner)
    {
        if (tab.PendingLogin is not { } offer || !EnsureUnlocked(owner) || _vault is not { } v) return false;
        try { v.Upsert(offer.Origin, username, offer.Password); }
        catch (Exception e) when (IsFileProblem(e)) { ShowProblem(owner, e); return false; } // the offer stays
        tab.PendingLogin = null;
        StateChanged?.Invoke();
        return true;
    }

    public static void NeverForOffer(BrowserTab tab, Window? owner)
    {
        if (tab.PendingLogin is not { } offer) return;
        if (!Exists) SessionNever.Add(offer.Origin);
        else if (EnsureUnlocked(owner))
        {
            try { _vault!.SetNeverSave(offer.Origin, true); }
            catch (Exception e) when (IsFileProblem(e)) { ShowProblem(owner, e); return; }
        }
        else return;
        tab.PendingLogin = null;
    }

    // ---- Filling --------------------------------------------------------------------------------

    /// <summary>
    /// The world Halcyon's fill scripts run in: they see the page's fields, but have their own copies of every built-in
    /// function, so nothing the page replaced can change what they do or see what they were given.
    /// </summary>
    private const string FillWorld = "HalcyonFill";

    /// <summary>
    /// Starts every fill script. It ends the script unless this really is a page of <c>origin</c>: the tab may have moved on
    /// since the host looked. location.origin can't be replaced by a page, and === calls nothing, so this holds in any world.
    /// window.origin differs from it on pages the browser treats as untrusted (Content-Security-Policy: sandbox).
    /// </summary>
    private const string OnlyOnOrigin = "if (location.origin !== origin || window.origin !== origin) return 0;";

    /// <summary>
    /// Finds the login fields: { u, pw }. Strict is for filling by itself: only fields a person can see, and only in forms that
    /// send to this same site. (Members of forms and of the document are read through the prototype: a field named "elements"
    /// or "parentElement", or a form named "baseURI", would hide them.)
    /// </summary>
    private const string PickScript = """
        const own = (proto, name, el) => Object.getOwnPropertyDescriptor(proto, name).get.call(el);
        const all = (selector) => [...Document.prototype.querySelectorAll.call(document, selector)];
        const vis = (el) => el.getClientRects().length > 0;
        const seen = (el) => {
          const r = el.getBoundingClientRect();
          if (r.width < 8 || r.height < 8 || r.right <= 0 || r.left >= innerWidth || r.bottom + scrollY <= 0) return false;
          if (getComputedStyle(el).visibility !== 'visible') return false;
          let opacity = 1;
          for (let e = el; e; e = own(Node.prototype, 'parentElement', e)) {
            const style = getComputedStyle(e);
            opacity *= Number(style.opacity);
            for (const [, part] of style.filter.matchAll(/opacity\(([\d.]+)\)/g)) opacity *= Number(part);
          }
          return opacity >= 0.5;
        };
        const bare = (host) => host.replace(/^www\./, '');
        const attr = (el, name) => Element.prototype.getAttribute.call(el, name);
        const elementsOf = (form) => [...own(HTMLFormElement.prototype, 'elements', form)];
        // A form's "elements" leaves its image buttons out.
        const senders = (form) => [...elementsOf(form), ...all('input[type=image]').filter((i) => i.form === form)];
        const goesElsewhere = (form) => [attr(form, 'action'), ...senders(form).map((e) => attr(e, 'formaction'))].some((a) => {
          if (!a) return false;
          let to;
          try { to = new URL(a, own(Node.prototype, 'baseURI', document)); } catch { return true; }
          if (!/^https?:$/.test(to.protocol)) return false;
          return bare(to.host) !== bare(location.host) || location.protocol === 'https:' && to.protocol === 'http:';
        });
        const textish = (i) => /^(text|email|tel|)$/i.test(attr(i, 'type') || '');
        const usable = (strict) => all('input').filter((i) => vis(i) && !i.disabled && !i.readOnly
          && (!strict || seen(i) && !(i.form && goesElsewhere(i.form))));
        const pick = (strict) => {
          const inputs = usable(strict);
          const pws = inputs.filter((i) => i.type === 'password');
          // A login goes into the current-password field, never into a new-password one (unless you chose to fill it there).
          const pw = pws.find((p) => p.autocomplete !== 'new-password') || (strict ? null : pws[0]) || null;
          let u = null;
          if (pw) {
            const scope = pw.form ? elementsOf(pw.form).filter((e) => inputs.includes(e)) : inputs;
            const before = scope.filter((i) => textish(i) && (i.compareDocumentPosition(pw) & Node.DOCUMENT_POSITION_FOLLOWING));
            u = before[before.length - 1] || null;
          } else {
            u = inputs.find((i) => textish(i) && /user|mail|login|account|identifier/i.test(`${i.autocomplete} ${i.type} ${i.name} ${i.id}`)) || null;
          }
          return { u, pw };
        };
        """;

    /// <summary>
    /// Fills a login by itself, once the user clicks or tabs into a login field of the page. Until then the page gets nothing,
    /// so a script that got into a page can't collect the password just because the page was opened. It can still disguise a field
    /// and wait for a click on it (say, under a picture that lets clicks through): no check here can rule that out.
    /// </summary>
    private static async Task TryAutoFillAsync(BrowserTab tab)
    {
        if (tab.AutoFillDone || tab.IsPrivate || !AppServices.Settings.Current.VaultAutoFill || tab.Core is not { } core) return;
        if (Vault.OriginOf(core.Source) is not { } origin) return;
        if (!HttpsOnly.IsProven(origin)) return; // plain http: only from the key button
        tab.AutoFillDone = true; // one of these per page, however many forms it reports

        // isTrusted: a real click or key, not one the page made up. It ends with the page (then the answer isn't 1).
        var wait = $$"""
            ((origin) => {
              {{OnlyOnOrigin}}
              {{PickScript}}
              return new Promise((done) => {
                // Tab counts if it was also pressed here: letting go of Ctrl+Tab, coming from another tab, isn't tabbing into a field.
                let tab = false;
                const press = (e) => { if (e.isTrusted) tab = e.key === 'Tab' && !e.ctrlKey && !e.altKey && !e.metaKey; };
                // Clicking a label clicks its field too, and a page can stretch a label over everything: the click has to be in the field's box.
                const inside = (e) => {
                  const r = e.target.getBoundingClientRect();
                  return e.clientX >= r.left && e.clientX <= r.right && e.clientY >= r.top && e.clientY <= r.bottom;
                };
                const check = (e) => {
                  if (!e.isTrusted || e.type === 'keyup' && !(e.key === 'Tab' && tab)) return;
                  const { u, pw } = pick(true);
                  if (e.target !== u && e.target !== pw || e.type === 'click' && !inside(e)) return;
                  removeEventListener('keydown', press, true);
                  removeEventListener('click', check, true);
                  removeEventListener('keyup', check, true);
                  done(1);
                };
                addEventListener('keydown', press, true);
                addEventListener('click', check, true);
                addEventListener('keyup', check, true);
              });
            })({{J(origin)}})
            """;
        var userDone = false;
        while (await RunIsolatedAsync(core, wait) == 1)
        {
            if (!tab.IsSelected || !AppServices.Settings.Current.VaultAutoFill) continue;
            // Looked up only now: the vault may have been locked or unlocked, or the login changed, since the page loaded.
            if (Peek?.Find(origin) is not [var only]) continue;
            var filled = await RunFillAsync(core, origin, userDone ? "" : only.Username, only.Password, bySelf: true, generated: false, savedUser: only.Username);
            if (filled > 0) { Touch(); MarkUsed(only.Id); }
            if ((filled & FilledPassword) != 0) return;
            if ((filled & FilledUser) != 0) userDone = true; // the password step may still follow on this same page
        }
    }

    private const int FilledUser = 1, FilledPassword = 2;

    /// <summary>Fills a login the user picked into the page, if the page is that login's site.</summary>
    public static async Task<bool> FillAsync(BrowserTab tab, Login login)
    {
        if (tab.Core is not { } core || Vault.OriginOf(core.Source) is not { } origin || !Vault.Matches(login.Origin, origin)) return false;
        var filled = await RunFillAsync(core, origin, login.Username, login.Password, bySelf: false, generated: false, savedUser: login.Username) > 0;
        if (filled) { Touch(); MarkUsed(login.Id); }
        return filled;
    }

    /// <summary>Puts a new, generated password into the page's new-password fields (saved when the form is sent).</summary>
    public static async Task<bool> FillGeneratedAsync(BrowserTab tab, string password) =>
        tab.Core is { } core && Vault.OriginOf(core.Source) is { } origin
        && await RunFillAsync(core, origin, "", password, bySelf: false, generated: true, savedUser: "") > 0;

    private static string J(object v) => JsonSerializer.Serialize(v);

    /// <summary>
    /// <paramref name="bySelf"/>: strict about which fields (see <see cref="PickScript"/>), never overwrites what's typed, and
    /// leaves the page alone if another username is typed there already.
    /// </summary>
    private static Task<int> RunFillAsync(CoreWebView2 core, string origin, string user, string pass, bool bySelf, bool generated, string savedUser) =>
        RunIsolatedAsync(core, $$"""
            ((origin, user, pass, bySelf, generated, savedUser) => {
              {{OnlyOnOrigin}}
              {{PickScript}}
              const set = (el, v) => {
                if (bySelf && el.value) return false;
                if (!bySelf) el.focus();
                Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(el, v);
                el.dispatchEvent(new Event('input', { bubbles: true }));
                el.dispatchEvent(new Event('change', { bubbles: true }));
                return true;
              };
              if (generated) {
                const pws = usable(false).filter((i) => i.type === 'password');
                const fresh = pws.filter((p) => p.autocomplete === 'new-password');
                let filled = 0;
                for (const p of fresh.length ? fresh : pws.filter((p) => !p.value)) if (set(p, pass)) filled++;
                return filled;
              }
              const { u, pw } = pick(bySelf);
              if (bySelf && u && u.value && u.value !== savedUser) return 0;
              let filled = 0;
              if (u && user && set(u, user)) filled |= {{FilledUser}};
              if (pw && pass && set(pw, pass)) filled |= {{FilledPassword}};
              return filled;
            })({{J(origin)}}, {{J(user)}}, {{J(pass)}}, {{J(bySelf)}}, {{J(generated)}}, {{J(savedUser)}})
            """);

    /// <summary>
    /// Runs a script in <see cref="FillWorld"/> of the tab's page and returns the number it gives (waiting for it, if that's a
    /// promise). 0 if anything goes wrong or the page is left meanwhile: it's never run in the page's own world instead.
    /// </summary>
    private static async Task<int> RunIsolatedAsync(CoreWebView2 core, string script)
    {
        try
        {
            using var tree = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.getFrameTree", "{}"));
            var frame = tree.RootElement.GetProperty("frameTree").GetProperty("frame").GetProperty("id").GetString();
            using var world = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.createIsolatedWorld",
                JsonSerializer.Serialize(new { frameId = frame, worldName = FillWorld })));
            var context = world.RootElement.GetProperty("executionContextId").GetInt32();
            using var answer = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                JsonSerializer.Serialize(new { expression = script, contextId = context, awaitPromise = true, returnByValue = true })));
            return answer.RootElement.TryGetProperty("result", out var r) && r.TryGetProperty("value", out var v)
                   && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException
                                      or JsonException or KeyNotFoundException) { return 0; }
    }

    // ---- Clipboard ------------------------------------------------------------------------------

    private static DispatcherTimer? _clipTimer;
    /// <summary>The secret Halcyon put on the clipboard and hasn't cleared yet.</summary>
    private static string? _copied;

    /// <summary>
    /// Copies a secret, and clears the clipboard 30 seconds later (or when Halcyon closes) if it still holds it. It's marked so
    /// that Windows keeps it out of the clipboard history (Win+V) and off your other devices.
    /// </summary>
    public static void CopySecret(string text)
    {
        var data = new DataObject();
        data.SetText(text);
        // The names and values Windows documents: any data for the first, a DWORD of 0 ("no") for the others.
        data.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]));
        data.SetData("CanIncludeInClipboardHistory", new MemoryStream(new byte[4]));
        data.SetData("CanUploadToCloudClipboard", new MemoryStream(new byte[4]));
        try { Clipboard.SetDataObject(data, copy: true); }
        catch (System.Runtime.InteropServices.COMException) { return; }
        _copied = text;
        _clipTimer?.Stop();
        _clipTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _clipTimer.Tick += (_, _) => ClearCopied();
        _clipTimer.Start();
    }

    /// <summary>Clears the clipboard if it still holds the secret copied last.</summary>
    public static void ClearCopied()
    {
        _clipTimer?.Stop();
        if (_copied is not { } text) return;
        _copied = null;
        try { if (Clipboard.ContainsText() && Clipboard.GetText() == text) Clipboard.Clear(); }
        catch (System.Runtime.InteropServices.COMException) { }
    }
}
