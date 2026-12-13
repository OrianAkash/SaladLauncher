using GameLauncher.Models;
using Microsoft.Win32;

namespace GameLauncher.Scanners;

public sealed class SteamScanner : IGameScanner
{
    public string Source => "Steam";

    // Tools and runtimes that Steam installs alongside games.
    private static readonly HashSet<string> IgnoredAppIds =
    [
        "228980",  // Steamworks Common Redistributables
        "250820",  // SteamVR
        "1070560", "1391110", "1628350", "2180100", // Steam Linux Runtime
        "1493710", "1826330", // Proton Experimental / EasyAntiCheat runtime
        "1007",    // Steamworks SDK Redist
    ];

    /// <summary>Steam's install folder, or null if Steam isn't installed.</summary>
    internal static string? FindSteamPath()
    {
        var steamPath = Reg.Get(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath")
                        ?? Reg.Get(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
        if (string.IsNullOrEmpty(steamPath)) return null;
        steamPath = Path.GetFullPath(steamPath.Replace('/', '\\'));
        return Directory.Exists(steamPath) ? steamPath : null;
    }

    public IEnumerable<Game> Scan()
    {
        if (FindSteamPath() is not { } steamPath) yield break;

        var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steamPath };
        var libFile = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
        if (File.Exists(libFile))
        {
            var root = VdfNode.Parse(File.ReadAllText(libFile));
            var folders = root.Child("libraryfolders") ?? root;
            foreach (var lib in folders.Children.Values)
                if (lib["path"] is { } p) libraries.Add(Path.GetFullPath(p));
        }

        var cacheDir = Path.Combine(steamPath, "appcache", "librarycache");

        foreach (var lib in libraries)
        {
            var apps = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (var acf in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                Game? game = null;
                try
                {
                    var state = VdfNode.Parse(File.ReadAllText(acf)).Child("AppState");
                    if (state is null) continue;
                    var appId = state["appid"];
                    var name = state["name"];
                    if (appId is null || name is null || IgnoredAppIds.Contains(appId)) continue;
                    if (name.StartsWith("Proton", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("Steam Linux Runtime", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Redistributable", StringComparison.OrdinalIgnoreCase)) continue;
                    // StateFlags bit 4 = fully installed
                    if (int.TryParse(state["StateFlags"], out var flags) && (flags & 4) == 0) continue;

                    var art = FindArt(cacheDir, appId);
                    game = new Game
                    {
                        Id = "steam:" + appId,
                        Name = name,
                        Source = Source,
                        LaunchTarget = "steam://rungameid/" + appId,
                        InstallDir = state["installdir"] is { } dir ? Path.Combine(apps, "common", dir) : null,
                        CoverPath = art.Cover,
                        HeroPath = art.Hero,
                        LogoPath = art.Logo,
                        // Steam records when each game was last started, so games played from Steam
                        // itself still float to the front here.
                        LastPlayed = long.TryParse(state["LastPlayed"], out var ts) && ts > 0
                            ? DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime
                            : null,
                    };
                }
                catch (IOException) { }
                if (game is not null) yield return game;
            }
        }
    }

    private static (string? Cover, string? Hero, string? Logo) FindArt(string cacheDir, string appId)
    {
        // Old layout: librarycache\{appid}_library_600x900.jpg, {appid}_library_hero.jpg, {appid}_logo.png
        string? Flat(string suffix)
        {
            var f = Path.Combine(cacheDir, appId + suffix);
            return File.Exists(f) ? f : null;
        }
        string? cover = Flat("_library_600x900.jpg"), hero = Flat("_library_hero.jpg"), logo = Flat("_logo.png");

        // New layout: librarycache\{appid}\[hash\]<name>. One walk of the folder finds all three.
        var dir = Path.Combine(cacheDir, appId);
        if ((cover is null || hero is null || logo is null) && Directory.Exists(dir))
        {
            // Portrait art first (fits the 2:3 tile), then wide headers as a fallback.
            string? portrait = null, capsule = null, header = null;
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                var name = Path.GetFileName(file);
                if (name.StartsWith("library_600x900", StringComparison.OrdinalIgnoreCase)) portrait ??= file;
                else if (name.StartsWith("library_capsule", StringComparison.OrdinalIgnoreCase)) capsule ??= file;
                else if (name.Equals("header.jpg", StringComparison.OrdinalIgnoreCase) ||
                         name.StartsWith("library_header", StringComparison.OrdinalIgnoreCase)) header ??= file;
                else if (name.Equals("library_hero.jpg", StringComparison.OrdinalIgnoreCase)) hero ??= file;
                else if (name.Equals("logo.png", StringComparison.OrdinalIgnoreCase)) logo ??= file;
            }
            cover ??= portrait ?? capsule ?? header;
        }
        return (cover, hero, logo);
    }
}
