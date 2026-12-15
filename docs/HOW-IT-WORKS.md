# How Salad Launcher works

The [README](../README.md) has the short version. This is the detail behind each feature.

## Playing and searching

- **Jump back in** at the top is the game you played last (from this launcher or from Steam). **Play** starts it.
- **Click a cover** to select it: a **Play** button appears on it, and only that button starts the game. **Enter** or a **double-click** also plays the selected game.
- **Type anywhere** (or press **Ctrl+F**, or click the search circle) to search. The circle grows into a field with a faint "Search" hint. The first match is selected, so **Enter** plays it (the hint on the right names it). **Arrow keys** move the selection, **Esc** clears, and a second **Esc** closes the field.
- The **launcher group** in the middle of the top bar (All, Added, Steam, Xbox, and so on) filters by launcher. While it shows one launcher, the launcher name under each cover is left out, since it would be the same on every tile.
- **Rescan** (or **F5**) looks for newly installed games. A rescan also runs quietly on every start.
- **Messages** at the bottom say what just happened. Errors and warnings stay until you close them; the others leave after a few seconds, but never while the mouse is over them.

## Adding, editing and hiding games

- **Add game** (or **Ctrl+N**) adds a game the scanners can't find, like Steam's "Add a Non-Steam Game": pick it from your Start menu or **Browse** to its .exe (a shortcut or a `steam://` link works too), check the name, add launch options if it needs any, and optionally a cover and a banner picture. As you type the name, Steam games with a close name show up with their small pictures (typos are forgiven, so "sons of the forrest" finds Sons Of The Forest); picking one fixes the spelling and takes that game's pictures from Steam by its id. The art is copied into the launcher's folder, so moving the original doesn't break the tile. Added games show under **Added** in the launcher group and survive rescans.
- **Edit** (right-click) works on every game. For a game you added it changes everything you picked. For a game a launcher found, it changes only the name, cover and banner (the launcher still says how to start it): your own name and pictures are kept apart from the launcher's in `games.json` (`UserName`, `UserCover`, `UserBanner`), go back on top after every rescan, and **Reset** under a picture, or typing the old name back, returns to the launcher's own.
- **Hide** any game with right-click or the **Delete** key. **Undo** on the message, or **Ctrl+Z** (again for the one before), brings it back. Later, turn on **Show hidden games** in the gear menu: hidden games join the grid, veiled and marked HIDDEN, and right-click > **Show in library** brings one back. Hiding is how you drop a game a scanner finds, since it would come back on the next scan otherwise. **Remove** is only for games you added, and asks first. Nothing on disk is ever deleted.

## Turbo

The switch in the top bar, off by default and remembered. It makes room for a game you start here, and puts everything back when it closes. The first time you turn it on, **Turbo settings** opens; later it's in the gear menu.

- **Power:** switches to the High performance plan (Ultimate Performance if the PC has it), then back to your own plan. If you picked another plan meanwhile, yours stays. It has its own switch in Turbo settings.
- **Windows services:** pauses the ones ticked in Turbo settings, from a fixed list: Search indexing (WSearch), App preloading (SysMain), Telemetry uploads (DiagTrack), Update sharing (Delivery Optimization), and (off by default) Printing. That needs admin rights, so Windows asks once as the game starts; say No and the game starts anyway without that part. A small helper (`SaladLauncher.exe --turbo-services`, no window) pauses them and starts them again when the game closes. Services are only stopped, never disabled, so restarting the PC brings them back too.
- **Apps:** closes only the apps you tick in Turbo settings, the way clicking X does, so an app with unsaved work asks and then stays open. Closed apps open again afterwards. Launchers and stores, Discord and other voice chat, security, drivers and their panels, anti cheat, OBS and Windows itself can't be picked.
- **When it ends:** Turbo follows the game by its install folder. The game counts as playing once something from that folder has run for a minute, and Turbo ends a few seconds after nothing from it runs any more. Before that, a quiet folder means the game is still starting: many games start through a small program that hands over to a store launcher and exits (Red Dead Redemption 2 runs PlayRDR2.exe, which opens the Rockstar launcher, which starts the game later), so Turbo waits up to five minutes for the game, or up to fifteen while a store launcher that opened for it is still up. Turning the switch off mid game puts everything back at once. What to put back is written to `turbo-session.json` first, so if the launcher crashes the next start puts it right. Games whose folder can't be told apart (a whole drive, Program Files) start without Turbo, with a message saying so. `turbo.log` records what Turbo did.

## FPS counter

Gear menu > **FPS counter**, off by default. It shows how many frames per second a game you start here draws, as a small number in the corner you pick. It shows only while that game is the window in front, and clicks go straight through it.

- It works for games in a window or a borderless window. In exclusive fullscreen Windows lets nothing draw over the game, so pick borderless to see it.
- Frames are counted from Windows' own event tracing, the way PresentMon does it, so nothing is injected into the game and anti cheat has nothing to object to.
- Reading those events needs your Windows account in the **Performance Log Users** group. If it isn't, the FPS counter page has a **Continue** button that asks Windows once (an admin prompt) to add it, and the counter works from your next sign in.
- On graphics cards without spare overlay planes, any window over a borderless game (this counter, Game Bar widgets) can make Windows compose the game with the desktop instead of handing it straight to the screen, which costs a little latency. Turn the counter off if that matters to you.
