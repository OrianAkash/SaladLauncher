# Changelog

All notable changes to Salad Launcher are written here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [semantic versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.12.2] - 2027-01-02

### Fixed

- Console mode: after a game started, the controller sometimes kept moving the home screen behind it instead of playing the game. The launcher now checks which window is really in front, and hands the front to the game that is on screen.
- Console mode: pressing the Home button in a game that keeps itself on top of everything gave the controller to a home screen nobody could see. The home screen now comes over such a game too.

## [1.12.1] - 2026-12-31

### Changed

- Console mode: how long you played a game is in its own pill at the bottom right of the home screen. Over Play it only says when you last played.

## [1.12.0] - 2026-12-31

### Added

- One settings page behind the gear, for the window, quick launch, Turbo, the FPS counter and console mode. **When Windows starts** is now one choice: nothing, wait in the tray, or console mode. It is the same one in console mode's settings, so the two can't undo each other any more.
- Search finds games in the window and in console mode the way quick launch does: "rdr2", "ff7" and "spiderman" work. A game you hid is offered when nothing else matches.
- Newly installed games show up on console mode's home screen, second in the row and marked NEW, until you play them or two weeks pass.
- The game that is open has a play mark on its cover, and the banner says Playing now.
- Favorites have a star on the desktop too, and come right after the game you played last. Right-click a game to add it.
- The total time played is next to when you last played, in the banner and on console mode's home screen.
- The window opens where you left it, at the size you gave it.
- Console mode: the Turbo switch in the top bar can be flipped with the controller, **A** on Volume mutes, and down from Play opens the game's page.

### Changed

- Console mode's text is larger, so menus, settings and achievements read from the couch.
- Console mode's covers fade back after five seconds without a press, so they don't cover the picture. The cover you passed stays faintly at the edge, and **B** goes back to the first game.
- Console mode's library remembers where you were, names the game you are on, keeps its row in the middle of the screen and opens with all covers there. Home and Library fade over.
- The quick menu goes round from top to bottom, so Power is one press away, and the question before Sleep starts on Sleep.
- The idle screen also comes over an open menu, a question or the keyboard.
- Logos made for a white page are drawn in white, and logos with empty borders are as large as the others and line up with Play.
- The banner shows more of the top of its picture, so heads aren't cut off, and keeps its own game's color on Play.
- Games you added no longer say ADDED under their cover. Their filter is called Other and comes last.
- In the top bar Console has its name and Rescan is an icon. Rescan says which games are new.
- **Add game** starts on the list of programs, the round button after Play in console mode says More, and the sound list leaves out Steam's two devices for streaming.

### Fixed

- Going from one launcher's games back to All no longer shows the banner without its picture and logo for a moment.
- Typing in the search field no longer makes the covers and the background blink.
- Hiding a game or a rescan keeps your place in the list instead of going back to the top.
- Messages about a game you started, such as a missing permission for the FPS counter, wait until you are back instead of going away with the window. A game that could not start offers Edit and Rescan.
- **Esc** in Edit game closes it instead of emptying the name.
- Down goes to the first cover even when none is picked.
- Console mode: moving quickly along the row no longer flashes dark, the Library tile no longer turns the screen black, and covers always settle next to the highlight.
- Console mode: the clock, the round buttons and the Library tile can be read on bright pictures.

## [1.11.0] - 2026-12-30

### Added

- Turbo can close apps from the Microsoft Store, like iCloud and TranslucentTB, and opens them again after the game. Claude can be picked too. What it is working on stops while you play.
- Turbo settings shows the tray apps it never closes as well, greyed out with the reason, and which game launchers are open.

### Fixed

- The app icons in Turbo settings are there the first time you open it. Before, some stayed blank.

## [1.10.0] - 2026-12-30

### Added

- Turbo closes the game launchers your game doesn't need, and starts them again when the game closes, back in the tray. The launcher your game runs through stays open, and so does one that is downloading or updating, or that has a game running. It is on by itself while Turbo is on. **Other game launchers** in Turbo settings turns it off.
- Turbo can close apps that are only in the tray. They are in the list in Turbo settings now, next to the open apps, and come back to the tray after the game.

### Changed

- Apps and launchers that come back after a game in console mode stay behind its screen.

### Fixed

- Turbo settings scrolls. Before, the apps at the end of a long list were out of reach.

## [1.9.0] - 2026-12-28

### Added

- **Start in Console Mode** in the gear menu, and in the settings of console mode's quick menu. With it on, the launcher opens straight into console mode, also when you open it from the tray. Off until you turn it on.
- Many more games play their own music in console mode. Until now a game needed a soundtrack folder with music files in it. Now the launcher also finds the theme or title music inside the game's own files: FMOD sound banks, Unity games, Telltale's games, the home screen sound a PlayStation game brings, and Minecraft's menu music. It finds a soundtrack next to the game's folder as well. There is nothing to set up, and nothing is copied, changed or downloaded: the piece is read from the game while it plays. When a game's files don't say clearly which piece is its theme, it keeps Salad Launcher's own.

### Changed

- Every game's music in console mode is as loud as Salad Launcher's own theme, from its first seconds on. Before, soundtracks played at one fixed volume, so one with a quiet beginning was hard to hear. The launcher now listens a few seconds ahead and turns each piece up or down as it plays, so there is no volume to set per game.

### Fixed

- **Minimize after launching a game** in the gear menu stays the way you set it. Before, it was on again every time the launcher started.
- A launcher that starts straight in console mode no longer shows a small window for a moment first.

## [1.8.0] - 2026-12-28

### Added

- When a game's launcher or a store shows a window that can only be clicked, the controller is a mouse in it: the left stick moves the pointer, **A** clicks and drags, and the right stick scrolls. That goes for a window that comes up while a game starts, and for a message right after a game closed, such as a store asking which save to keep.
- **Look for new games** in the settings of console mode's quick menu. Console mode also looks by itself when it opens, so a game you just installed shows up without going to the desktop.

### Changed

- The picture stays up while a game's own launcher gets it ready, such as building shaders. The first start with this version still shows that window. If it goes by itself, it stays behind the picture from then on, with a line that says the game is still getting ready. When it takes clearly longer than it did, or once you clicked something in it, it shows as before.
- Restart and Shut down in console mode close the open game first and no longer wait forever for an app that refuses to close. The question says that anything not saved is lost.
- Console mode's music fades out after 15 minutes without a press and comes back with the next one.

### Fixed

- Errors and warnings in console mode are large enough to read from the couch, close with any button and leave by themselves. Before, only the mouse could close them, and the idle screen never came while one was up.
- A game that doesn't start, or closes again before it was on screen, now says so in console mode and offers to try again. If you go back with **B** while a game is starting and it opens after all, **Resume** and **Close game** are there for it, and a second game isn't started on top of it.
- **Close and play** in console mode could bring the launcher over the new game when Turbo was set to Always off for it.
- Pressing **F11** twice quickly no longer leaves an empty screen.

## [1.7.1] - 2026-12-28

### Fixed

- Console mode uses much less graphics memory, above all while a game runs. Before, Task Manager's "Dedicated GPU memory" for the launcher grew with every game you moved past and could pass 900 MB. About half of that was really in use, and the rest was memory already given back that Windows kept counting. Now it stays about the same however long you look around, and most of what the launcher's window needs goes to the game while you play.

## [1.7.0] - 2026-12-25

### Added

- The Xbox button, or the PS button on a PlayStation controller, brings console mode's home screen up over a game while the game stays open. **Resume** goes back into it and **Close game** closes it (it asks first). From there you can also change the volume, look through your library or put the PC to sleep. Playing another game asks to close the open one first. A game you started somewhere else is found too. Some games keep listening to the controller while you're on the home screen, so pause first.
- PlayStation controllers work in console mode, by cable or Bluetooth, without another program: DualSense, DualSense Edge and DualShock 4. The on screen keyboard shows the buttons of the controller you hold. This was built without a real PlayStation controller at hand, so please open an issue if yours does something odd.
- Your controller gives a short, light tick when you reach the end of a row in console mode, and a longer one when a game starts. **Vibration** in the quick menu's settings turns it off.
- Every game has a page of its own in console mode: press **X** on it, or the round button next to Play. It shows how long you played it, and you can make it a favorite, set Turbo and the FPS counter for it, pick another cover or banner, or hide it, all with the controller. Hidden games come back from **Hidden games** in the quick menu's settings.
- Hours played. Games you start from Salad Launcher are timed, and what Steam and Epic already counted is read from their files on your PC.
- Favorites come right after the game you played last in console mode's home row. Add one on its page there, or with a right click on the desktop.
- Achievements in console mode, for all your games in one place (**Achievements** in the quick menu) and for each game (the trophy next to Play). They come from what Steam, Ubisoft Connect, GOG Galaxy, the EA app and the Xbox app keep on your PC. Epic Games and Battle.net keep nothing there, so theirs can't be shown.
- A soft shine glides over the cover you're on in console mode, from the top left corner to the bottom right one, in the home row and in the library.
- Console mode opens with a short animation and a sound of its own, the first time after the launcher started. Any button skips it, and **Startup animation** turns it off.
- After two minutes without a press, console mode's menus fade away and leave your games' pictures, a clock and the music. Any button brings them back. **Idle screen** turns it off.
- **Sleep when idle** in console mode puts the PC to sleep after 15 minutes to 2 hours without a press, with a minute's notice. It is off until you pick a time, and it waits while a game is open or something else keeps the PC awake, such as a film or a download.
- The quick menu shows the music another app plays, such as Spotify, with play, pause, next and previous. Console mode's own music makes room for it.
- The quick menu picks where the sound goes (headphones, speakers, the TV) and turns HDR on and off, if your screen has it.
- Console mode shows when a new version is ready and updates to it: the launcher closes and comes back into console mode.

### Changed

- Sounds, Music and Start with Windows moved into **Settings** in console mode's quick menu.

### Fixed

- Some Steam games show one empty frame and then load, such as Death Stranding 2 and Phantom Blade Zero, which left you with a black screen for seconds when you started them in console mode. The game's picture now stays until frames keep coming, as it already did for games from other stores.

## [1.6.1] - 2026-12-25

### Fixed

- Console mode's backgrounds are as sharp as your screen. The picture of the game console mode opens on was loaded before the screen had a size, so it came out at 1280 pixels wide and stayed that way, which looked blocky on a larger screen, most of all with a 4K picture of your own. And a picture larger than the screen, such as a 4K one, is now shrunk to it with a high quality filter, which keeps more of its fine detail.
- Going from one game to the next in console mode, a banner no longer shows over the top of the picture before it while that picture's bottom half stays: the whole screen changes in one fade.

## [1.6.0] - 2026-12-24

### Added

- Starting a game in console mode looks like it does on a console. The row clears away, the game's picture and logo fill the screen with a small ring under them, and the game comes up out of black once it really draws. The windows in between (Steam's, the taskbar, the game's own empty first one) stay behind the picture. If a store asks something, or the game has a launcher of its own, that shows over the picture so you can answer it. EA's banner, the EA app and Epic's updates stay behind the picture, and when Epic asks which save to use, the start carries on by itself once you picked. Press B to go back to the row.
- Quitting a game takes you straight back to console mode, which fades up out of black. It used to take a few seconds, or minutes after a very short game, and the EA app or another store's launcher could be in front until then.
- No Windows notifications while console mode is open, also while a game you started from it runs. They wait in the notification center, and your own setting comes back when you leave console mode or close the launcher, also after a crash, a restart or a power cut. Alarms still sound.

### Changed

- In console mode, the dark and the colors at the bottom are much lighter for games whose pictures fill the screen, so you see more of the picture.
- Steam games started from console mode no longer open Steam's "Launching" window (games you added to Steam yourself still do, behind the picture).
- While a game is starting in console mode, pressing A again no longer starts it a second time.

## [1.5.1] - 2026-12-24

### Fixed

- In console mode the mouse pointer now really goes away while you use the controller. Windows kept drawing it over the console screen whatever the launcher asked, so it now moves to the bottom right corner of the screen, out of sight, and comes back from there when you move the mouse, click or scroll.

## [1.5.0] - 2026-12-24

### Added

- Console mode looks and sounds more like a console's home screen. The game you're on fills the screen with its Steam store screenshots, one after another (fetched the first time you rest on it, then kept), sharp up to 4K; a game Steam doesn't sell keeps its banner. Its own music plays when a soundtrack came with it on your PC, in the game's folder or in Steam's soundtrack folder, and every other game gets Salad Launcher's own calm theme, made by the launcher as it plays (no download, nothing borrowed). Music fades from game to game, stops while a game runs, and has its own switch in the quick menu.

### Fixed

- Covers the launcher found on Steam no longer stay missing after it opens until you press Rescan. A cover that is gone from the disk is fetched again by itself, and so is one that failed to download.
- When Steam can't be reached as the launcher starts, it tries again by itself after a few seconds, then half a minute, then three minutes.
- One game Steam fails to answer for no longer keeps the others from getting their covers, and pressing Rescan while covers are still being fetched is no longer ignored.
- Two launchers open at once no longer delete each other's pictures.
- In console mode the mouse pointer now reliably hides while you use the controller, also right after opening console mode with it and after a game you started with it, and comes back when you move the mouse, click or scroll.

## [1.4.0] - 2026-12-24

### Added

- Game settings: right click a game to give it its own Turbo and FPS counter setting (Default, Always on or Always off), whatever the switch and the FPS counter page say. A game set to Always off stays without Turbo in console mode too, and turning either off while the game runs works at once.
- Launch options on the same page, for games you added yourself and GOG games. For other stores it says where that store keeps them, with a button that opens the game in Steam.

## [1.3.0] - 2026-12-24

### Added

- Quick launch: press Ctrl + Alt + G anywhere, type a few letters of a game and press Enter to play it. The game you played last is already picked, so the shortcut and Enter goes straight back to it. Initials and numbers work too: "rdr2", "gta5" or "gow". Pick another shortcut in the gear menu under Quick launch.
- The launcher stays in the tray when you close its window, so the shortcut keeps working. Click its icon to open it, or right click it to quit. It can also start there with Windows. Both are in the gear menu under Quick launch.

### Changed

- Only one launcher runs at a time: opening it again brings up the one already running.
- A game that can't be started now says why in Windows' own words, without file paths around it.

## [1.2.0] - 2026-12-23

### Added

- Console mode: a full screen home for playing with a controller, opened with the console button, F11 or the controller's Menu button. Your latest games in a row over their art, the whole library with launcher filters, search with an on screen keyboard, and a quick menu with Turbo, the FPS counter, sounds, volume, Start with Windows, Sleep, Restart and Shut down. Turbo is on for every game started there (without pausing services, so no permission prompt), and console mode comes back to the front when the game closes.
- Turbo slows down the other apps you have open while a game runs, so the game goes first when the CPU is busy. Music, voice chat and any app you switch to keep their full speed, no permission is needed, and it works in console mode too. It has its own switch in Turbo settings.
- With the FPS counter on, `launcher.log` notes each game's average FPS and 1% low when it closes, and whether Turbo was on.

### Fixed

- Closing the launcher while a game runs no longer leaves Turbo's changes in place until the launcher is opened again: a small guard puts everything back when the game closes.
- Shutting down or signing out mid game puts the power plan and the paused services back first. With Windows' Fast Startup, services paused then could stay stopped.
- A Windows service that takes long to pause is now always started again.
- Opening the launcher again mid game no longer keeps Turbo on for five minutes after the game closes.

## [1.1.0] - 2026-12-16

### Added

- FPS counter: shows how many frames per second a game you start here draws, in the corner you pick, over games in a window or borderless window. Off by default; turn it on in the gear menu under FPS counter. Nothing is injected into the game.
- A privacy policy that lists the only two things the launcher does online.

### Changed

- The app file now shows "Salad Launcher" as its description in Task Manager and file properties.

## [1.0.0] - 2026-12-13

The first public release.

### Added

- Finds installed games from Steam (including non-Steam games added to Steam), Epic, Xbox and Game Pass, EA, GOG, Ubisoft and Battle.net, and starts them.
- "Jump back in" banner for the last played game, search by typing anywhere, and launcher filters.
- Add any other game by hand, edit names and pictures of any game, hide games with Undo.
- Missing cover art filled in from the Steam store, with no account or key.
- Turbo: a High performance power plan, paused background services and closed apps while a game runs, all put back when it closes.
- Frosted glass window that takes on the colors of the picked game.
- Installer, and updates from GitHub Releases: the launcher checks in the background and shows an Update button when a new version is ready.

[Unreleased]: https://github.com/OrianAkash/SaladLauncher/compare/v1.12.2...HEAD
[1.12.2]: https://github.com/OrianAkash/SaladLauncher/compare/v1.12.1...v1.12.2
[1.12.1]: https://github.com/OrianAkash/SaladLauncher/compare/v1.12.0...v1.12.1
[1.12.0]: https://github.com/OrianAkash/SaladLauncher/compare/v1.11.0...v1.12.0
[1.11.0]: https://github.com/OrianAkash/SaladLauncher/compare/v1.10.0...v1.11.0
[1.10.0]: https://github.com/OrianAkash/SaladLauncher/compare/v1.9.0...v1.10.0
[1.9.0]: https://github.com/OrianAkash/SaladLauncher/compare/v1.8.0...v1.9.0
[1.8.0]: https://github.com/OrianAkash/SaladLauncher/compare/v1.7.1...v1.8.0
[1.7.1]: https://github.com/OrianAkash/SaladLauncher/compare/v1.7.0...v1.7.1
[1.7.0]: https://github.com/OrianAkash/SaladLauncher/compare/v1.6.1...v1.7.0
[1.6.1]: https://github.com/OrianAkash/SaladLauncher/compare/v1.6.0...v1.6.1
[1.6.0]: https://github.com/OrianAkash/SaladLauncher/compare/v1.5.1...v1.6.0
[1.5.1]: https://github.com/OrianAkash/SaladLauncher/compare/v1.5.0...v1.5.1
[1.5.0]: https://github.com/OrianAkash/SaladLauncher/compare/v1.4.0...v1.5.0
[1.4.0]: https://github.com/OrianAkash/SaladLauncher/compare/v1.3.0...v1.4.0
[1.3.0]: https://github.com/OrianAkash/SaladLauncher/compare/v1.2.0...v1.3.0
[1.2.0]: https://github.com/OrianAkash/SaladLauncher/compare/v1.1.0...v1.2.0
[1.1.0]: https://github.com/OrianAkash/SaladLauncher/compare/v1.0.0...v1.1.0
[1.0.0]: https://github.com/OrianAkash/SaladLauncher/releases/tag/v1.0.0
