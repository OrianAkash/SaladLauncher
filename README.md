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

The installer isn't code signed yet, so Windows SmartScreen may say it "protected your PC". Choose **More info**, then **Run anyway**. Code signing is in process: see the [code signing policy](#code-signing-policy).

Needs Windows 10 (version 2004 or later) or Windows 11, 64 bit. The launcher only goes online for game pictures from Steam and for its own updates: see the [privacy policy](PRIVACY.md).

### Updates

The installed launcher checks the [Releases](https://github.com/OrianAkash/SaladLauncher/releases) page by itself, in the background, a few seconds after it opens and every few hours while it stays open. A new version downloads quietly (usually only the changed parts), then an **Update** button appears in the top bar. Press it, or **Restart** on the message, and the launcher restarts into the new version in a couple of seconds. Nothing installs until you say so. You can also use **Check for updates** in the gear menu.

### Uninstall

**Settings > Apps > Installed apps > Salad Launcher > Uninstall.** Your library, edits and art in `%LOCALAPPDATA%\GameLauncher` are kept, so a reinstall picks up where you left off. Delete that folder too to remove everything.

## Using it

- **Jump back in** at the top is the game you played last (from this launcher or from Steam). **Play** starts it.
- **Click a cover** to select it: a **Play** button appears on it, and only that button starts the game. **Enter** or a **double-click** also plays the selected game.
- **Type anywhere** (or press **Ctrl+F**, or click the search circle) to search. The circle grows into a field (it springs open on a click; from the keyboard it is just there), with a faint "Search" hint. The first match is selected, so **Enter** plays it (the hint on the right names it). **Arrow keys** move the selection, **Esc** clears, and a second **Esc** closes the field.
- **Right-click** a cover for Play, Open install folder, Edit, Hide, and (for games you added) Remove.
- **Add game** (or **Ctrl+N**) adds a game the scanners can't find, like Steam's "Add a Non-Steam Game": pick it from your Start menu or **Browse** to its .exe (a shortcut or a `steam://` link works too), check the name, add launch options if it needs any, and optionally a cover and a banner picture. As you type the name, Steam games with a close name show up with their small pictures (typos are forgiven, so "sons of the forrest" finds Sons Of The Forest); picking one fixes the spelling and takes that game's pictures from Steam by its id, whatever the name says. The art is copied into the launcher's folder, so moving the original doesn't break the tile. Added games show under **Added** in the launcher group and survive rescans.
- **Edit** (right-click) works on every game. For a game you added it changes everything you picked. For a game a launcher found, it changes only the name, cover and banner (the launcher still says how to start it): your own name and pictures are kept apart from the launcher's in `games.json` (`UserName`, `UserCover`, `UserBanner`), go back on top after every rescan, and **Reset** under a picture, or typing the old name back, returns to the launcher's own. Your pictures are copied into the launcher's art folder, like added games' art.
- **Hide** any game with right-click or the **Delete** key. **Undo** on the message, or **Ctrl+Z** (again for the one before), brings it back. Later, turn on **Show hidden games** in the gear menu: hidden games join the grid, veiled and marked HIDDEN, and right-click > **Show in library** brings one back. Hiding is how you drop a game a scanner finds, since it would come back on the next scan otherwise. **Remove** is only for games you added, and asks first. Nothing on disk is ever deleted.
- The **launcher group** in the middle of the top bar (All, Added, Steam, Xbox, and so on) filters by launcher. While it shows one launcher, the launcher name under each cover is left out, since it would be the same on every tile.
- **Rescan** (or **F5**) looks for newly installed games. A rescan also runs quietly on every start.
- **Turbo** (the switch in the top bar: a glass capsule like search and the launcher group, with a glass ball inside carrying a controller; on, the capsule lights up green from inside and the ball turns white. Off by default and remembered; clicking it on, the ball strains to get across for about a second as if squeezing out more performance, then slams into the end as the light swells and settles, while the keyboard and "Animation effects" off just snap it) makes room for a game you start here, and puts everything back when it closes:
  - **Power:** switches to the High performance plan (Ultimate Performance if the PC has it), then back to your own plan. If you picked another plan meanwhile, yours stays. It has its own switch in Turbo settings.
  - **Windows services:** pauses the ones ticked in Turbo settings, from a fixed list: Search indexing (WSearch), App preloading (SysMain), Telemetry uploads (DiagTrack), Update sharing (Delivery Optimization), and (off by default) Printing. That needs admin rights, so Windows asks once as the game starts; say No and the game starts anyway without that part. A small helper (`SaladLauncher.exe --turbo-services`, no window) pauses them and starts them again when the game closes. Services are only stopped, never disabled, so restarting the PC brings them back too.
  - **Apps:** closes only the apps you tick in Turbo settings, the way clicking X does, so an app with unsaved work asks and then stays open. Closed apps open again afterwards. Launchers and stores, Discord and other voice chat, security, drivers and their panels, anti cheat, OBS, Claude and Windows itself can't be picked.
  - **When it ends:** Turbo follows the game by its install folder. The game counts as playing once something from that folder has run for a minute, and Turbo ends a few seconds after nothing from it runs any more. Before that, a quiet folder means the game is still starting: many games start through a small program that hands over to a store launcher and exits (Red Dead Redemption 2 runs PlayRDR2.exe, which opens the Rockstar launcher, which starts the game later), so Turbo waits up to five minutes for the game, or up to fifteen while a store launcher that opened for it (Steam, Rockstar, EA, Ubisoft, Battle.net, Epic, GOG) is still up, and only then gives up (`Services/GameWatch.cs`). Turning the switch off mid game puts everything back at once. What to put back is written to `turbo-session.json` first, so if the launcher crashes the next start puts it right, and the helper restarts the services by itself. Games whose folder can't be told apart (a whole drive, Program Files) start without Turbo, with a message saying so. `turbo.log` records what Turbo did.
  - The first time you turn it on, **Turbo settings** opens: grouped rows with a switch each (power plan, services to pause, apps to close), in Segoe UI Variable like Windows settings. Later it's in the gear menu.
- **FPS counter** (gear menu > **FPS counter**, off by default) shows how many frames per second a game you start here draws, as a small number in the corner you pick: top left, top right, bottom left or bottom right of the game's picture. Each change applies at once. It shows only while that game is the window in front, and clicks go straight through it. It works for games in a window or a borderless window; in exclusive fullscreen Windows lets nothing draw over the game, so pick borderless to see it. Frames are counted from Windows' own event tracing, the way PresentMon does it, so nothing is injected into the game and anti cheat has nothing to object to.
  - Reading those events needs your Windows account in the **Performance Log Users** group. If it isn't, the FPS counter page has a **Continue** button that asks Windows once (an admin prompt) to add it, and the counter works from your next sign in.
  - On graphics cards without spare overlay planes, any window over a borderless game (this counter, Game Bar widgets) can make Windows compose the game with the desktop instead of handing it straight to the screen, which costs a little latency. Turn the counter off if that matters to you.
- The **gear** menu turns off "minimize after launching", turns on "Show hidden games", opens Turbo settings and FPS counter settings, and checks for updates (in the installed launcher).
- **Messages** at the bottom say what just happened. Errors and warnings stay until you close them; the others leave after a few seconds, but never while the mouse is over them. Each has a close button.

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

A game's own art always wins; this only fills gaps. It runs in the background after the scan, so startup never waits on it, and art swaps into the tiles in place. What was found is kept in `%LOCALAPPDATA%\GameLauncher\art` (listed in `art.json`); a game Steam doesn't sell is asked about again after two weeks, or at once when you press **Rescan**. Only a clear answer from Steam counts: if the store is busy, refuses or can't be reached, the game is simply tried again next time. Downloads are only accepted from Steam's image servers, only as real PNG or JPEG pictures, and offline the launcher simply tries again after the next scan. Console games running in emulators usually aren't on Steam, so they keep their Steam custom art or the icon tile.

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

## Code signing policy

Code signing is in process: Salad Launcher has applied to [SignPath Foundation](https://signpath.org) for free code signing through [SignPath.io](https://signpath.io). Until that is approved, releases are not signed.

- Committers and reviewers: [OrianAkash](https://github.com/OrianAkash)
- Approvers: [OrianAkash](https://github.com/OrianAkash)

Every release is built from the source in this repository by GitHub Actions on GitHub's own runners ([release.yml](.github/workflows/release.yml)), and once signing starts, each release will be approved by hand before it is signed. Only Salad Launcher's own files will be signed with this certificate. Pull requests from anyone outside the team are reviewed before they are merged.

Privacy: this program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it, except the two requests the [privacy policy](PRIVACY.md) describes (game pictures from Steam's store and update checks on GitHub).
## Contributing

Bug reports and pull requests are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md) for how the code is laid out, and [docs/DESIGN.md](docs/DESIGN.md) for the design rules the UI keeps to.

## License

[MIT](LICENSE). Salad Launcher is built on the Windows App SDK and .NET (both MIT, by Microsoft) and [Velopack](https://github.com/velopack/velopack) (MIT) for installing and updating.
