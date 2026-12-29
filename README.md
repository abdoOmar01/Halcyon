<div align="center">

<img src="design/icon-512.png" width="112" alt="Halcyon's icon: a glossy blue orb with a white wave above green grass">

# Halcyon

**A small, fast web browser for Windows with a Frutiger Aero look.**<br>
Glossy glass, sky and aqua gradients, soft glows and bubbles. No AI, no account, no telemetry.

[![Latest release](https://img.shields.io/github/v/release/abdoOmar01/Halcyon?label=release&color=1C7FE0)](../../releases/latest)
[![CI](https://github.com/abdoOmar01/Halcyon/actions/workflows/ci.yml/badge.svg)](../../actions/workflows/ci.yml)
[![Licence: MPL-2.0](https://img.shields.io/badge/licence-MPL--2.0-8FDC5C)](LICENSE)

[**Download**](#download) · [Features](docs/features.md) · [Roadmap](#roadmap) · [Contributing](CONTRIBUTING.md)

<img src="docs/images/hero.png" alt="Halcyon's New Tab page in the Sky theme: a glass search box and bookmark tiles over a blue sky with floating bubbles">

</div>

## Why Halcyon

- **It looks like something.** Real glass, four themes and small sounds, down to the menus, dialogs and error pages.
- **No AI.** Halcyon has none, and it switches off the AI features built into its web engine.
- **Your data stays yours.** No account and nothing reported. Everything is kept on your PC, and one file backs it all up.
- **Light.** It uses the web engine Windows already has, so the app itself is a few megabytes. Tabs you aren't using go to sleep.

## A look around

**Tab Overview.** Every open tab as a glass card. Pick one and it zooms to fill the window.

<img src="docs/images/overview.gif" alt="The page shrinks into a grid of glass tab cards, another card is picked, and it zooms open">

**Four themes:** Sky, Aqua, Amethyst and Night. Switch any time, without a restart.

<img src="docs/images/themes.png" alt="The New Tab page in the Sky, Aqua, Amethyst and Night themes">

**A welcome, once.** Pick a theme, bring your bookmarks and history, choose a search engine. Or skip it all.

<img src="docs/images/welcome.png" alt="The welcome page, with four theme cards, an importer for bookmarks and history, and a search engine picker">

| Reader view | Password vault |
|---|---|
| <img src="docs/images/reader.png" alt="An article in reader view, on a clean glass page"> | <img src="docs/images/passwords.png" alt="The Passwords page with made-up logins and a password generator"> |
| Just the article, in the browser's own style. | Encrypted on your PC with a master password. |
| **Site info** | **Private windows** |
| <img src="docs/images/site-info.png" alt="The site info flyout, showing the certificate, ad blocking and cookies"> | <img src="docs/images/private.png" alt="A deep violet private window"> |
| The connection, blocked ads, cookies and permissions in one place. | Deep violet, so you always know. Nothing is kept. |

## Also inside

- Popup blocking, and ad and tracker blocking with EasyList and EasyPrivacy, with a switch for each site
- HTTPS-only mode, SmartScreen, and a check before opening downloaded programs
- Bookmarks with folders, and import from Chrome, Edge, Firefox and others
- Downloads with speed, time left, pause and resume
- Tabs, windows and each tab's back/forward history all return after a restart or crash
- Pinned tabs, drag to reorder, and an optional compact layout with a single top bar

[**See everything Halcyon does →**](docs/features.md), including all [keyboard shortcuts](docs/features.md#keyboard-shortcuts).

## Download

Get the latest version from [**Releases**](../../releases/latest). They all hold the same browser, for 64-bit Windows 10 and 11:

| File | Use it if |
|---|---|
| **`Halcyon-x.y.z-Setup.exe`** | You're not sure. Installs with a double-click, no administrator needed, and keeps itself up to date. |
| `Halcyon-x.y.z-win-x64.zip` (~60 MB) | You'd rather not install anything. Unzip it and run `Halcyon.exe`. |
| `Halcyon-x.y.z-win-x64-small.zip` (~3.5 MB) | The same, if you already have the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). |

- **"Windows protected your PC"?** The builds aren't code-signed yet. Choose **More info → Run anyway**.
- **Updates:** an installed Halcyon downloads new versions in the background and puts them in when you restart or close it. You can turn this off in Settings. With a zip, close Halcyon and replace the folder with the new one, keeping `Pages` and `Filters` next to `Halcyon.exe`.
- **Default browser:** once it's installed, choose **Make default…** on the welcome page or in Settings, then pick Halcyon in Windows Settings. Zip copies can't be the default.
- **Your data stays put.** Bookmarks, history and passwords live in `%LOCALAPPDATA%\Halcyon`, apart from the program. Updating leaves them alone, and so does uninstalling: delete that folder yourself if you want them gone.
- **On Windows 10,** the installer adds the [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) if it's missing. With a zip, get it yourself if Halcyon asks. Windows 11 already has it.

## Privacy

Apart from the sites you visit, this is all that goes over the network:

- What you type in the address bar goes to your search engine, for suggestions. You can turn this off.
- If SmartScreen is on, Microsoft checks the addresses it can't check on your PC, and your downloads. You can turn this off too.
- Once a day, an installed Halcyon asks GitHub whether there's a new version, and downloads it from there. You can turn this off too.
- Once a week, Halcyon downloads the EasyList and EasyPrivacy filter lists from easylist.to.
- The web engine, Microsoft Edge WebView2, updates itself through Windows, and Halcyon's menu tells you when a restart is needed to use the new version. It sends Microsoft diagnostic data as set in Windows' own privacy settings.

## Build it yourself

You need Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
dotnet build
dotnet test
dotnet run --project src/Halcyon.App
```

Halcyon is WPF on .NET 10, with WebView2 (Chromium) for the pages. The [developer guide](docs/development.md) covers the code layout, release builds and debugging.

## Roadmap

1. **Easy to install and keep up to date:** signed builds, winget
2. **Daily-driver polish:** dragging tabs between windows, Snap Layouts, remembered zoom, tab search, accessibility
3. **Privacy depth:** fuller filter-list support

Halcyon has no extensions or sync yet. The details are in the [milestones](../../milestones) and [issues](../../issues).

## Contributing and security

Bug reports, ideas and pull requests are welcome: see [CONTRIBUTING.md](CONTRIBUTING.md). For a security problem, please [report it privately](SECURITY.md) instead of opening an issue.

## Licence

Halcyon is free software under the [Mozilla Public License 2.0](LICENSE): you can use, change and share it, and if you ship a changed version, your changes to Halcyon's files must stay open under the same licence. The components it uses are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md), and the photos in the screenshots in [docs/images](docs/images/README.md).

*Halcyon used to be called Surf. Data from Surf moves over on first launch, and `surf://` addresses still work.*
