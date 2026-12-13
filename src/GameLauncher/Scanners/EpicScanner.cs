using System.Globalization;
using System.Text.Json;
using GameLauncher.Models;
using Microsoft.Win32;

namespace GameLauncher.Scanners;

/// <summary>
/// Epic Games Store. Two launchers keep their lists in different places:
/// - The current launcher (2026, "eglv2", installed per user) writes %LOCALAPPDATA%\com.epicgames.eglv2:
///   installations.jsonl (one line per install, later lines win), cache\prod\catalog-cache.json (titles,
///   categories and box art, whose files it keeps in images\ named by their md5), and last-played.json.
/// - The older launcher wrote one .item manifest per game to ProgramData\Epic\EpicGamesLauncher\Data\Manifests.
/// Both are read; a game found in both counts once. Games start through the Epic launcher (its
/// com.epicgames.launcher:// link), which handles sign-in and updates the way Epic's own Play button does.
/// </summary>
public sealed class EpicScanner : IGameScanner
{
    public string Source => "Epic";

    public IEnumerable<Game> Scan()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var game in ScanCurrentLauncher().Concat(ScanOldLauncher()))
            if (seen.Add(game.Id)) yield return game;
    }

    private static string LaunchUri(string ns, string itemId, string appName) =>
        $"com.epicgames.launcher://apps/{Uri.EscapeDataString(ns)}%3A{Uri.EscapeDataString(itemId)}%3A{Uri.EscapeDataString(appName)}?action=launch&silent=true";

    // ---------- Current launcher ----------

    private static List<Game> ScanCurrentLauncher()
    {
        var games = new List<Game>();
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "com.epicgames.eglv2");
        var installsFile = Path.Combine(root, "installations.jsonl");
        if (!File.Exists(installsFile)) return games;

        try
        {
            // One JSON object per line. The first line is a header; an install appears again each time it
            // changes (updates), so the last line for an installationId is its current state.
            var installs = new Dictionary<string, JsonElement>();
            foreach (var line in File.ReadLines(installsFile))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    if (Str(doc.RootElement, "installationId") is { Length: > 0 } id) installs[id] = doc.RootElement.Clone();
                }
                catch (JsonException) { }
            }

            var catalog = ReadCatalog(Path.Combine(root, "cache", "prod", "catalog-cache.json"));
            var lastPlayed = ReadLastPlayed(Path.Combine(root, "last-played.json"));
            var images = Path.Combine(root, "images");

            foreach (var install in installs.Values)
            {
                // Only finished, top-level installs: add-ons and DLC point at the game they belong to.
                if (!Bool(install, "complete") || Bool(install, "isFab")) continue;
                if (Str(install, "parentInstallationId") is { Length: > 0 }) continue;
                string ns = Str(install, "namespace") ?? "", itemId = Str(install, "itemId") ?? "", appName = Str(install, "artifactId") ?? "";
                var dir = Str(install, "dir");
                if (appName.Length == 0 || dir is null || !Directory.Exists(dir)) continue;

                catalog.TryGetValue(itemId, out var item);
                // Games only: no Unreal Engine, plugins, or apps such as Discord.
                if (item.ValueKind == JsonValueKind.Object ? !HasCategory(item, "games") : ns == "ue") continue;

                var name = item.ValueKind == JsonValueKind.Object ? Str(item, "title") : null;
                games.Add(new Game
                {
                    Id = "epic:" + appName,
                    Name = string.IsNullOrWhiteSpace(name) ? Path.GetFileName(dir.TrimEnd('\\', '/')) : name.Trim(),
                    Source = "Epic",
                    LaunchTarget = LaunchUri(ns, itemId, appName),
                    InstallDir = dir,
                    CoverPath = item.ValueKind == JsonValueKind.Object ? CachedImage(item, images, "DieselGameBoxTall", "OfferImageTall") : null,
                    HeroPath = item.ValueKind == JsonValueKind.Object ? CachedImage(item, images, "DieselGameBox", "OfferImageWide") : null,
                    LastPlayed = lastPlayed.TryGetValue($"{ns}:{itemId}:{appName}", out var when) ? when : null,
                });
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return games;
    }

    /// <summary>Catalog entries by item id: title, categories ("games", "engines", ...) and key images.</summary>
    private static Dictionary<string, JsonElement> ReadCatalog(string path)
    {
        var items = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            if (!doc.RootElement.TryGetProperty("items", out var all) || all.ValueKind != JsonValueKind.Object) return items;
            foreach (var entry in all.EnumerateObject())
                if (entry.Value.TryGetProperty("item", out var item) && item.ValueKind == JsonValueKind.Object)
                    items[entry.Name] = item.Clone();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return items;
    }

    /// <summary>"namespace:itemId:appName" to when it was last played, across signed-in accounts.</summary>
    private static Dictionary<string, DateTime> ReadLastPlayed(string path)
    {
        var played = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return played;
            foreach (var account in doc.RootElement.EnumerateObject())
            {
                if (account.Value.ValueKind != JsonValueKind.Object) continue;
                foreach (var app in account.Value.EnumerateObject())
                    if (app.Value.ValueKind == JsonValueKind.String && ParseTime(app.Value.GetString()) is { } when &&
                        (!played.TryGetValue(app.Name, out var had) || when > had))
                        played[app.Name] = when;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return played;
    }

    /// <summary>ISO time, possibly with more fraction digits (nanoseconds) than .NET parses.</summary>
    private static DateTime? ParseTime(string? s)
    {
        if (string.IsNullOrEmpty(s)) return null;
        int dot = s.IndexOf('.', Math.Max(0, s.IndexOf('T')));
        if (dot > 0)
        {
            int end = dot + 1;
            while (end < s.Length && char.IsAsciiDigit(s[end])) end++;
            if (end - dot - 1 > 7) s = s[..(dot + 8)] + s[end..];
        }
        return DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t)
            ? t.LocalDateTime
            : null;
    }

    private static bool HasCategory(JsonElement item, string category) =>
        item.TryGetProperty("categories", out var cats) && cats.ValueKind == JsonValueKind.Array &&
        cats.EnumerateArray().Any(c => Str(c, "path") == category);

    /// <summary>The first of the given image types that the Epic launcher has already saved to disk.</summary>
    private static string? CachedImage(JsonElement item, string imagesDir, params string[] types)
    {
        if (!item.TryGetProperty("keyImages", out var keyImages) || keyImages.ValueKind != JsonValueKind.Array) return null;
        foreach (var type in types)
            foreach (var image in keyImages.EnumerateArray())
            {
                if (Str(image, "type") != type || Str(image, "md5") is not { Length: > 0 } md5) continue;
                foreach (var ext in new[] { ".jpg", ".png", ".jpeg", ".webp" })
                {
                    var file = Path.Combine(imagesDir, md5 + ext);
                    if (File.Exists(file)) return file;
                }
            }
        return null;
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    // ---------- Older launcher ----------

    private static List<Game> ScanOldLauncher()
    {
        var games = new List<Game>();
        var dataPath = Reg.Get(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Epic Games\EpicGamesLauncher", "AppDataPath")
                       ?? @"C:\ProgramData\Epic\EpicGamesLauncher\Data\";
        var manifests = Path.Combine(dataPath, "Manifests");
        if (!Directory.Exists(manifests)) return games;

        foreach (var file in Directory.EnumerateFiles(manifests, "*.item"))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
                var r = doc.RootElement;
                string S(string n) => Str(r, n) ?? "";

                if (Bool(r, "bIsIncompleteInstall")) continue;
                var appName = S("AppName");
                var mainApp = S("MainGameAppName");
                if (mainApp.Length > 0 && !mainApp.Equals(appName, StringComparison.OrdinalIgnoreCase)) continue; // DLC
                if (r.TryGetProperty("AppCategories", out var cats) && cats.ValueKind == JsonValueKind.Array &&
                    !cats.EnumerateArray().Any(c => c.GetString() == "games")) continue;

                var install = S("InstallLocation");
                if (install.Length == 0 || !Directory.Exists(install)) continue;

                games.Add(new Game
                {
                    Id = "epic:" + appName,
                    Name = S("DisplayName"),
                    Source = "Epic",
                    LaunchTarget = LaunchUri(S("CatalogNamespace"), S("CatalogItemId"), appName),
                    InstallDir = install,
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return games;
    }
}
