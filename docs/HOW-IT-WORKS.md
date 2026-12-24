# How Salad Launcher works

The [README](../README.md) has the short version. This is the detail behind each feature.

## Playing and searching

- **Jump back in** at the top is the game you played last (from this launcher or from Steam). **Play** starts it.
- **Click a cover** to select it: a **Play** button appears on it, and only that button starts the game. **Enter** or a **double-click** also plays the selected game.
- **Type anywhere** (or press **Ctrl+F**, or click the search circle) to search. The circle grows into a field with a faint "Search" hint. The first match is selected, so **Enter** plays it (the hint on the right names it). **Arrow keys** move the selection, **Esc** clears, and a second **Esc** closes the field.
- The **launcher group** in the middle of the top bar (All, Added, Steam, Xbox, and so on) filters by launcher. While it shows one launcher, the launcher name under each cover is left out, since it would be the same on every tile.
- **Rescan** (or **F5**) looks for newly installed games. A rescan also runs quietly on every start.
- **Messages** at the bottom say what just happened. Errors and warnings stay until you close them; the others leave after a few seconds, but never while the mouse is over them.

## Quick launch

A search box that opens over whatever is on screen, to start a game without opening the launcher first.

- **Ctrl + Alt + G** opens it on the screen the mouse is on. The games you played last are listed with the first one picked, so the shortcut and **Enter** goes back to the last game. Type to search, **Arrow keys** move the pick, **Enter** or a click plays. **Esc**, the shortcut again or a click anywhere else closes it, and what you were doing comes back to the front.
- **What it finds:** names that start with what you typed come first, then names with a word that does, then initials ("gow", "rdr2"), then words in any order, then letters anywhere in the name. Case, accents and punctuation don't matter, and Roman numerals match digits ("gta5" finds Grand Theft Auto V).
- **The tray:** closing the window keeps the launcher in the tray, so the shortcut works, and Turbo and the FPS counter carry on with the game you are playing. Windows may tuck the icon behind the arrow next to the clock. Click it to open the launcher, right-click it for the menu, where **Quit** ends the launcher.
- **Settings:** **Quick launch** in the gear menu. Turn the shortcut off or press it to pick other keys (Ctrl or Alt with another key), choose whether closing keeps the launcher in the tray, and whether it starts there with Windows (off at first). Starting in the tray and console mode's **Start with Windows** replace each other, since only one can happen.
- **One at a time:** opening the launcher while it already runs brings up the one that is running.
- **Cost:** the box is made shortly after the launcher starts and then only shown and hidden, so it is there within two frames of the shortcut. In the tray the launcher only waits to be asked. Windows itself watches for the shortcut and only tells the launcher when it is pressed, so the launcher never sees any other key.
- Over a game in exclusive fullscreen, the box may not show or may minimize the game. Borderless and windowed games are fine.

## Adding, editing and hiding games

- **Add game** (or **Ctrl+N**) adds a game the scanners can't find, like Steam's "Add a Non-Steam Game": pick it from your Start menu or **Browse** to its .exe (a shortcut or a `steam://` link works too), check the name, add launch options if it needs any, and optionally a cover and a banner picture. As you type the name, Steam games with a close name show up with their small pictures (typos are forgiven, so "sons of the forrest" finds Sons Of The Forest); picking one fixes the spelling and takes that game's pictures from Steam by its id. The art is copied into the launcher's folder, so moving the original doesn't break the tile. Added games show under **Added** in the launcher group and survive rescans.
- **Edit** (right-click) works on every game. For a game you added it changes everything you picked. For a game a launcher found, it changes only the name, cover and banner (the launcher still says how to start it): your own name and pictures are kept apart from the launcher's in `games.json` (`UserName`, `UserCover`, `UserBanner`), go back on top after every rescan, and **Reset** under a picture, or typing the old name back, returns to the launcher's own.
- **Hide** any game with right-click or the **Delete** key. **Undo** on the message, or **Ctrl+Z** (again for the one before), brings it back. Later, turn on **Show hidden games** in the gear menu: hidden games join the grid, veiled and marked HIDDEN, and right-click > **Show in library** brings one back. Hiding is how you drop a game a scanner finds, since it would come back on the next scan otherwise. **Remove** is only for games you added, and asks first. Nothing on disk is ever deleted.

## Game settings

Right-click a game > **Game settings**. What you pick is kept with the game in `games.json` (`UseTurbo`, `ShowFps`, `UserArguments`) and survives rescans.

- **Turbo** and **FPS counter** are each **Default**, **Always on** or **Always off**. Default follows the Turbo switch and the FPS counter page, and shows what that comes to now. The game's own setting always wins over them, in console mode and quick launch too. Always on counts from the next time the game starts; Always off also works while it runs. Turning the Turbo switch off mid game still ends Turbo for every game. Both follow a game by its folder, so for a game whose folder can't be told apart they are greyed out.
- **Launch options** are passed to the game when this launcher starts the game's program itself: games you added (the same box as in **Edit**; a shortcut or batch file hands them on too) and GOG games (after GOG's own).
- **Other stores** start their games themselves and have their own place for launch options, so the page says so instead of offering a box that would do nothing. For Steam, **Open in Steam** shows the game in your Steam library, where they are under the gear > Properties. Steam's link could carry options, but Steam then asks for permission every time the game starts. For Xbox games the page leaves launch options out.

## Turbo

The switch in the top bar, off by default and remembered. It makes room for a game you start here, and puts everything back when it closes. The first time you turn it on, **Turbo settings** opens; later it's in the gear menu.

- **Power:** switches to the High performance plan (Ultimate Performance if the PC has it), then back to your own plan. If you picked another plan meanwhile, yours stays. It has its own switch in Turbo settings.
- **Windows services:** pauses the ones ticked in Turbo settings, from a fixed list: Search indexing (WSearch), App preloading (SysMain), Telemetry uploads (DiagTrack), Update sharing (Delivery Optimization), and (off by default) Printing. That needs admin rights, so Windows asks once as the game starts; say No and the game starts anyway without that part. A small helper (`SaladLauncher.exe --turbo-services`, no window) pauses them and starts them again when the game closes. Services are only stopped, never disabled, so restarting the PC brings them back too. These services do very little on most PCs (measured on one gaming PC over five days: a fifth of a percent of one core for all five together), so leaving them running costs next to nothing.
- **Slowing down other apps:** the apps that were already open give way to the game: below normal priority, Windows' efficiency mode, and their memory is the first Windows takes back if the game needs it. Nothing is closed or paused, no permission is needed, and the game itself is never touched, so there is nothing for anti cheat to object to. The app in front always runs at its own speed, so switching to your browser mid game feels the same as ever. Windows itself, launchers and stores, voice chat, music, controllers and input, VR, streaming, cooling, drivers, security and anti cheat are left alone. When those apps are quiet it makes no difference; when they are busy (a sync, an update, a build) it matters a lot. In a test with every core kept busy by another program, a stand in game went from 378 to 1034 frames per second, against 1608 with nothing else running.
- **Apps:** closes only the apps you tick in Turbo settings, the way clicking X does, so an app with unsaved work asks and then stays open. Closed apps open again afterwards. Launchers and stores, Discord and other voice chat, security, drivers and their panels, anti cheat, OBS and Windows itself can't be picked.
- **When it ends:** Turbo follows the game by its install folder. The game counts as playing once something from that folder has run for a minute, and Turbo ends a few seconds after nothing from it runs any more. Before that, a quiet folder means the game is still starting: many games start through a small program that hands over to a store launcher and exits (Red Dead Redemption 2 runs PlayRDR2.exe, which opens the Rockstar launcher, which starts the game later), so Turbo waits up to five minutes for the game, or up to fifteen while a store launcher that opened for it is still up. Turning the switch off mid game puts everything back at once. Games whose folder can't be told apart (a whole drive, Program Files) start without Turbo, with a message saying so. `turbo.log` records what Turbo did.
- **Everything goes back, whatever happens:** what to put back is written to `turbo-session.json` before it is changed, and a small guard (`SaladLauncher.exe --turbo-guard`, no window) stands by while a game runs. If you close the launcher mid game, or it updates or crashes, the guard follows the game to its end and puts everything back; a launcher opened again meanwhile takes over. If you shut down, restart or sign out mid game, the power plan and services go back first (closed apps stay closed). After a power cut, the next start of the launcher puts the power plan right, and Windows starts the services by itself.

## Console mode

A full screen home for playing from the couch with a controller. Any controller Windows treats as an Xbox controller works (Xbox controllers over USB, Bluetooth or the wireless adapter, and most PC controllers in their XInput mode). The keyboard and mouse work too.

- **Getting in:** the console button in the top bar, **F11**, or the **Menu** button on a controller while the launcher is in front. **Start with Windows** in the quick menu opens the launcher straight into console mode when you sign in (instead of in the tray, if quick launch was set to that). **Desktop mode** in the quick menu (or **F11**) goes back, to the window size you had.
- **Home:** the games you played last in a row, with a Library tile at the end. The game under the highlight fills the screen with its pictures, with its logo, when you last played it, and **Play** in its own color. Up from the row is the top bar; down is Play.
- **Pictures:** a game's Steam store screenshots (the ones fit for all ages, in the store's order, four at most), each shown for about nine seconds with a slow cross fade to the next. They are asked for the first time you rest on a game for a moment, by its Steam app id (or its name, for games from other stores that Steam also sells), come at 1920 by 1080 or, on screens wider than that, at their full size, and are kept in `%LOCALAPPDATA%\GameLauncher\art\scenes`, so each game is fetched once. Screenshots with black film bars (some games letterbox theirs) are shown enlarged past the bars, so the picture fills the screen. Until they are here, and for games Steam doesn't sell, the game's banner spans the top of the screen. The slideshow waits while a game runs and on the Library page.
- **Music:** stores don't hand out a game's theme, so console mode plays music that is already on your PC. A soundtrack that came with the game (a folder with Soundtrack, OST, Music or BGM in its name, inside the game's folder, like the ones deluxe editions add) or a Steam soundtrack in `steamapps\music` named after the game. From it, one piece: one called main theme, theme, title or menu if there is one, else the one named after the album, else the first that is over about a minute and isn't noise. Every other game, and the Library, get Salad Launcher's own theme: four slow chords in D with a soft bell now and then, in a big room, made by the launcher while it plays (about one percent of one CPU core), so it never repeats exactly. A new piece starts once you rest on a game for a moment and fades in as the last one fades out; the theme just carries on between games that both use it. Music bows out when you press Play, stays off while a game runs or the window is behind another, and **Music** in the quick menu turns it off. What was found is kept in `music.json` for a week.
- **Library:** every game as a cover, A to Z. **LB** and **RB** step through the launchers (All, Steam, Epic and so on).
- **Search:** **Y**, the search button, or just typing on a keyboard. Every game shows at first and the list narrows as you type; names that start with what you typed come first. The on screen keyboard is laid out like a real one; **X** deletes, **Y** types a space, and **Menu** or the check key is Done.
- **Quick menu** (**Menu** button): the time, Turbo, the FPS counter, sounds, music, volume (left and right, in steps of 2), Start with Windows, Desktop mode, and Sleep, Restart and Shut down (each asks first).
- **Turbo** is on for every game started in console mode, whatever the switch says on the desktop (your own setting comes back when you leave), except games set to Always off in Game settings. It switches the power plan, closes your picked apps and slows down the others as usual, but it doesn't pause Windows services there: that needs Windows' permission prompt, which a controller can't answer. When the game closes, the apps open again minimized and console mode comes back to the front, with that game first in the row.
- **The mouse pointer** hides once you use the controller (or open console mode with it): it goes to the bottom right corner of the screen, out of sight, since the launcher can't reliably hide it in place over the console screen. It comes back from there when you move the mouse a little, click or scroll. After a game started with the controller it stays hidden.
- **The top bar** shows Home and Library, search and the quick menu, a green mark while Turbo is on, the controller's battery (when it has one), and the time.
- **Speed:** console mode is built the first time you open it (about 80 ms), costs nothing until then, and opens again in about 35 ms. The controller is read 60 times a second only while console mode is in front; on the desktop, ten times a second, only to notice Menu.

| Controller | Keyboard | Does |
|---|---|---|
| D-pad or left stick | Arrow keys | Move the highlight |
| A | Enter or Space | Play, pick |
| B | Esc or Backspace | Back |
| LB / RB | Page Up / Page Down | Home and Library, or the launcher filter in the library |
| LT / RT | | Home / Library |
| View | | Switch between Home and Library |
| Y | Type anything | Search |
| Menu | F10 or the menu key | Quick menu |
| | F11 | Leave console mode |

## FPS counter

Gear menu > **FPS counter**, off by default. It shows how many frames per second a game you start here draws, as a small number in the corner you pick. It shows only while that game is the window in front, and clicks go straight through it.

- It works for games in a window or a borderless window. In exclusive fullscreen Windows lets nothing draw over the game, so pick borderless to see it.
- Frames are counted from Windows' own event tracing, the way PresentMon does it, so nothing is injected into the game and anti cheat has nothing to object to.
- When the game closes, `launcher.log` gets a line with its average FPS, its 1% low (99 of 100 frames were at least this fast) and whether Turbo was on, counting only the time it was on screen. Play the same part of a game with Turbo on and off to see what it does for you.
- Reading those events needs your Windows account in the **Performance Log Users** group. If it isn't, the FPS counter page has a **Continue** button that asks Windows once (an admin prompt) to add it, and the counter works from your next sign in.
- On graphics cards without spare overlay planes, any window over a borderless game (this counter, Game Bar widgets) can make Windows compose the game with the desktop instead of handing it straight to the screen, which costs a little latency. Turn the counter off if that matters to you.
