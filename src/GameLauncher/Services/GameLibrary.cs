using System.Diagnostics;
using System.Text.Json;
using GameLauncher.Models;
using GameLauncher.Scanners;

namespace GameLauncher.Services;

/// <summary>Loads the cached list, runs the scanners, and launches games.</summary>
public static class GameLibrary
{
    private static readonly string DataDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameLauncher");
    private static readonly string CacheFile = Path.Combine(DataDir, "games.json");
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

    public static void SaveCache(IEnumerable<Game> games)
    {
        lock (SaveLock)
        {
            try
            {
                Directory.CreateDirectory(DataDir);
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
                return new List<Game>();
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

    private static readonly string ArtDir = Path.Combine(DataDir, "art");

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

    public static void Launch(Game game)
    {
        var psi = new ProcessStartInfo(game.LaunchTarget) { UseShellExecute = true };
        if (!string.IsNullOrEmpty(game.Arguments)) psi.Arguments = game.Arguments;
        if (!string.IsNullOrEmpty(game.WorkingDirectory) && Directory.Exists(game.WorkingDirectory))
            psi.WorkingDirectory = game.WorkingDirectory;
        Process.Start(psi)?.Dispose();
        game.LastPlayed = DateTime.Now;
    }

    public static void OpenFolder(Game game)
    {
        if (game.InstallDir is { } dir && Directory.Exists(dir))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true })?.Dispose();
    }
}
