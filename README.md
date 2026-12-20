# Halcyon

*Formerly called Surf, renamed because suckless already makes a browser by that name. Existing Surf data is moved over on first launch, and `surf://` addresses still work.*

A small, fast web browser for Windows with a **Frutiger Aero** look: glossy glass, sky and aqua gradients, soft glows and bubbles.

- **Engine:** Microsoft Edge WebView2 (Chromium). It's already part of Windows 11, so Halcyon itself is about 5 MB.
- **UI:** WPF on .NET 10, with a custom glass title bar (DWM Acrylic) and tabs in the title bar.
- **Themes:** Sky, Aqua, Amethyst and Night, switchable live.

## Download

Get the latest version from [**Releases**](../../releases/latest). There are two zips; both hold the same browser:

| File | Use it if |
|---|---|
| **`Halcyon-x.y.z-win-x64.zip`** (~60 MB) | You're not sure. Runs on any 64-bit Windows 10/11 with nothing else to install. |
| `Halcyon-x.y.z-win-x64-small.zip` (~2 MB) | You already have the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). |

Unzip it anywhere (for example `%LOCALAPPDATA%\Programs\Halcyon`) and run `Halcyon.exe`. Keep the `Pages` and `Filters` folders next to the exe.

- The page engine, Microsoft Edge WebView2, is already part of Windows 11. On Windows 10, get the [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) if Halcyon says it's missing.
- The builds aren't code-signed yet, so Windows SmartScreen may say "Windows protected your PC". Choose **More info → Run anyway**.
- Your data (settings, history, bookmarks, the password vault) lives in `%LOCALAPPDATA%\Halcyon`, not next to the exe. To update, close Halcyon and replace the folder with the new one.

## Features

- Tabs in the title bar that shrink to fit, middle-click to close, Ctrl+Tab / Ctrl+1…9, reopen closed tab, popups open as real tabs (so `window.opener` / OAuth flows work)
- Drag to reorder: tabs along the strip, or cards in the Tab Overview; the others slide aside as you go (`Controls/TabDragReorder.cs`)
- Pinned tabs (right-click → Pin tab): kept first, shown as small icon-only tabs (with a pin badge in the Tab Overview), and remembered across restarts
- Two tab layouts (Settings → Tab layout):
  - **Classic:** tab strip in the title bar.
  - **Compact:** a single top bar. The Halcyon orb (or Ctrl+Shift+A) opens the **Tab Overview**: every tab as a glass card with a page snapshot. Clicking a card zooms it to fill the window.
- Omnibox: tells URLs from searches, suggests from history and bookmarks, Ctrl+Enter for `www.….com`, Alt+Enter for a new tab
- Search suggestions from your search engine (Google, Bing, DuckDuckGo or Brave; Startpage has none) in the address bar and the New Tab search box. What you type is sent to the engine, so there's a switch for it in Settings.
- On the New Tab page the toolbar's address box steps aside: the page's own search box takes over (Ctrl+L focuses it), and the empty bar still drags the window.
- Icons on every menu item: the main menu, tab and bookmark menus, the text-box menus, and the page right-click menu (`WebUi.IconFor` maps the engine's item names; set `HALCYON_MENU_LOG` to a file path to list them)
- Sound effects, soft and short (peak about −18 dBFS), synthesized in code (`Halcyon.Core/SoundSynth.cs`) rather than shipped as files: a pop for each bubble on the New Tab page (Web Audio in the page, pitched by bubble size), a chime when a download finishes, a swish as the Tab Overview opens and closes, and a tick when you close a tab (not when a page closes itself). Off switch in Settings → Look & feel. Set `HALCYON_SOUND_LOG` to a file path to log each one played.
- Bookmarks with a bookmarks bar (Ctrl+D), history page (Ctrl+H), both stored in SQLite
  - **Folders**: a folder on the bar drops down a glass menu of what's in it, with subfolders as submenus and "Open all in new tabs". The Bookmarks page (Ctrl+Shift+O) opens folders with a path to step back through, makes new ones, renames, edits addresses, and moves things with drag and drop or a "Move to…" list. Its search covers every folder.
- **Your data** (Settings → Your data, or `halcyon://settings#data`):
  - **Bring over from another browser**: Chrome, Edge, Brave, Vivaldi, Opera (and GX), Chromium, Firefox, LibreWolf, Waterfox and Floorp profiles are found on their own. Bookmarks land in an "Imported from …" folder with their folders kept, and the last 20,000 pages of history are added without duplicates. The other browser's files are only read; its databases are copied first, since it may have them open. Passwords come over as a CSV through the Passwords page.
  - **Bookmarks files**: imports and exports the bookmarks.html format every browser uses. Bookmarklets (`javascript:`) and other non-web links in an imported file are left out.
  - **Exports**: history as a spreadsheet (page titles that look like formulas are made safe), settings as JSON.
  - **Back up everything** into one `.halcyon-backup` file: bookmarks, history, downloads list, settings, open tabs and the password vault (still locked with its master password). Cookies and sign-ins aren't included. **Restore** shows what the backup will replace, then restarts Halcyon into it, keeping the replaced files in a `before-restore` folder. Only the known files are ever taken from a backup.
  - The code: `Halcyon.Core/BookmarkHtml.cs`, `BrowserImport.cs`, `Backup.cs`, and `Services/YourData.cs` in the app.
- **Password vault**, Halcyon's own instead of the engine's hidden store:
  - One encrypted file (`vault.hcv`: AES-256-GCM, key from your master password via PBKDF2-SHA256, 600k rounds). Sites and usernames are encrypted too. There's no recovery: forget the master password and the vault is gone.
  - Signing in to a site offers to save or update the login from a **key button** in the address bar, with "Never for this site". Private windows never save.
  - With one login for a site it fills by itself (switchable); with several, the key button lists them. Logins fill only on their own site (same host, `www.` or not, and port; an http login may be used on https, never the reverse).
  - Sign-up and change-password forms get "Use a strong password" instead.
  - `halcyon://passwords` (☰ → Passwords): search, show, copy (the clipboard is cleared after 30 s), edit, delete, a generator, options, change master password.
  - **Import** CSV exports from Chrome, Edge, Brave, Firefox or Bitwarden. **Export** a CSV every password manager imports; it asks for the master password again and warns that the file isn't encrypted.
  - Passwords the engine saved before the vault existed are brought over when you create it (`Halcyon.Core/EdgeLoginImport.cs`).
  - Websites can only report their own login forms. Nothing secret is ever sent to a page, except filling the login's own site after you choose it (or by itself, when there's exactly one).
  - For testing, `HALCYON_VAULT_PATH` points the vault at another file.
- **Privacy & security** (Settings → Privacy & security):
  - **No AI.** The engine's AI features that can reach pages or menus are switched off by name: the built-in AI web APIs, on-device language models, "Help me write"/rewrite, and Copilot entries in menus, the PDF viewer and DevTools (`Halcyon.Core/EngineFlags.cs`; each name was checked against the installed runtime).
  - **HTTPS-only mode** (on by default). An `http://` address loads over HTTPS instead. If the secure version fails or doesn't answer within 10 s, an Aero warning takes the page's place. It's served locally, so nothing goes over plain HTTP until you choose "Continue to the insecure site", which makes an exception for that site and its subdomains. The page's link carries a per-tab secret, so no website can press it for you. Addresses on your own network (localhost, private IPs, `.local`, single-word names) are left alone. The rules are in `Halcyon.Core/HttpsOnly.cs`, the tab side in `Browser/BrowserTab.Https.cs`.
  - **Microsoft Defender SmartScreen** (on, switchable): phishing and malware warnings, shown on the engine's own red warning page. Without it, the engine holds every program download for a "Keep" click in Edge's download bubble, so with SmartScreen off that bubble is shown for programs.
  - Opening a downloaded program (`.exe`, `.msi`, `.bat`, scripts…) always asks first, with "Don't open" as the default.
  - Tracking prevention: Balanced or Strict.
  - Notification requests are turned down without asking unless you allow sites to ask.
  - Clear on exit: history, cookies and site data, cache, and the downloads list, when the last normal window closes. The vault is never cleared.
  - Settings → About lists Halcyon's promise and everything that goes over the network.
- Ad and tracker blocking: EasyList + EasyPrivacy, refreshed weekly, plus element hiding and a per-site on/off shield
- Downloads: Halcyon's own glass flyout and downloads page (Ctrl+J), with pause, resume, cancel, open and show-in-folder
  - Running downloads show their speed and time left ("4.9 MB of 8 MB · 476 KB/s · 7 s left"), smoothed so the numbers don't jump (`Halcyon.Core/DownloadSpeed.cs`).
- Settings page: theme, search engine, home page, session restore, tab sleeping, download folder, clear data
- Light on memory:
  - restored tabs load only when you open them
  - background tabs go to sleep after N minutes (`TrySuspendAsync`)
  - one shared browser process
- Quick to open tabs: each window keeps one spare engine view ready (started, page scripts in, nothing loaded), made when the window is idle. The next tab or popup takes it, so Halcyon's own pages open in about 0.3–0.5 s. It costs one small renderer process, about 20 MB per window.
- Back/forward history per tab survives restarts and Ctrl+Shift+T (WebView2 can't restore history, so Halcyon keeps its own copy: `Halcyon.Core/TabHistory.cs`, unit-tested). While Halcyon runs, Back/Forward use the browser's own history. After a restart, stepping past it loads the remembered page and trims the browser's list to match.
- Multiple windows (Ctrl+N). Every window is saved a couple of seconds after any change, so a crash or power cut loses almost nothing; windows reopen where they were, maximized or not.
- Private windows (Ctrl+Shift+N): a deep violet window with an in-memory profile. Nothing goes to history, the session, the favicon cache or the downloads list, and its cookies and site data vanish when the last private window closes.
- Single instance: launching `Halcyon.exe <url>` opens a tab in the window you used last
- Tab icons: site icons are remembered (`%LOCALAPPDATA%\Halcyon\Favicons`), so restored tabs show them before loading; Halcyon's own pages get glossy orb icons that follow the theme

## Aero on websites

Halcyon doesn't restyle websites' own designs, because overriding their CSS breaks pages. Instead it takes over everything the *browser* draws:

- **Glass popups:** alert/confirm/prompt, "leave this page?", HTTP sign-in, and permission prompts (camera, mic, location…) are Halcyon's own glass dialogs (`Controls/AeroDialog`). Remembered permissions are listed in Settings and can be reset there.
- **Right-click menu:** rebuilt as a glass WPF menu from the engine's items (`Browser/WebUi.cs`), with "Open link in new tab".
- **Find bar:** Ctrl+F / F3 opens a glass find bar, using the WebView2 Find API with Edge's own find UI suppressed.
- **Site info:** the padlock opens a glass flyout:
  - whether the connection is secure, with the certificate's subject, issuer, expiry and protocol (from Chromium's security state over CDP)
  - the site's ad-block switch and its cookie count
  - the permissions you've given or refused it, each with a reset
  - **Clear site data:** cookies, storage, cache and service workers for that site, then a reload
- **Link status:** hovering a link shows its address in a small glass pill at the bottom of the page instead of Edge's grey box. It moves to the other corner if the pointer is in the way.
- **Error pages:** "can't reach this site" pages are Aero (`Browser/ErrorPage.cs`). They're written into the failed document, so the address bar keeps the real URL and Back/Reload behave normally.
- **Aero touches:** glossy scrollbars, plus theme-coloured checkboxes, sliders and selection (`Services/WebAppearance.cs`). These sit in a CSS `@layer`, so any site that styles them itself keeps its own look. You can turn them off in Settings.
- **Dark mode follows the theme:** sites that support `prefers-color-scheme` render dark under Night and light otherwise, or follow Windows if you choose that.
- **Reader view (F9 or the book icon):** articles are extracted with Mozilla's Readability (Apache-2.0, `Pages/vendor`) and re-rendered fully in Aero at `halcyon://reader`. The article HTML is sanitized, then shown in a sandboxed iframe that can't run scripts, under a strict CSP.

## Build and run

Requires the .NET 10 SDK and the WebView2 Runtime (preinstalled on Windows 11).

```powershell
dotnet build
dotnet test                       # core logic: omnibox, filter engine, storage
dotnet run --project src/Halcyon.App
```

### Release builds

```powershell
# ~5 MB exe; needs the .NET 10 Desktop Runtime on the target machine
dotnet publish src/Halcyon.App -c Release -r win-x64 -p:SelfContained=false -o publish

# ~65 MB compressed single exe; no .NET install needed
dotnet publish src/Halcyon.App -c Release -r win-x64 -p:SelfContained=true -o publish
```

> Use `-p:SelfContained=…` and not `--self-contained false`: with this project the CLI flag still produced a self-contained build.

To publish a release, set `<Version>` in `src/Halcyon.App/Halcyon.App.csproj`, then push a matching tag (`git tag v0.2.0` and `git push origin v0.2.0`). `.github/workflows/release.yml` runs the tests, builds both zips and attaches them to a new GitHub Release.

User data lives in `%LOCALAPPDATA%\Halcyon`: `settings.json`, `session.json`, `halcyon.db`, the filter-list cache and the WebView2 profile.

## Layout

```
design/            tokens.json (palette, radii, gloss) + the app icon and the script that draws it
src/Halcyon.Core/     UI-free logic: Omnibox, FilterEngine, SQLite repos, Settings  (unit-tested)
src/Halcyon.App/
  Themes/          Aero.xaml (control templates, icons) + Sky/Aqua/Amethyst/Night palettes
  Browser/         BrowserTab (one WebView2 per tab), PageBridge (RPC for internal pages)
  Services/        AdBlocker, DownloadManager, ThemeManager, SingleInstance
  Interop/Dwm.cs   Acrylic backdrop, rounded corners, maximized-inset fix
  Pages/           halcyon://newtab, history, bookmarks, downloads, settings (HTML/CSS/JS)
  Filters/         starter.txt: a tiny built-in list used until EasyList downloads
tests/Halcyon.Core.Tests/
```

**Internal pages** are plain HTML on Halcyon's own `halcyon:` scheme, one origin per page as in Chrome: `halcyon://settings/` is `Pages/settings.html`, and shared files such as `aero.css` load from under it. Halcyon serves them itself (`BrowserTab.InternalFileResponse`, `Cache-Control: no-store`, confined to `Pages/`), so an update never leaves stale scripts in the HTTP cache, and writes the theme into each page as it goes out, so there's no flash of the wrong colours. Being a scheme of their own, not an https site, they get no SmartScreen lookups (those used to add about 2 s to every internal page), no ad-block styles, and no extensions. They talk to the host through `halcyon.call(type, args)` in `Pages/halcyon.js`, and only messages from `halcyon://` pages are accepted. Web pages can't navigate to them, frame them, or load their files. Addresses saved by Halcyon 0.1 (`https://halcyon.local/…`) are moved over on first start (`Halcyon.Core/InternalUrlMigration.cs`).

## Keyboard shortcuts

| Keys | Action |
|---|---|
| Ctrl+T / Ctrl+W / Ctrl+Shift+T | New tab / close tab / reopen closed tab |
| Ctrl+N / Ctrl+Shift+N | New window / new private window |
| Ctrl+Tab, Ctrl+Shift+Tab, Ctrl+1…9 | Switch tabs |
| Ctrl+L, Alt+D, F6 | Focus the address bar |
| Alt+← / Alt+→, Alt+Home | Back / forward, home |
| F5, Ctrl+R / Ctrl+F5 | Reload / reload without cache |
| Ctrl+D, Ctrl+H, Ctrl+J, Ctrl+Shift+O | Bookmark, history, downloads, bookmarks |
| Ctrl+F / F3, F9 | Find in page, reader view |
| Ctrl+Shift+A | Tab Overview (arrows, Enter to open, Delete to close, Esc to go back) |
| Ctrl+P, Ctrl +/−/0, F12 | Print, zoom, dev tools |

## Debugging the blocker

Set `HALCYON_BLOCK_LOG=C:\path\blocked.tsv` before starting Halcyon to log every blocked request.

Blocked requests get harmless stand-ins (an empty script, a 1×1 GIF, `{}`) rather than errors. A URL that keeps getting re-requested gets its answer held for 30 seconds, so ad scripts with retry loops sit idle instead of spinning the CPU.

## Testing alongside your own browsing

- `HALCYON_DATA_DIR=C:\some\folder` runs a completely separate Halcyon: its own settings, history, session, vault and engine profile, and its own single-instance channel. It runs next to your normal one without touching it. Its Save and Open dialogs start in that folder, not your Documents.
- `HALCYON_ENGINE_ARGS` replaces the engine's command line (`EngineFlags.Arguments`), e.g. to compare against the engine's defaults.
- `HALCYON_IMPORT_FROM=C:\some\folder` makes "Bring over from another browser" look for browsers in that folder's `Local` and `Roaming` subfolders instead of your AppData, so imports can be tested with made-up profiles.
- `HALCYON_PERF_LOG=C:\path\perf.tsv` logs how long each new tab takes, in milliseconds since it was asked for: the engine view ready (`view`), its page scripts registered (`scripts`), the navigation started (`nav`), the page loaded (`loaded`), and, for Halcyon's own pages, their data drawn (`ready`).

## Known gaps / next steps

- A tab opened only to download a file stays blank (Chrome closes it).
- The custom maximize button doesn't show the Windows 11 Snap Layouts flyout on hover.
- The blocker understands host rules (`||host^`, optionally with a plain path prefix like `||host/ads/`), hosts-file lines, `@@` exceptions, `$third-party` and simple element hiding. Rules with wildcards inside the path, regexes, `$domain=` and similar options, procedural element hiding and scriptlets are skipped. Resource-type options such as `$script` or `$image` are treated as "any type".
- No extensions or sync yet.
- Tabs can't be dragged out into a new window, or between windows.
- No automatic updates yet: check [Releases](../../releases) for new versions.
- Release builds aren't code-signed, so SmartScreen warns about them.

## Licence

Halcyon is free software under the [Mozilla Public License 2.0](LICENSE): you can use, change and share it, and if you ship a changed version, your changes to Halcyon's files must stay open under the same licence. The components it uses are listed, with their licences, in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
