<p align="center">
  <img src="docs/icon.png" width="96" alt="">
</p>

<h1 align="center">Salad Launcher</h1>

<p align="center">
  A fast game launcher for Windows. It finds the games installed on your PC and starts them. Nothing else.
</p>

<p align="center">
  <a href="https://github.com/OrianAkash/SaladLauncher/releases/latest"><img src="https://img.shields.io/github/v/release/OrianAkash/SaladLauncher?label=download" alt="Latest release"></a>
  <a href="https://github.com/OrianAkash/SaladLauncher/actions/workflows/build.yml"><img src="https://github.com/OrianAkash/SaladLauncher/actions/workflows/build.yml/badge.svg" alt="Build status"></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/OrianAkash/SaladLauncher" alt="MIT license"></a>
</p>

![Salad Launcher](docs/screenshot.png)

## Install

1. Download **SaladLauncher-win-Setup.exe** from the [latest release](https://github.com/OrianAkash/SaladLauncher/releases/latest).
2. Run it. It installs for your Windows account only (no admin rights needed), adds Start menu and desktop shortcuts, and opens the launcher.

The installer isn't code signed, so Windows SmartScreen may say it "protected your PC". Choose **More info**, then **Run anyway**.

Needs Windows 10 (version 2004 or later) or Windows 11, 64 bit. The launcher only goes online for game pictures from Steam and for its own updates: see the [privacy policy](PRIVACY.md).

### Updates

The installed launcher checks the [Releases](https://github.com/OrianAkash/SaladLauncher/releases) page by itself, in the background, a few seconds after it opens and every few hours while it stays open. A new version downloads quietly (usually only the changed parts), then an **Update** button appears in the top bar. Press it, or **Restart** on the message, and the launcher restarts into the new version in a couple of seconds. Nothing installs until you say so. You can also use **Check for updates** in the gear menu.

### Uninstall

**Settings > Apps > Installed apps > Salad Launcher > Uninstall.** Your library, edits and art in `%LOCALAPPDATA%\GameLauncher` are kept, so a reinstall picks up where you left off. Delete that folder too to remove everything.

## Using it

- **Play a game:** click its cover, then **Play** (or press **Enter**, or double-click). **Jump back in** at the top is the game you played last.
- **Search:** just start typing. **Enter** plays the first match, **Esc** clears.
- **Filter:** pick a launcher (Steam, Epic, Xbox and so on) in the middle of the top bar.
- **Right-click a cover** to open its folder, change its name or pictures, or hide it. **Game settings** there gives a game its own Turbo, FPS counter and launch options.
- **Add game** (**Ctrl+N**) adds a game the launcher didn't find. Pick it from the Start menu or browse to its .exe. Type its name and it offers matching Steam games, with their pictures.
- **Hide** a game with **Delete**, and **Ctrl+Z** brings it back. Hidden games can be shown again from the gear menu. Nothing on your PC is ever deleted.
- **Rescan** (**F5**) looks for newly installed games. It also runs by itself every time the launcher opens.

### Quick launch

Press **Ctrl + Alt + G** anywhere, type a few letters of a game (initials work too, like "rdr2") and press **Enter**. The game you played last is already picked. Closing the launcher keeps it in the tray so the shortcut works; right-click its tray icon to quit. The shortcut, the tray and starting with Windows are in the gear menu under **Quick launch**.

### Console mode

Full screen, for playing from the couch with a controller. Open it with the console button in the top bar, **F11**, or **Menu** on the controller. Xbox and PlayStation controllers both work. **Start in Console Mode** in the gear menu opens the launcher straight into it every time. Turbo is on for every game you start there, and **Start with Windows** in its settings boots straight into it. Like a console's home screen, the game you're on fills the screen with its pictures, one after another, and plays its own music when there is some on your PC, from its soundtrack or straight from the game's own files; every other game gets Salad Launcher's own calm theme. **Music** in its settings turns it off. Games come up out of its loading screen and quit straight back to it, and Windows notifications stay quiet until you leave.

Press the Xbox or PS button in a game to come home while it stays open, and again to go back in. **X** on a game opens its page: hours played, achievements, favorite, Turbo and FPS counter for that game, its pictures, and hide. The **Menu** button opens the quick menu: the music another app is playing, volume, where the sound goes, HDR, all your achievements, settings and power.

### Turbo

The switch in the top bar, off by default. While a game you started here is running, Turbo switches to the High performance power plan, pauses a few Windows background tasks like search indexing, closes the game launchers your game doesn't need and the apps you choose, like your browser or something in the tray, and slows down the other open apps so the game goes first. When the game closes, everything goes back the way it was, tray apps to the tray, even if you closed the launcher meanwhile. Pick what it does in **Turbo settings** in the gear menu. Pausing the background tasks needs admin permission, so Windows asks as the game starts; say No and the game still starts.

### FPS counter

Shows a game's frames per second in a corner of the screen. Turn it on and pick the corner in the gear menu under **FPS counter**. It works in windowed and borderless games, not exclusive fullscreen, and nothing is added to the game itself. The first time, it may ask for admin permission once, and then works after you sign out and back in.

More detail on every feature: [How it works](docs/HOW-IT-WORKS.md).

## Where games come from

| Launcher | How it is found | How it is started |
|---|---|---|
| Steam | `libraryfolders.vdf` + `appmanifest_*.acf` | `steam://rungameid/<id>` |
| Steam (non-Steam games you added to Steam) | `userdata\<id>\config\shortcuts.vdf` + custom art in `config\grid` | `steam://rungameid/<64-bit id>` (through Steam, so your Steam settings still apply) |
| Added by you | **Add game** window, kept in `games.json` (ids start with `added:`), art in `%LOCALAPPDATA%\GameLauncher\art` | the program, shortcut or link you picked, with your launch options, from the program's own folder |
| Epic | current launcher: `%LOCALAPPDATA%\com.epicgames.eglv2\installations.jsonl`, with titles and box art from its `catalog-cache.json` and `images` folder, and last played from `last-played.json`; older launcher: `ProgramData\Epic\...\Manifests\*.item` | `com.epicgames.launcher://apps/<namespace>:<item>:<app>?action=launch` (through Epic, which signs you in) |
| GOG | `HKLM\SOFTWARE\GOG.com\Games` | the game's exe directly (no Galaxy) |
| Xbox / Game Pass | MSIX packages that contain `MicrosoftGame.config` | `shell:AppsFolder\<family>!<app>` |
| Ubisoft | `HKLM\SOFTWARE\Ubisoft\Launcher\Installs` | `uplay://launch/<id>/0` |
| Battle.net | uninstall entries pointing at Battle.net | `Battle.net.exe --exec="launch <code>"` |
| EA app | uninstall entries + `__Installer\installerdata.xml` | `origin2://game/launch?offerIds=...` |

Cover art, the wide hero art and title logos come from Steam's local cache (`appcache\librarycache`). Steam's own "last played" time (in each `appmanifest_*.acf`) is used too, so recently played games come first. Non-Steam games you added to Steam use the custom art you set in Steam; with only wide art, the tile shows a crop of it with the logo on top.

**Games that came without art** fill in by themselves, with nothing to set up (no account, no key):

1. **The Steam store.** After a scan, each game missing a cover, banner or logo is looked up on Steam's public store, by its Steam app id or by a name that really matches (case, punctuation and ™ ignored; an edition word like Remastered is allowed, a sequel, demo or soundtrack is not). Its library cover, banner and logo come from Steam's image servers. This works for games bought elsewhere too (Epic, EA, non-Steam copies), as long as Steam also sells them.
2. **The game's own icon** on a soft blur of its colors, for games Steam doesn't sell. Square picture icons get rounded corners.

A game's own art always wins; this only fills gaps. It runs in the background after the scan, so startup never waits on it, and art swaps into the tiles in place. What was found is kept in `%LOCALAPPDATA%\GameLauncher\art` (listed in `art.json`); a game Steam doesn't sell is asked about again after two weeks, or at once when you press **Rescan**. Only a clear answer from Steam counts: if the store is busy, refuses or can't be reached, the launcher tries again by itself a few times over the next minutes, and then after the next scan. A picture that is gone from the folder is fetched again on the next start. Downloads are only accepted from Steam's image servers, only as real PNG or JPEG pictures. Console games running in emulators usually aren't on Steam, so they keep their Steam custom art or the icon tile.

The game list is cached in `%LOCALAPPDATA%\GameLauncher\games.json`, so the window shows your games on the first frame and the scan happens in the background. If the app ever crashes, details go to `crash.log` in the same folder. `launcher.log` there keeps a few lines about each start (games loaded, how long the scan took, what art was found, when the window closed) to help find problems; it starts over once it passes 100 KB.

## Building

Needs the .NET 10 SDK and Visual Studio 2026 (or its Build Tools) with the **Desktop development with C++** workload, which Native AOT uses to link.

Open `GameLauncher.slnx` in Visual Studio, pick **x64**, and press F5.

For the fast Native AOT build:

```powershell
dotnet publish src/GameLauncher/GameLauncher.csproj -c Release -r win-x64 -p:Platform=x64 -o publish/win-x64
```

Then run `publish\win-x64\SaladLauncher.exe`. (If `dotnet publish` can't find `vswhere.exe`, run it from the Developer PowerShell for VS.) A copy run from a build folder never updates itself; only the installed launcher does.

## Releasing

Releases are built by GitHub Actions ([release.yml](.github/workflows/release.yml)) with [Velopack](https://velopack.io), which makes the installer and the update packages.

1. Add a section for the new version at the top of [CHANGELOG.md](CHANGELOG.md), like `## [1.1.0] - 2027-01-20`. Its text becomes the release notes.
2. Commit it, then tag the commit and push both:

   ```powershell
   git tag v1.1.0
   git push origin main v1.1.0
   ```

3. The workflow builds the launcher, packs it (with a small delta from the previous release) and publishes the release with `SaladLauncher-win-Setup.exe`. Installed launchers offer the update on their next check.

Versions follow [semantic versioning](https://semver.org). To try updates without GitHub, pack releases into a folder with `vpk pack` and start an installed copy with the environment variable `GAMELAUNCHER_UPDATE_SOURCE` set to that folder.

## Contributing

Bug reports and pull requests are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md) for how the code is laid out, and [docs/DESIGN.md](docs/DESIGN.md) for the design rules the UI keeps to.

## License

[MIT](LICENSE). Salad Launcher is built on the Windows App SDK and .NET (both MIT, by Microsoft) and [Velopack](https://github.com/velopack/velopack) (MIT) for installing and updating. What else is in it, and whose work it is, is in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
