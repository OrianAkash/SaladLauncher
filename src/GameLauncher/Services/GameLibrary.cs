using System.Diagnostics;
using System.Text.Json;
using GameLauncher.Models;
using GameLauncher.Scanners;

namespace GameLauncher.Services;

/// <summary>Loads the cached list, runs the scanners, and launches games.</summary>
public static class GameLibrary
{
    private static readonly string CacheFile = Path.Combine(App.DataDir, "games.json");
    private static readonly Lock SaveLock = new();

    public static readonly IGameScanner[] Scanners =
    [
        new SteamScanner(), new SteamShortcutScanner(), new EpicScanner(), new GogScanner(), new XboxScanner(),
        new UbisoftScanner(), new BattleNetScanner(), new EaScanner(),
    ];

    /// <summary>Reads the cache written by the last scan. Fast: one small JSON file.</summary>
    public static List<Game> LoadCache()
    {
        try
        {
            if (File.Exists(CacheFile))
            {
                using var fs = File.OpenRead(CacheFile);
                return JsonSerializer.Deserialize(fs, GameJsonContext.Default.ListGame) ?? [];
            }
        }
        catch (Exception e) when (e is IOException or JsonException) { }
        return [];
    }

    /// <summary>Whether two lists say the same about the same games, in the same order.</summary>
    public static bool Same(List<Game> one, List<Game> other) =>
        one.Count == other.Count && JsonSerializer.SerializeToUtf8Bytes(one, GameJsonContext.Default.ListGame).AsSpan()
            .SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(other, GameJsonContext.Default.ListGame));

    public static void SaveCache(IEnumerable<Game> games)
    {
        lock (SaveLock)
        {
            try
            {
                Directory.CreateDirectory(App.DataDir);
                var tmp = CacheFile + ".tmp";
                using (var fs = File.Create(tmp))
                    JsonSerializer.Serialize(fs, games.ToList(), GameJsonContext.Default.ListGame);
                File.Move(tmp, CacheFile, overwrite: true);
            }
            catch (IOException) { }
        }
    }

    /// <summary>
    /// Runs every scanner in parallel and merges with the previous list so play history
    /// and hidden flags survive a rescan.
    /// </summary>
    public static async Task<(List<Game> Games, List<string> Errors)> ScanAsync(IReadOnlyList<Game> previous)
    {
        var errors = new List<string>();
        var tasks = Scanners.Select(s => Task.Run(() =>
        {
            try { return s.Scan().ToList(); }
            catch (Exception e)
            {
                lock (errors) errors.Add($"{s.Source}: {e.Message}");
                return previous.Where(g => g.Source == s.Source && !g.IsAdded).ToList(); // not gone, only not read this time
            }
        })).ToArray();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);

        var old = previous.GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.First());
        var merged = new Dictionary<string, Game>();
        foreach (var game in results.SelectMany(r => r))
        {
            if (string.IsNullOrWhiteSpace(game.Name) || merged.ContainsKey(game.Id)) continue;
            game.RememberScanned();
            if (old.TryGetValue(game.Id, out var prev))
            {
                game.TakeEdits(prev); // your own name and pictures (Edit) win over the launcher's
                // Keep whichever is newer: a launch from here, or the launcher's own record.
                if (prev.LastPlayed > (game.LastPlayed ?? DateTime.MinValue)) game.LastPlayed = prev.LastPlayed;
                game.Hidden = prev.Hidden;
            }
            merged[game.Id] = game;
        }
        // Games the user added by hand: no scanner reports them, so carry them over as they are.
        foreach (var game in previous)
            if (game.IsAdded) merged.TryAdd(game.Id, game);
        return (Sort(merged.Values), errors);
    }

    // ---------- Games added by hand ----------

    private static readonly string ArtDir = Path.Combine(App.DataDir, "art");

    /// <summary>
    /// Copies chosen art into the launcher's own folder, so moving or deleting the original doesn't
    /// blank the tile. Each copy gets a new file name: images are cached by path, so reusing one
    /// would keep showing the old picture.
    /// </summary>
    public static string? CopyArt(string source, string gameId, string kind)
    {
        Directory.CreateDirectory(ArtDir);
        var safeId = string.Concat(gameId.Select(c => char.IsLetterOrDigit(c) ? c : '-'));
        var target = Path.Combine(ArtDir, $"{safeId}-{kind}-{DateTime.UtcNow.Ticks}{Path.GetExtension(source).ToLowerInvariant()}");
        File.Copy(source, target, overwrite: true);
        return target;
    }

    /// <summary>Deletes a copy made by <see cref="CopyArt"/>. Never touches art outside the launcher's folder.</summary>
    public static void DeleteArt(string? path)
    {
        if (path is null || !path.StartsWith(ArtDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return;
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>The cover or banner you picked for a game (a copy made by <see cref="CopyArt"/>), or null when it has the
    /// automatic one.</summary>
    public static string? OwnPicture(Game game, bool banner)
    {
        var path = game.IsAdded ? banner ? game.HeroPath : game.CoverPath : banner ? game.UserBanner : game.UserCover;
        if (path is null || !File.Exists(path)) return null;
        // On a game you added, only its folder tells yours from one that was found or made.
        return !game.IsAdded || ArtDir.Equals(Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    // Folders inside a game's folder: the game's name is further up.
    private static readonly HashSet<string> InnerFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "bin64", "binaries", "win64", "win32", "x64", "x86", "game", "release", "shipping", "retail",
    };

    // Folders that hold games or files in general: reaching one means there's no game folder to name it.
    private static readonly HashSet<string> PlaceFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "games", "program files", "program files (x86)", "common", "steamapps", "desktop", "downloads",
        "documents", "users", "appdata", "local", "roaming",
    };

    /// <summary>
    /// A name for a picked program. The game's own folder first (people name those after the game:
    /// "C:\Games\Silent Hill 2\SHProto.exe" is Silent Hill 2), then the exe's product name, then the file name.
    /// </summary>
    public static string GuessName(string path)
    {
        var fileName = Path.GetFileNameWithoutExtension(path);
        var isExe = Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase);
        if (!isExe) return fileName.Replace('_', ' ').Trim(); // a shortcut is already named for people

        for (var dir = new DirectoryInfo(Path.GetDirectoryName(path)!); dir.Parent is not null; dir = dir.Parent)
        {
            if (InnerFolders.Contains(dir.Name)) continue;
            if (PlaceFolders.Contains(dir.Name)) break;
            return dir.Name;
        }

        if (File.Exists(path))
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                foreach (var candidate in new[] { info.ProductName, info.FileDescription })
                {
                    var name = candidate?.Trim();
                    // Engine and bootstrap names say nothing about the game.
                    if (!string.IsNullOrEmpty(name) && name.Length <= 60 &&
                        !name.Contains("Unreal", StringComparison.OrdinalIgnoreCase) &&
                        !name.Contains("Bootstrap", StringComparison.OrdinalIgnoreCase) &&
                        !name.Contains("Engine", StringComparison.OrdinalIgnoreCase) &&
                        !name.Contains("Operating System", StringComparison.OrdinalIgnoreCase) &&
                        !name.Equals("Unity", StringComparison.OrdinalIgnoreCase))
                        return name;
                }
            }
            catch (IOException) { }
        }
        return fileName.Replace('_', ' ').Trim();
    }

    public sealed record StartMenuEntry(string Name, string Folder, string Path);

    // Shortcuts that are never the game itself.
    private static readonly string[] NotGames =
    [
        "uninstall", "readme", "read me", "manual", "help", "website", "web site", "homepage", "support",
        "documentation", "license", "eula", "release notes", "changelog", "faq", "on the web",
    ];

    // Windows' own tool folders: never games, and they'd crowd the top of the list.
    private static readonly string[] WindowsFolders =
    [
        "Administrative Tools", "Windows Tools", "Accessibility", "Accessories", "System Tools",
        "Windows PowerShell", "Startup", "Maintenance", "Windows Kits", "Windows System",
    ];

    /// <summary>Programs in the Start menu (yours and all users'), for picking a game without browsing.</summary>
    public static List<StartMenuEntry> StartMenuPrograms()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
        };
        var found = new Dictionary<string, StartMenuEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots.Where(Directory.Exists))
        {
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var file in files)
            {
                var ext = Path.GetExtension(file);
                if (!ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".url", StringComparison.OrdinalIgnoreCase)) continue;
                var name = Path.GetFileNameWithoutExtension(file);
                if (NotGames.Any(n => name.Contains(n, StringComparison.OrdinalIgnoreCase))) continue;
                var folder = Path.GetRelativePath(root, Path.GetDirectoryName(file)!);
                if (WindowsFolders.Any(f => folder.StartsWith(f, StringComparison.OrdinalIgnoreCase)
                                         || name.Equals(f, StringComparison.OrdinalIgnoreCase))) continue;
                found.TryAdd(name, new StartMenuEntry(name, folder == "." ? "" : folder, file));
            }
        }
        return found.Values.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static List<Game> Sort(IEnumerable<Game> games) =>
        games.OrderByDescending(g => g.LastPlayed ?? DateTime.MinValue)
             .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
             .ToList();

    /// <param name="quiet">From console mode, which shows its own loading screen: Steam is asked with the link that doesn't
    /// open its "Launching" window. Only for games Steam sells: whether that link takes a game added to Steam by hand
    /// (their ids are longer) isn't known, so those keep the usual one.</param>
    public static void Launch(Game game, bool quiet = false)
    {
        var target = quiet && SteamId(game) is { } id and <= uint.MaxValue ? $"steam://run/{id}" : game.LaunchTarget;
        RefuseInTests(target);
        var psi = new ProcessStartInfo(target) { UseShellExecute = true };
        psi.Arguments = string.Join(' ', new[] { game.Arguments, game.UserArguments }.Where(a => !string.IsNullOrWhiteSpace(a)));
        if (!string.IsNullOrEmpty(game.WorkingDirectory) && Directory.Exists(game.WorkingDirectory))
            psi.WorkingDirectory = game.WorkingDirectory;
        Process.Start(psi)?.Dispose();
        game.LastPlayed = DateTime.Now;
    }

    /// <summary>A test presses buttons nobody sees, and the library it works on is a copy of a real one: with a stand in
    /// for the controller (GAMELAUNCHER_PADKEYS or GAMELAUNCHER_TESTPAD) nothing is started but the test's own programs, in
    /// the folder GAMELAUNCHER_PLAYONLY names. Never a store, never a real game.</summary>
    private static void RefuseInTests(string target)
    {
        if (Environment.GetEnvironmentVariable("GAMELAUNCHER_PADKEYS") is null && Environment.GetEnvironmentVariable("GAMELAUNCHER_TESTPAD") is null) return;
        if (Environment.GetEnvironmentVariable("GAMELAUNCHER_PLAYONLY") is { Length: > 3 } own && Path.IsPathFullyQualified(target)
            && Path.GetFullPath(target).StartsWith(Path.TrimEndingDirectorySeparator(own) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return;
        App.Note($"test: did not start {target}");
        throw new InvalidOperationException("This is a test, and that is a real game");
    }

    // ---------- Launch options ----------

    /// <summary>Who a game's launch options are up to: this launcher, Steam, another store's launcher, or nobody.</summary>
    public enum LaunchOptions { Here, Steam, Store, None }

    /// <summary>
    /// Only a program this launcher starts itself can be handed launch options (games added by hand, GOG). A game
    /// started through a store's link takes them from that store's own settings for it. Steam's link could carry
    /// some, but Steam then asks "Allow game launch?" every single time, so the game is opened in Steam instead.
    /// </summary>
    public static LaunchOptions LaunchOptionsOf(Game game)
    {
        if (SteamId(game) is not null) return LaunchOptions.Steam;
        if (game.Source is "Epic" or "EA" or "Ubisoft" or "Battle.net") return LaunchOptions.Store;
        return Path.IsPathFullyQualified(game.LaunchTarget) && !Path.GetExtension(game.LaunchTarget).Equals(".url", StringComparison.OrdinalIgnoreCase)
            ? LaunchOptions.Here
            : LaunchOptions.None; // Xbox, and other links
    }

    /// <summary>The id in a game's Steam link (also one added by hand), or null when Steam doesn't start it.</summary>
    internal static ulong? SteamId(Game game)
    {
        foreach (var link in new[] { "steam://rungameid/", "steam://run/" })
            if (game.LaunchTarget.StartsWith(link, StringComparison.OrdinalIgnoreCase)
                && ulong.TryParse(game.LaunchTarget[link.Length..].Split('/')[0], out var id)) return id;
        return null;
    }

    /// <summary>
    /// Shows the game in Steam, one click from its Properties, where its launch options are. This is the link Steam's
    /// own pages use. steam://gameproperties should go straight there, but it isn't sure today's client still opens it.
    /// </summary>
    public static void OpenInSteam(Game game)
    {
        if (SteamId(game) is not { } id) return;
        RefuseInTests(game.LaunchTarget);
        if (id > uint.MaxValue) id >>= 32; // a shortcut added in Steam starts by a longer id, with this one in its top half
        Process.Start(new ProcessStartInfo($"steam://nav/games/details/{id}") { UseShellExecute = true })?.Dispose();
    }

    public static void OpenFolder(Game game)
    {
        if (game.InstallDir is { } dir && Directory.Exists(dir))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true })?.Dispose();
    }
}
