# Privacy policy

Salad Launcher has no accounts, no telemetry, no analytics and no ads. It never sends your game library, your files or anything about your PC to its author or to anyone else. Everything it knows about your games stays on your PC, in `%LOCALAPPDATA%\GameLauncher`.

It connects to the internet for exactly three things.

## Pictures for games that have none (Steam store)

When a game was found without a cover, banner or logo, the launcher looks it up on Steam's public store and downloads its pictures:

- It sends the game's Steam app id, or its name, to `store.steampowered.com` and `api.steampowered.com`.
- It downloads the pictures from Steam's image servers (`*.steamstatic.com`).
- While you type a name in the **Add game** window, what you type is sent to `store.steampowered.com` to suggest matching Steam games.
- In console mode, the first time you rest on a game, its store screenshots are found the same way (by its Steam app id, or its name) and downloaded from Steam's image servers, to fill the screen behind it. The same happens when you open **Pictures** on a game's page there, to show you the covers and banners you can pick.

No Steam account is used and nothing else is sent. Steam's own privacy policy covers these requests: <https://store.steampowered.com/privacy_agreement/>.

## Achievements (the stores' picture servers)

Which achievements you have is read from files the stores' own apps keep on your PC, and never sent anywhere. When you open an achievements page in console mode, two things are fetched for what is on screen, and kept so they are fetched once:

- The achievements' small pictures, from the store the game is from: `cdn.cloudflare.steamstatic.com` (Steam), `images.gog.com` (GOG), `achievements.gameservices.ea.com` (EA) or `images-eds-ssl.xboxlive.com` (Xbox). Ubisoft's are already on your PC.
- For a Steam game, how many players have each achievement, from `api.steampowered.com`. It sends the game's Steam app id and asks again after a week.

No account is used and nothing about you is sent, so the stores can't tell from it what you unlocked.

## Updates (GitHub)

The installed launcher asks GitHub whether a newer version of Salad Launcher has been released, a few seconds after it starts and every few hours while it is open, and downloads the update if there is one. These requests go to `api.github.com`, `github.com` and GitHub's download servers, and carry nothing but what any web request does (your IP address and the name of the updater). GitHub's privacy statement covers them: <https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement>.

A copy run from a build folder (not installed) never checks for updates.

## Everything else stays on your PC

Starting a game hands it to the game's own launcher (Steam, Epic, Xbox and so on) on your PC. Console mode's music is either music that is already on your PC (a soundtrack in or next to the game's folder or in Steam's soundtrack folder, or a piece inside the game's own files, Minecraft's included), read where it is and never copied or changed, or the launcher's own theme, made as it plays: no music is downloaded and nothing about it is sent anywhere. When you start an Epic game from console mode, the launcher reads what Epic's own log on your PC says about that start, to see whether Epic is asking you something or updating itself, and sends nothing. Hours played are counted on your PC (`playtime.json`), and what Steam and Epic counted is read from their own files there. The music other apps play is shown and controlled through Windows' own media controls: the launcher doesn't sign in to Spotify or any other app, keeps nothing about what you listen to and sends nothing. The FPS counter, when you turn it on, learns when the game draws a frame from Windows' own event tracing on your PC; it only counts them, keeps none of it and sends nothing. Logs (`launcher.log`, `crash.log`, `turbo.log`) are written to `%LOCALAPPDATA%\GameLauncher` and are never uploaded. Uninstalling removes the program; delete that folder to remove your library and settings too.

Questions: open an issue at <https://github.com/OrianAkash/SaladLauncher/issues>.
