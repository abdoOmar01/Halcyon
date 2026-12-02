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
internal sealed record LoginOffer(string Origin, string Username, string Password, bool IsUpdate)
{
    public DateTime At { get; } = DateTime.UtcNow;
    public string Host => Uri.TryCreate(Origin, UriKind.Absolute, out var u) ? u.Host : Origin;
}

/// <summary>
/// The password vault while Halcyon runs: unlocking (master password), noticing logins on pages, offering to save them,
/// and filling them back in. Pages can only ever hand logins in, for their own origin; nothing secret is ever sent to a page
/// by message. Filling writes into the page's fields, and only after checking the page is the login's site.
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

    public static void NotifyChanged() => StateChanged?.Invoke();

    // ---- Locking ----------------------------------------------------------------------------

    /// <summary>Unlocks with the master password. The key derivation is deliberately slow, so it runs off the UI thread.</summary>
    public static async Task<bool> UnlockAsync(string password)
    {
        if (_vault is not null) return true;
        var path = FilePath;
        var vault = await Task.Run(() => Vault.Unlock(path, password));
        if (vault is null) return false;
        Opened(vault);
        return true;
    }

    /// <summary>Is this the master password? (Asked again before exporting.)</summary>
    public static Task<bool> CheckPasswordAsync(string password)
    {
        var path = FilePath;
        return Task.Run(() => Vault.Unlock(path, password) is { } v && Forget(v));
        static bool Forget(Vault v) { v.Lock(); return true; }
    }

    /// <summary>Creates the vault, then brings over what the engine saved before (once).</summary>
    public static async Task<(int Added, int Unreadable)> CreateAsync(string password)
    {
        var path = FilePath;
        var vault = await Task.Run(() => Vault.Create(path, password));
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

    public static void Lock()
    {
        if (_vault is null) return;
        _vault.Lock();
        _vault = null;
        StateChanged?.Invoke();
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
    }

    private static void Touch() => _lastUse = DateTime.UtcNow;

    // ---- Asking the user ------------------------------------------------------------------------

    /// <summary>Unlocks (or, the first time, creates) the vault by asking in a glass dialog. False if the user backs out.</summary>
    public static bool EnsureUnlocked(Window? owner)
    {
        if (_vault is not null) { Touch(); return true; }
        return Exists ? AskToUnlock(owner) : AskToCreate(owner);
    }

    private static bool AskToUnlock(Window? owner)
    {
        var path = FilePath;
        Vault? opened = null;
        var r = AeroDialog.Show(owner, new AeroDialogOptions
        {
            Heading = "Unlock your passwords",
            Message = "Enter your Halcyon master password.",
            Icon = "IconKey",
            OkText = "Unlock",
            PasswordOnly = "Master password",
            Validate = res => (opened = Vault.Unlock(path, res.Password)) is null ? "That isn't the master password." : null,
        });
        if (!r.Ok || opened is null) return false;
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
        Opened(Vault.Create(FilePath, r.Password));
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

    private static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";

    // ---- The engine's old password store --------------------------------------------------------

    /// <summary>
    /// Copies the logins the engine (WebView2) saved in Halcyon's profile into the vault. Only Halcyon's own profile is read.
    /// </summary>
    public static (int Added, int Updated, int Unreadable, string? Error) ImportFromEngine()
    {
        if (_vault is not { } vault) return (0, 0, 0, "The vault is locked.");
        var root = Path.Combine(AppPaths.WebData, "EBWebView");
        var localState = Path.Combine(root, "Local State");
        var loginData = Path.Combine(root, "Default", "Login Data");
        try
        {
            if (!File.Exists(localState) || !File.Exists(loginData)) return (0, 0, 0, null);
            string json;
            using (var f = new FileStream(localState, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(f))
                json = reader.ReadToEnd();
            var key = EdgeLoginImport.KeyFromLocalState(json, b => ProtectedData.Unprotect(b, null, DataProtectionScope.CurrentUser));
            if (key is null) return (0, 0, 0, "The engine's password key couldn't be read.");
            var r = EdgeLoginImport.Read(loginData, key);
            CryptographicOperations.ZeroMemory(key);
            var (added, updated) = vault.Merge(r.Logins.Select(l => (l.Url, l.Username, l.Password, l.Note)));
            AppServices.Settings.Update(s => s.EdgePasswordsImported = true);
            StateChanged?.Invoke();
            return (added, updated, r.Unreadable, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or Microsoft.Data.Sqlite.SqliteException)
        {
            return (0, 0, 0, e.Message);
        }
    }

    // ---- Pages ----------------------------------------------------------------------------------

    /// <summary>
    /// Runs in every web page (top frame only): reports login forms, and the username and password when one is submitted.
    /// It shares the page's world, so whatever it sends is treated as the page's word, for the page's own origin only.
    /// </summary>
    public const string PageScript = """
        (() => {
          if (!/^https?:$/.test(location.protocol) || location.hostname === 'halcyon.local' || window.top !== window) return;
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
        if (Current is { } v)
        {
            if (v.IsNeverSave(origin)) return;
            var saved = v.Get(origin, username);
            if (saved is not null && saved.Password == password) { v.MarkUsed(saved.Id); return; }
            isUpdate = saved is not null;
        }
        if (tab.PendingLogin is { } p && p.Origin == origin && p.Username == username && p.Password == password) return;
        tab.PendingLogin = new LoginOffer(origin, username, password, isUpdate);
        // While locked, just light up the key button rather than pop up at every sign-in.
        LoginOffered?.Invoke(tab, _vault is not null || !Exists);
    }

    /// <summary>Saves the pending login (unlocking or creating the vault first if needed).</summary>
    public static bool SaveOffer(BrowserTab tab, string username, Window? owner)
    {
        if (tab.PendingLogin is not { } offer || !EnsureUnlocked(owner) || _vault is not { } v) return false;
        v.Upsert(offer.Origin, username, offer.Password);
        tab.PendingLogin = null;
        StateChanged?.Invoke();
        return true;
    }

    public static void NeverForOffer(BrowserTab tab, Window? owner)
    {
        if (tab.PendingLogin is not { } offer) return;
        if (!Exists) SessionNever.Add(offer.Origin);
        else if (EnsureUnlocked(owner)) _vault!.SetNeverSave(offer.Origin, true);
        else return;
        tab.PendingLogin = null;
    }

    private static async Task TryAutoFillAsync(BrowserTab tab)
    {
        if (tab.AutoFillDone || tab.IsPrivate || !AppServices.Settings.Current.VaultAutoFill || tab.Core is not { } core) return;
        if (Current?.Find(core.Source) is not [var only]) return;
        tab.AutoFillDone = true;
        await FillAsync(tab, only, onlyEmpty: true);
    }

    /// <summary>Fills a login into the page, if the page is that login's site. <paramref name="onlyEmpty"/>: never overwrite what's typed.</summary>
    public static async Task<bool> FillAsync(BrowserTab tab, Login login, bool onlyEmpty = false)
    {
        if (tab.Core is not { } core || Vault.OriginOf(core.Source) is not { } origin || !Vault.Matches(login.Origin, origin)) return false;
        var filled = await RunFillAsync(core, origin, login.Username, login.Password, onlyEmpty, generated: false);
        if (filled) Current?.MarkUsed(login.Id);
        return filled;
    }

    /// <summary>Puts a new, generated password into the page's new-password fields (saved when the form is sent).</summary>
    public static async Task<bool> FillGeneratedAsync(BrowserTab tab, string password) =>
        tab.Core is { } core && Vault.OriginOf(core.Source) is { } origin
        && await RunFillAsync(core, origin, "", password, onlyEmpty: false, generated: true);

    private static async Task<bool> RunFillAsync(CoreWebView2 core, string origin, string user, string pass, bool onlyEmpty, bool generated)
    {
        static string J(object v) => JsonSerializer.Serialize(v);
        // The origin is checked again inside the page: the tab may have moved on since the host looked.
        var script = $$"""
            ((origin, user, pass, onlyEmpty, generated) => {
              if (location.origin.toLowerCase() !== origin) return 0;
              const vis = (el) => el.getClientRects().length > 0;
              const inputs = [...document.querySelectorAll('input')].filter((i) => vis(i) && !i.disabled && !i.readOnly);
              const pws = inputs.filter((i) => i.type === 'password');
              const textish = (i) => /^(text|email|tel|)$/i.test(i.getAttribute('type') || '');
              const set = (el, v) => {
                if (onlyEmpty && el.value) return false;
                if (!onlyEmpty) el.focus();
                Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(el, v);
                el.dispatchEvent(new Event('input', { bubbles: true }));
                el.dispatchEvent(new Event('change', { bubbles: true }));
                return true;
              };
              let filled = 0;
              if (generated) {
                const fresh = pws.filter((p) => p.autocomplete === 'new-password');
                for (const p of fresh.length ? fresh : pws.filter((p) => !p.value)) if (set(p, pass)) filled++;
                return filled;
              }
              // A login goes into the current-password field, never into a new-password one.
              const pw = pws.find((p) => p.autocomplete !== 'new-password') || (onlyEmpty ? null : pws[0]);
              let u = null;
              if (pw) {
                const scope = pw.form ? [...pw.form.elements].filter((e) => inputs.includes(e)) : inputs;
                const before = scope.filter((i) => textish(i) && (i.compareDocumentPosition(pw) & Node.DOCUMENT_POSITION_FOLLOWING));
                u = before[before.length - 1] || null;
              } else {
                u = inputs.find((i) => textish(i) && /user|mail|login|account|identifier/i.test(`${i.autocomplete} ${i.type} ${i.name} ${i.id}`)) || null;
              }
              if (u && user && set(u, user)) filled++;
              if (pw && pass && set(pw, pass)) filled++;
              return filled;
            })({{J(origin)}}, {{J(user)}}, {{J(pass)}}, {{J(onlyEmpty)}}, {{J(generated)}})
            """;
        try
        {
            var result = await core.ExecuteScriptAsync(script);
            return int.TryParse(result, out var n) && n > 0;
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { return false; }
    }

    // ---- Clipboard ------------------------------------------------------------------------------

    private static DispatcherTimer? _clipTimer;

    /// <summary>Copies a secret, and clears the clipboard 30 seconds later if it still holds it.</summary>
    public static void CopySecret(string text)
    {
        try { Clipboard.SetText(text); }
        catch (System.Runtime.InteropServices.COMException) { return; }
        _clipTimer?.Stop();
        _clipTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _clipTimer.Tick += (_, _) =>
        {
            _clipTimer?.Stop();
            try { if (Clipboard.ContainsText() && Clipboard.GetText() == text) Clipboard.Clear(); }
            catch (System.Runtime.InteropServices.COMException) { }
        };
        _clipTimer.Start();
    }
}
