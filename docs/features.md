# Everything Halcyon does

The full list. For the short version, see the [README](../README.md).

## Tabs and windows

- Tabs in the title bar that shrink to fit, middle-click to close, Ctrl+Tab / Ctrl+1…9, reopen closed tab, popups open as real tabs (so `window.opener` / OAuth flows work)
- Drag to reorder: tabs along the strip, or cards in the Tab Overview; the others slide aside as you go (`Controls/TabDragReorder.cs`)
- Drag a tab or card out of its window to give it a window of its own, or onto another window's tab strip (the bar in the compact layout) to move it there. Esc or a right-click puts it back. The tab's menu has "Move to new window" as well. The page moves as it is, without loading again (`WindowManager.MoveTab`, `Controls/TabDragOut.cs`, `Halcyon.Core/TabDrop.cs`). Private and normal tabs stay in their own kind of window.
- Pinned tabs (right-click → Pin tab): kept first, shown as small icon-only tabs (with a pin badge in the Tab Overview), and remembered across restarts
- Two tab layouts (Settings → Tab layout):
  - **Classic:** tab strip in the title bar.
  - **Compact:** a single top bar. The Halcyon orb (or Ctrl+Shift+A) opens the **Tab Overview**: every tab as a glass card with a page snapshot. Clicking a card zooms it to fill the window. Typing shows only the tabs that match.
- Back/forward history per tab survives restarts and Ctrl+Shift+T (WebView2 can't restore history, so Halcyon keeps its own copy: `Halcyon.Core/TabHistory.cs`, unit-tested). While Halcyon runs, Back/Forward use the browser's own history. After a restart, stepping past it loads the remembered page and trims the browser's list to match.
- Snap Layouts: on Windows 11, resting the mouse on the maximize button shows them, in both tab layouts (`Interop/SnapLayouts.cs`).
- Multiple windows (Ctrl+N). Every window is saved a couple of seconds after any change, so a crash or power cut loses almost nothing; windows reopen where they were, maximized or not.
- Crash recovery: a page that crashes is reloaded once, and if it crashes again within a minute you get a "This page crashed" page instead of a loop. A page that stops responding asks whether to wait or reload. If the whole web engine stops, every window gets its tabs back with their history, and downloads that were running are marked as failed (`BrowserTab.Crashes.cs`, `WindowManager.EngineExited`).
- Error log: if something goes wrong inside Halcyon or the web engine, or Halcyon stops without closing, a note goes into `crash-log.txt` in the data folder: when, which versions, and where in the code. It has no web addresses, file names or typed text, stays small, isn't part of backups, and is never sent anywhere. Settings → About shows it, and can delete it (`Halcyon.Core/CrashLog.cs`, `Services/CrashReporter.cs`).
- Private windows (Ctrl+Shift+N): a deep violet window with an in-memory profile. Nothing goes to history, the session, the favicon cache or the downloads list, and its cookies and site data vanish when the last private window closes.
- Single instance: launching `Halcyon.exe <url>` opens a tab in the window you used last
- Tab icons: site icons are remembered (`%LOCALAPPDATA%\Halcyon\Favicons`), so restored tabs show them before loading; Halcyon's own pages get glossy orb icons that follow the theme

## Address bar and New Tab page

- New Tab tiles: your bookmarks and most visited sites, each with the site's own icon on a glossy orb. The icons come from the ones already saved for tabs, so nothing is fetched for them. A site without one gets its first letter (W for `en.wikipedia.org`).
- Page zoom is remembered for each site, however you zoom: menu, keyboard or Ctrl+wheel. The address bar shows the level when it isn't 100%, and a click on it goes back to 100%. Settings → Look & feel lists the sites with their own level. What you change in a private window isn't saved (`Browser/BrowserTab.Zoom.cs`, `Halcyon.Core/ZoomLevels.cs`).
- Omnibox: tells URLs from searches, suggests from open tabs, history and bookmarks, Ctrl+Enter for `www.….com`, Alt+Enter for a new tab
- **Switch to tab:** open tabs that match what you type, by title or address, are offered in the address bar and the New Tab search box, whichever normal window they're in. Words can be in any order. A private window only finds its own tabs, and no other window finds those. An empty New Tab page you searched from closes when you switch. The titles are compared on your PC (`Halcyon.Core/TabSearch.cs`).
- Search suggestions from your search engine (Google, Bing, DuckDuckGo or Brave; Startpage has none) in the address bar and the New Tab search box. What you type is sent to the engine, so there's a switch for it in Settings.
- On the New Tab page the toolbar's address box steps aside: the page's own search box takes over (Ctrl+L focuses it), and the empty bar still drags the window.

## Menus and sound

- Icons on every menu item: the main menu, tab and bookmark menus, the text-box menus, and the page right-click menu (`WebUi.IconFor` maps the engine's item names; set `HALCYON_MENU_LOG` to a file path to list them)
- Sound effects, soft and short (peak about −18 dBFS), synthesized in code (`Halcyon.Core/SoundSynth.cs`) rather than shipped as files: a pop for each bubble on the New Tab page (Web Audio in the page, pitched by bubble size), a chime when a download finishes, a swish as the Tab Overview opens and closes, and a tick when you close a tab (not when a page closes itself). Off switch in Settings → Look & feel. Set `HALCYON_SOUND_LOG` to a file path to log each one played.

## Bookmarks and history

- Bookmarks with a bookmarks bar (Ctrl+D), history page (Ctrl+H), both stored in SQLite
  - **Folders**: a folder on the bar drops down a glass menu of what's in it, with subfolders as submenus and "Open all in new tabs". The Bookmarks page (Ctrl+Shift+O) opens folders with a path to step back through, makes new ones, renames, edits addresses, and moves things with drag and drop, Alt+Up / Alt+Down, or a "Move to…" list. Its search covers every folder.

## Your data

- **Your data** (Settings → Your data, or `halcyon://settings#data`):
  - **Bring over from another browser**: Chrome, Edge, Brave, Vivaldi, Opera (and GX), Chromium, Firefox, LibreWolf, Waterfox and Floorp profiles are found on their own. Bookmarks land in an "Imported from …" folder with their folders kept, and the last 20,000 pages of history are added without duplicates. The other browser's files are only read; its databases are copied first, since it may have them open. Passwords come over as a CSV through the Passwords page.
  - **Bookmarks files**: imports and exports the bookmarks.html format every browser uses. Bookmarklets (`javascript:`) and other non-web links in an imported file are left out.
  - **Exports**: history as a spreadsheet (page titles that look like formulas are made safe), settings as JSON.
  - **Back up everything** into one `.halcyon-backup` file: bookmarks, history, downloads list, settings, open tabs and the password vault (still locked with its master password). Cookies and sign-ins aren't included. **Restore** shows what the backup will replace, then restarts Halcyon into it, keeping the replaced files in a `before-restore` folder (nothing there is overwritten if a restore is cut off). Only the known files are ever taken from a backup.
  - The code: `Halcyon.Core/BookmarkHtml.cs`, `BrowserImport.cs`, `Backup.cs`, and `Services/YourData.cs` in the app.

## Password vault

- **Password vault**, Halcyon's own instead of the engine's hidden store:
  - One encrypted file (`vault.hcv`: AES-256-GCM, key from your master password via PBKDF2-SHA256, 600k rounds). Sites and usernames are encrypted too. There's no recovery: forget the master password and the vault is gone.
  - Signing in to a site offers to save or update the login from a **key button** in the address bar, with "Never for this site". Private windows don't offer to save what you sign in with. A strong password you pick there is saved only if you click Save.
  - With one login for a site it fills by itself once you click inside a sign-in field or tab into it (switchable); with several, the key button lists them. A page gets nothing before that click: that's the real protection. As an extra guard, fields that look hidden and forms that send to another site are only filled from the key button, though a page can always find a new way to hide or disguise a field. Plain `http` pages are only filled from the key button too, where anyone on the network can pretend to be the site (except on this PC itself, like `localhost`). Logins fill only on their own site (same host, `www.` or not, and port; an http login may be used on https, never the reverse).
  - Sign-up and change-password forms get "Use a strong password" instead.
  - It locks when Halcyon closes, when you lock Windows or the PC goes to sleep (switchable), and, if you choose, after a while without use. Locking also drops logins still waiting to be saved, except a strong password Halcyon made for you: that may be the only copy, so it waits in its tab until you save or dismiss it.
  - `halcyon://passwords` (☰ → Passwords): search, show, copy (kept out of Windows clipboard history and cloud sync, and cleared after 30 s or when Halcyon closes), edit, delete, a generator, options, change master password. The developer tools can't be opened there.
  - **Import** CSV exports from Chrome, Edge, Brave, Firefox or Bitwarden. **Export** a CSV every password manager imports; it asks for the master password again and warns that the file isn't encrypted.
  - Passwords the engine saved before the vault existed are brought over when you create it (`Halcyon.Core/EdgeLoginImport.cs`). Halcyon then asks once whether to delete the engine's own copies, and only if every one of them is in the vault. Until then a button on the Passwords page does the same.
  - Websites can only report their own login forms. Nothing secret is ever sent to a page, except filling the login's own site after you choose it, or click a sign-in field there. Filling runs in a world of its own, which the page's scripts can't change.
  - For testing, `HALCYON_VAULT_PATH` points the vault at another file.

## Privacy and security

- **Privacy & security** (Settings → Privacy & security):
  - **No AI.** The engine's AI features that can reach pages or menus are switched off by name: the built-in AI web APIs, on-device language models, "Help me write"/rewrite, and Copilot entries in menus, the PDF viewer and DevTools (`Halcyon.Core/EngineFlags.cs`; each name was checked against the installed runtime).
  - **HTTPS-only mode** (on by default). An `http://` address loads over HTTPS instead. If the secure version fails or doesn't answer within 10 s, an Aero warning takes the page's place. It's served locally, so nothing goes over plain HTTP until you choose "Continue to the insecure site", which makes an exception for that site and its subdomains. The page's link carries a per-tab secret, so no website can press it for you. Addresses on your own network (localhost, private IPs, `.local`, single-word names) are left alone. The rules are in `Halcyon.Core/HttpsOnly.cs`, the tab side in `Browser/BrowserTab.Https.cs`.
  - **Microsoft Defender SmartScreen** (on, switchable): phishing and malware warnings, shown on the engine's own red warning page. Without it, the engine holds every program download for a "Keep" click in Edge's download bubble, so with SmartScreen off that bubble is shown for programs.
  - Opening a downloaded program (`.exe`, `.msi`, `.bat`, scripts…) always asks first, with "Don't open" as the default.
  - Tracking prevention: Balanced or Strict.
  - Notification requests are turned down without asking unless you allow sites to ask.
  - Clear on exit: history, cookies and site data, cache, and the downloads list, when the last normal window closes. The vault is never cleared.
  - Settings → About lists Halcyon's promise and everything that goes over the network.
- Popup blocking: windows you click for open, and ones a page opens by itself don't. Nor do ad windows a page opens when you click something, if the filter lists know them. A bar above the page says what was blocked, with **Open** and **Always allow**. Allowed sites are listed in Settings, and ones allowed in a private window are forgotten when Halcyon closes (`Halcyon.Core/PopupPolicy.cs`).
- Ad and tracker blocking: EasyList + EasyPrivacy, refreshed weekly, with nearly all of their blocking rules and exceptions, plus element hiding and a per-site on/off shield

## Downloads

- A link that opens a new tab just to download a file doesn't leave a blank tab behind. Closing a tab doesn't stop what it's downloading.
- Downloads: Halcyon's own glass flyout and downloads page (Ctrl+J), with pause, resume, cancel, open and show-in-folder
  - Running downloads show their speed and time left ("4.9 MB of 8 MB · 476 KB/s · 7 s left"), smoothed so the numbers don't jump (`Halcyon.Core/DownloadSpeed.cs`).

## Installing and updating

- **Welcome page** (`halcyon://welcome`): shown once on a new profile. Pick a theme, bring over bookmarks and history, choose a search engine and the default browser, or skip it all.
- **Default browser** (installed copies): Windows lists Halcyon under Default apps for web links and `.htm`/`.html` files, and Settings says whether it's the default. **Make default…** opens the right page of Windows Settings, because Windows only lets you make that choice yourself. Links from other apps can open websites and web pages saved on this PC, never Halcyon's own pages.
- An installer that needs no administrator rights, next to the zips. Uninstalling keeps your bookmarks, history and passwords.
- Installed copies look for a new version on GitHub once a day and download it in the background. A dot on the menu button says it's ready: **Restart to update** brings back every window and tab, or it goes in when you close Halcyon. There's a switch and a **Check now** button in Settings (`Services/Updater.cs`). If GitHub refuses the check (it limits how many come from one internet address), the update comes from the release's plain download address instead (`Services/ReleaseSource.cs`).
- The web engine updates itself through Windows, but a running Halcyon stays on the version it started with. When a newer one is there, the same dot appears and the menu offers **Restart to update the web engine** (`Services/EngineUpdate.cs`). The restart waits until the old engine is gone, or the new Halcyon would share it.

## Settings

- Settings page: theme, search engine, default browser, home page, session restore, tab sleeping, download folder, clear data

## Speed and memory

- Light on memory:
  - restored tabs load only when you open them
  - background tabs go to sleep after N minutes (`TrySuspendAsync`)
  - one shared browser process
- Quick to open tabs: each window keeps one spare engine view ready (started, page scripts in, nothing loaded), made when the window is idle. The next tab or popup takes it, so Halcyon's own pages open in about 0.3–0.5 s. It costs one small renderer process, about 20 MB per window.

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

## Accessibility

- **Keyboard:** everything can be reached without a mouse, with a ring where the keyboard is. Clicking a toolbar button leaves the keyboard in the page (`Controls/KeyboardFocus.cs`, `MainWindow.Keyboard.cs`).
- **Screen readers:** tabs are read with what their icons show ("Radio, pinned, playing audio"), buttons with what they do now, and suggestions, find results, blocked popups, bookmarks and downloads are announced (`Halcyon.Core/TabLabel.cs`, `Controls/Announce.cs`).
- **Contrast themes:** while one is on in Windows, Halcyon and its pages use its colours, without glass or gloss. It follows Windows live, and your own theme comes back afterwards (`Services/ContrastPalette.cs`).
- **Animations:** with "Animation effects" off in Windows, nothing fades, zooms or glides. Hover effects and menus follow the next time Halcyon starts (`Controls/Motion.cs`).

## Keyboard shortcuts

| Keys | Action |
|---|---|
| Ctrl+T / Ctrl+W / Ctrl+Shift+T | New tab / close tab / reopen closed tab |
| Ctrl+N / Ctrl+Shift+N | New window / new private window |
| Ctrl+Tab, Ctrl+Shift+Tab, Ctrl+1…9 | Switch tabs |
| Ctrl+Shift+PageUp / PageDown | Move the tab along the strip |
| In the tab strip | Left/Right, Home/End to switch, Enter to go to the page, Delete to close, Menu key for the tab's menu |
| Ctrl+click or middle-click a link | Open it in a tab behind this one (Ctrl+Shift+click: in front) |
| Ctrl+L, Alt+D | Focus the address bar |
| F6, Shift+F6 | Go round the window: address bar, tabs, bookmarks bar, page |
| Alt+F | Open the menu |
| Alt+← / Alt+→, Alt+Home | Back / forward, home |
| F5, Ctrl+R / Ctrl+F5 | Reload / reload without cache |
| Ctrl+D, Ctrl+H, Ctrl+J, Ctrl+Shift+O | Bookmark, history, downloads, bookmarks |
| Ctrl+F / F3, F9 | Find in page, reader view |
| Ctrl+Shift+A | Tab Overview (type to search, arrows, Enter to open, Delete to close, Esc to go back) |
| Ctrl+P, Ctrl +/−/0, F12 | Print, zoom, dev tools |
