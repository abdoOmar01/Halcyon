# Developing Halcyon

How to build, test and debug Halcyon, and where things are. To contribute, start with [CONTRIBUTING.md](../CONTRIBUTING.md).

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

> After a self-contained build, delete `src/Halcyon.App/obj/Release/net10.0-windows/win-x64/R2R` before a framework-dependent one. It reuses parts of the first otherwise, and crashes at start.

To publish a release:

1. Set `<Version>` in `src/Halcyon.App/Halcyon.App.csproj`, then push a matching tag (`git tag v0.3.0` and `git push origin v0.3.0`).
2. `.github/workflows/release.yml` runs the tests and builds the installer, the update packages and both zips into a **draft** release.
3. Install from the draft and try it, then publish it. Installed copies are offered the update from that moment.

## Installer and updates

[Velopack](https://velopack.io) makes the installer and applies updates (`Program.cs`, `Services/Updater.cs`). Things to know before changing any of it:

- **The installer's id is `HalcyonBrowser` and must never be `Halcyon`.** Velopack installs into `%LOCALAPPDATA%\<id>` and deletes that folder on uninstall. `%LOCALAPPDATA%\Halcyon` is where people's data and password vault are.
- A downloaded update is applied as Halcyon exits, never as it starts: a start may be a second launch, from a link clicked in another app, while the first is in use.
- The updater stops anything that runs from its folder. Reopening Halcyon in the few seconds after closing it, while an update goes in, therefore closes it again; starting it once more works.
- Each release's `releases.win.json` lists only that release's own packages (see the comment in `release.yml`).
- Neither the builds nor the update packages are signed yet. Updates are trusted because they come from this repository's releases over HTTPS, and are checked against the SHA checksum listed there. Whoever can publish a release here can update every installed copy.
- To test updating without GitHub, pack two versions with another `--packId`, install the older one, and start it with `HALCYON_UPDATE_SOURCE` set to the folder with the packages (and `HALCYON_DATA_DIR` set to a scratch profile).

### Default browser

`Services/DefaultBrowser.cs` registers an installed copy with Windows, for the current user only, from Velopack's install and update hooks, and takes it back before uninstalling. It writes three things under `HKEY_CURRENT_USER\Software`: `Classes\HalcyonHTML`, `Clients\StartMenuInternet\Halcyon`, and the value `Halcyon` in `RegisteredApplications`.

- Windows starts Halcyon with `--open-link "address"`. Any website or app can cause that, so `Halcyon.Core/LinkArgument.cs` only lets web addresses and local `.htm`/`.html` files through, and ignores everything after the address.
- The names come from the installer's id. A test package with another `--packId` registers under that id, next to the real one.
- To try a link by hand, use `Halcyon.exe --open-link "https://example.com"`, with `HALCYON_DATA_DIR` set as below. A link opened through Windows uses your normal profile unless the program that opens it has that variable too.

User data lives in `%LOCALAPPDATA%\Halcyon`: `settings.json`, `session.json`, `halcyon.db`, the filter-list cache and the WebView2 profile.

## Code layout

```
design/            tokens.json (palette, radii, gloss) + the app icon and the script that draws it
src/Halcyon.Core/     UI-free logic: Omnibox, FilterEngine, SQLite repos, Settings  (unit-tested)
src/Halcyon.App/
  Themes/          Aero.xaml (control templates, icons) + Sky/Aqua/Amethyst/Night palettes
  Browser/         BrowserTab (one WebView2 per tab), PageBridge (RPC for internal pages)
  Services/        AdBlocker, DownloadManager, ThemeManager, SingleInstance
  Interop/Dwm.cs   Acrylic backdrop, rounded corners, maximized-inset fix
  Pages/           halcyon://newtab, welcome, settings and the rest (HTML/CSS/JS; setup.* is shared by those two)
  Filters/         starter.txt: a tiny built-in list used until EasyList downloads
tests/Halcyon.Core.Tests/
```

## Internal pages

**Internal pages** are plain HTML on Halcyon's own `halcyon:` scheme, one origin per page as in Chrome: `halcyon://settings/` is `Pages/settings.html`, and shared files such as `aero.css` load from under it. Halcyon serves them itself (`BrowserTab.InternalFileResponse`, `Cache-Control: no-store`, confined to `Pages/`), so an update never leaves stale scripts in the HTTP cache, and writes the theme into each page as it goes out, so there's no flash of the wrong colours. Being a scheme of their own, not an https site, they get no SmartScreen lookups (those used to add about 2 s to every internal page), no ad-block styles, and no extensions. They talk to the host through `halcyon.call(type, args)` in `Pages/halcyon.js`, and only messages from `halcyon://` pages are accepted. Web pages can't navigate to them, frame them, or load their files. Addresses saved by Halcyon 0.1 (`https://halcyon.local/…`) are moved over on first start (`Halcyon.Core/InternalUrlMigration.cs`).

## Testing alongside your own browsing

- `HALCYON_DATA_DIR=C:\some\folder` runs a completely separate Halcyon: its own settings, history, session, vault and engine profile, and its own single-instance channel. It runs next to your normal one without touching it. Its Save and Open dialogs start in that folder, not your Documents.
- `HALCYON_UPDATE_SOURCE=C:\some\folder` makes an installed Halcyon look for updates there instead of on GitHub. With `HALCYON_DATA_DIR` and without this, it doesn't look by itself.
- `HALCYON_CONTRAST=black` (or `white`) shows the window as if a Windows contrast theme were on, and `HALCYON_NO_MOTION=1` as if animations were off. For the pages, add `--force-high-contrast` and `--force-prefers-reduced-motion` to `HALCYON_ENGINE_ARGS`.
- `HALCYON_ENGINE_ARGS` replaces the engine's command line (`EngineFlags.Arguments`), e.g. to compare against the engine's defaults.
- `HALCYON_IMPORT_FROM=C:\some\folder` makes "Bring over from another browser" look for browsers in that folder's `Local` and `Roaming` subfolders instead of your AppData, so imports can be tested with made-up profiles.
- `HALCYON_PERF_LOG=C:\path\perf.tsv` logs how long each new tab takes, in milliseconds since it was asked for: the engine view ready (`view`), its page scripts registered (`scripts`), the navigation started (`nav`), the page loaded (`loaded`), and, for Halcyon's own pages, their data drawn (`ready`). When a page is left, a `requests` line gives what looking at its requests cost on the UI thread: how many there were, then the total, middle, 95th percentile and slowest time in microseconds.

## Debugging

Errors nobody handled, engine failures and sudden stops are in `crash-log.txt` in the data folder (`CrashReporter`). Error messages are left out of it on purpose: they can contain addresses or typed text. Never add them, or anything else a page or person supplied. While Halcyon runs there's also an empty file called `running`: if it's still there at the next start, Halcyon was gone without closing.

These environment variables each take a file path and write a log there:

| Variable | Logs |
|---|---|
| `HALCYON_ANNOUNCE_LOG` | What a screen reader is told to say |
| `HALCYON_BLOCK_LOG` | Every blocked request |
| `HALCYON_HISTORY_LOG` | Back/forward bookkeeping, step by step |
| `HALCYON_MENU_LOG` | The engine's right-click menu item names (to extend `WebUi.IconFor`) |
| `HALCYON_PERF_LOG` | How long each new tab takes, stage by stage (above) |
| `HALCYON_SOUND_LOG` | Each sound effect played |

`HALCYON_VAULT_PATH` isn't a log: it points the password vault at another file.

### The blocker

Blocked requests get harmless stand-ins (an empty script, a 1×1 GIF, `{}`) rather than errors. A URL that keeps getting re-requested gets its answer held for 30 seconds, so ad scripts with retry loops sit idle instead of spinning the CPU.

The blocker (`Halcyon.Core/FilterEngine.cs`) understands:

- rules for a host (`||host^`, `||host/ads/`) and patterns for any (`/ads.js`, `-banner-*/top^`), with `*`, `^` and `|`; also hosts-file lines
- `@@` exceptions
- `$third-party` and `$~third-party`, `$domain=`, the resource types (`$script`, `$~image`, ...) and `$popup`
- simple element hiding, and `$elemhide` and `$generichide` exceptions to it

It skips regexes, `$document` rules that block whole pages, procedural element hiding, scriptlets, and any rule with an option it doesn't know. `FilterEngine.SkippedCount` says how many network rules that is: about 660 of 119,500 in EasyList and EasyPrivacy at the end of 2026.

Rules for a host are found through the request's parent domains. Patterns are filed under one word they need (`RuleTable`), so a check tries a handful of rules and takes about 6 µs.
