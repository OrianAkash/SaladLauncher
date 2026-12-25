# Contributing

Thanks for helping. Bug reports and pull requests are both welcome.

## Reporting a bug

Open an [issue](https://github.com/OrianAkash/SaladLauncher/issues/new/choose) and say what you did, what you expected and what happened. `%LOCALAPPDATA%\GameLauncher\launcher.log` (and `crash.log`, if there is one) usually show what went wrong: attach them, after checking they hold nothing you'd rather keep private (they list your games and their folders).

## Making a change

1. Fork the repo and make a branch from `main`.
2. Build and try your change in the Native AOT build (see [Building](README.md#building)): some things only break under AOT, and the Build workflow checks every pull request with it.
3. Keep to the [design rules](docs/DESIGN.md), and add a line under `## [Unreleased]` in [CHANGELOG.md](CHANGELOG.md).
4. Open a pull request that says what changed and why.

## Notes for changing the code

- Stack: C# / .NET 10, WinUI 3 (Windows App SDK 1.8, unpackaged, self-contained), Native AOT on publish.
- Each launcher is one `IGameScanner` in `src/GameLauncher/Scanners`. Add a class and list it in `GameLibrary.Scanners`.
- Anything handed to XAML must be AOT friendly: use `x:Bind` (not `{Binding}`) and keep the grid's source as `GameCollection`. A plain `List<Game>` or `ObservableCollection<Game>` crashes under Native AOT.
- Keep tiles light: searching, filtering and scrolling cost mostly the grid making and filling tiles. The right-click menu is one shared `TileMenu` that reads the game from the tile it opened on, and the Play button, its shade and the printed name are made with `x:Load` only on the tiles that show them. Don't put a menu per tile or always-made hidden parts back into the tile template.
- Searching hands the grid a whole new `GameCollection` on purpose: changing the list in place would bring the grid's add and remove animations.
- Turbo's watch (every 2 s) lists processes with `K32EnumProcesses` and reads each path, instead of `Process.GetProcesses`: the same list for far less memory churn.
- Turbo's rule is that everything goes back, whatever happens to the launcher. Write what to put back into `TurboSession` before changing it, put it back in `Turbo.PutBack`, and change the session only through `Turbo.Change`: the launcher, its guard (`--turbo-guard`) and the services helper all use that file. `Services/OtherApps.cs` slows the other apps and never touches the game. Both helpers run on `Services/HelperLoop.cs`, whose hidden window is how they hear Windows shutting down.
- The FPS counter is `Services/FrameCounter.cs` (one real time event tracing session per launcher, named after its process id, with only the DXGI, D3D9 and graphics kernel present events enabled), `Services/FrameOverlay.cs` (a plain Win32 layered window drawn with GDI, so the UI thread does nothing for it) and `Services/FrameRate.cs` (settings, the permission helper `SaladLauncher.exe --fps-access`, and the thread that follows the game like Turbo does). Nothing of it runs until a game starts with the counter on. A session left by a crashed launcher is stopped ten seconds after the next start. Never inject anything into games.
- A game's own settings are on `Game` (`UseTurbo`, `ShowFps`, `UserArguments`; null means Default), picked in `GameDialog` and put on the game by `MainWindow.Library.cs`. Anything new you keep per game has to be copied in `Game.TakeEdits`, or a rescan drops it. `GameLibrary.LaunchOptionsOf` says who a game's launch options are up to.
- Quick launch is `QuickWindow` (the search box), `QuickDialog` (its settings), `Services/QuickSearch.cs` (the matching, with no UI in it, so it is easy to test alone), `Services/Tray.cs` (the icon, its menu and the shortcut, on a hidden window) and `MainWindow.Quick.cs`, which ties them together. The box is a second window: anything that ends the launcher has to go through `Quit`, or closing the main window leaves the process running.
- The main window can be hidden, or never shown at all (`--tray`, how it starts with Windows). Work for every start goes through `AtStart`, not `Loaded`, and must neither focus anything (that pulls the hidden window in front of the app in use) nor need the taskbar (Explorer can still be starting).
- `Services/OneCopy.cs` keeps one launcher per exe path, so a build you are testing runs next to the installed one. It hands over before any UI loads.
- Try out builds on a library of their own: set the environment variable `GAMELAUNCHER_DATA` to an empty folder (or one with a copy of `games.json`), and nothing in `%LOCALAPPDATA%\GameLauncher` is read or changed.
- Console mode can be tested without a controller. With `GAMELAUNCHER_PADKEYS=1` the keyboard counts as one, and `GAMELAUNCHER_TESTPAD` names a file to read the controller from. With either set, no real game starts: only programs in the folder `GAMELAUNCHER_PLAYONLY` names do. `GAMELAUNCHER_POWER_DRYRUN=1` keeps everything that changes the PC a dry run (sleep, shut down, volume, sound output, HDR, starting with Windows), `GAMELAUNCHER_QUIET_DRYRUN=1` does so for notifications and `GAMELAUNCHER_TURBO_DRYRUN=1` for Turbo. `GAMELAUNCHER_IDLE_SECONDS` and `GAMELAUNCHER_SLEEP_SECONDS` shorten the waits, `GAMELAUNCHER_MEDIA_ONLY` names the one app whose music is seen, `GAMELAUNCHER_STORES` is a folder with stand ins for the stores' achievement files, and `GAMELAUNCHER_UPDATE_SOURCE` a folder with releases to update from.
- `Services/ArtLibrary.cs` fills in missing art, `MainWindow.Art.cs` decides when. A game counts as asked (`ArtRecord.AskedOn`) only when Steam answered everything about it, and records are changed through `Update`, which reads `art.json` again first, since another launcher may have written to it. Delete a picture only through the record that names it: a sweep of the art folder for files `art.json` doesn't list once deleted pictures that belonged to another copy of the launcher.
- Updates are `Services/Updater.cs` (Velopack, GitHub Releases) and `MainWindow.Update.cs` (the Update button, toast and menu item). Nothing about updates may run before the first frame: `Program.Main` only handles the installer's own start arguments and sets the taskbar id; the rest runs on the thread pool ten seconds later.
- The app is called Salad Launcher and its exe is `SaladLauncher.exe`, but the code, project and data folder (`%LOCALAPPDATA%\GameLauncher`) keep the GameLauncher name, so libraries from before the rename carry over. Never use `GameLauncher` as the Velopack package id: its install folder would land on top of the data folder.
