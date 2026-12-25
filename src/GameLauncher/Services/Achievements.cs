using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameLauncher.Services;

/// <summary>One achievement, as its store describes it.</summary>
internal sealed class Achievement
{
    /// <summary>The store's own name for it, never shown.</summary>
    public required string Key { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public bool Unlocked { get; init; }
    /// <summary>When, in local time. Null when it is locked, or the store doesn't know (Steam before 2009).</summary>
    public DateTime? When { get; init; }
    /// <summary>The game keeps it a secret until it is unlocked.</summary>
    public bool Hidden { get; init; }
    /// <summary>How many of its players have it, in percent. Steam's come separately (<see cref="GameAchievements.Rates"/>).</summary>
    public double? Rate { get; init; }
    /// <summary>A web address, or "file.zip|picture.png" (Ubisoft). See <see cref="Achievements.IconAsync"/>.</summary>
    public string? Icon { get; init; }
    /// <summary>The store's own grey picture for a locked one. Null: <see cref="Icon"/>, shown faint.</summary>
    public string? LockedIcon { get; init; }
}

/// <summary>A game's achievements in the order they are shown: unlocked ones first, the newest on top, then the locked ones
/// in the store's order, the hidden ones last.</summary>
internal sealed class GameAchievements
{
    public GameAchievements(string gameId, IEnumerable<Achievement> all)
    {
        GameId = gameId;
        All = all.OrderBy(a => a.Unlocked ? 0 : a.Hidden ? 2 : 1).ThenByDescending(a => a.Unlocked ? a.When ?? DateTime.MinValue : default).ToList();
        Unlocked = All.Count(a => a.Unlocked);
        Latest = All.Count > 0 && All[0].Unlocked ? All[0].When : null;
    }

    public string GameId { get; }
    public IReadOnlyList<Achievement> All { get; }
    public int Total => All.Count;
    public int Unlocked { get; }
    public DateTime? Latest { get; }
    public bool Finished => Unlocked == Total;
    public double Share => (double)Unlocked / Total;

    /// <summary>Steam's rates by <see cref="Achievement.Key"/>, once they were asked for.</summary>
    public Dictionary<string, double>? Rates { get; set; }

    public double? RateOf(Achievement a) => a.Rate ?? (Rates is { } rates && rates.TryGetValue(a.Key, out var rate) ? rate : null);
}

/// <summary>
/// Achievements of the games in the library, read from what each store already keeps on this PC. No account, no sign in, no
/// password, token or cookie: only the files the stores write for themselves, opened for reading.
/// - Steam: its stats folder (what there is, and what the last account here has unlocked).
/// - Ubisoft Connect, GOG Galaxy and the Xbox app: their own copy of the list, with the unlocks.
/// - EA app: its log, where the whole list goes by each time a game asks for it. Kept here too, since that log is thrown
///   away after a while.
/// - Epic Games and Battle.net keep nothing on the PC, so their games are left out rather than shown as nothing unlocked.
///
/// A store writes these files when it likes, while this reads them: one that is missing, half written or not what it
/// should be leaves only that game out, or as it was. Everything is read off the UI thread and kept in memory; a refresh
/// only opens files that changed. The readers are in Achievements.Stores.cs, the pictures in Achievements.Icons.cs.
/// </summary>
internal static partial class Achievements
{
    /// <summary>One store: whose games these are (by id), the files it all is in, and how to read them. No files: the game is
    /// left out. The first argument is the game's id without the prefix, the second its folder.</summary>
    private sealed record Store(string Prefix, Func<string, string?, string[]> Files, Func<string, string[], List<Achievement>> Read);

    private static readonly Store[] Stores =
    [
        new("steam:", SteamFiles, ReadSteam),
        new("ubisoft:", UbisoftFiles, ReadUbisoft),
        new("gog:", GogFiles, ReadGog),
        new("ea:", EaFiles, ReadEa),
        new("xbox:", XboxFiles, ReadXbox),
    ];

    private static readonly string Dir = Path.Combine(App.DataDir, "achievements");

    /// <summary>For tests: a folder with stand ins for the stores' own ones.</summary>
    private static readonly string? TestStores = Environment.GetEnvironmentVariable("GAMELAUNCHER_STORES") is { Length: > 0 } t ? t : null;

    private static readonly SemaphoreSlim Turn = new(1);
    private static readonly Dictionary<string, string> Stamps = []; // game id: its files as they were last read
    private static readonly HashSet<string> Noted = []; // could not be read, said once in the log
    private static volatile Dictionary<string, GameAchievements> _all = [];

    /// <summary>What is known about a game, or null. From memory, so it can be asked while drawing.</summary>
    public static GameAchievements? Of(string gameId) => _all.GetValueOrDefault(gameId);

    /// <summary>Something was read already.</summary>
    public static bool Known { get; private set; }

    /// <summary>Reads what changed since the last time. True if anything did.</summary>
    /// <param name="games">Every game in the library, with its folder.</param>
    public static Task<bool> RefreshAsync(IReadOnlyList<(string Id, string? Folder)> games) => Task.Run(async () =>
    {
        await Turn.WaitAsync().ConfigureAwait(false);
        try
        {
            var before = _all;
            var now = new Dictionary<string, GameAchievements>();
            var changed = !Known;
            LookAround();
            foreach (var (id, folder) in games)
            {
                if (Array.Find(Stores, s => id.StartsWith(s.Prefix, StringComparison.Ordinal)) is not { } store) continue;
                before.TryGetValue(id, out var known);
                var read = known;
                try
                {
                    var files = store.Files(id[store.Prefix.Length..], folder);
                    var stamp = files.Length == 0 ? "" : string.Join('|', files.Select(Stamp));
                    if (Stamps.GetValueOrDefault(id) == stamp) { if (known is not null) now[id] = known; continue; }
                    if (files.Length > 0)
                    {
                        var list = store.Read(id[store.Prefix.Length..], files);
                        read = list.Count > 0 ? new GameAchievements(id, list) { Rates = known?.Rates } : null;
                    }
                    Stamps[id] = stamp;
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    // Being written right now, or damaged: as it was, and tried again next time.
                    if (known is null && Noted.Add(id)) App.Note($"achievements: {id} not read ({e.GetType().Name}: {e.Message})");
                }
                changed |= read != known;
                if (read is not null) now[id] = read;
            }
            changed |= now.Count != before.Count;
            _all = now;
            Known = true;
            return changed;
        }
        finally { Turn.Release(); }
    });

    private static string Stamp(string file)
    {
        var info = new FileInfo(file);
        return $"{file}*{info.Length}*{info.LastWriteTimeUtc.Ticks}"; // throws when it is gone
    }

    /// <summary>A whole file, also while its store has it open.</summary>
    private static byte[] ReadAll(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > 64_000_000) throw new InvalidDataException("too large");
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        return data;
    }

    private static string Folder(Environment.SpecialFolder root, params string[] path) =>
        Path.Combine([Environment.GetFolderPath(root), .. path]);

    private static string? Newest(IEnumerable<string> files) => files.MaxBy(File.GetLastWriteTimeUtc);

    // ---------- How rare: Steam's own numbers ----------

    private static readonly TimeSpan RatesLast = TimeSpan.FromDays(7);

    /// <summary>How many players have each achievement of a Steam game, which isn't in Steam's files: asked from Steam's public
    /// address with nothing but the game's number, and kept for a week. True when there is something new to show.</summary>
    public static Task<bool> RatesAsync(GameAchievements game) => Task.Run(async () =>
    {
        if (game.Rates is not null || !game.GameId.StartsWith("steam:", StringComparison.Ordinal)
            || !uint.TryParse(game.GameId.AsSpan(6), out var appId)) return false;
        var kept = Path.Combine(Dir, $"steam-{appId}.json");
        Dictionary<string, double>? old = null;
        try
        {
            if (File.Exists(kept))
            {
                old = JsonSerializer.Deserialize(ReadAll(kept), AchievementJsonContext.Default.DictionaryStringDouble);
                if (old is not null && DateTime.UtcNow - File.GetLastWriteTimeUtc(kept) < RatesLast) { game.Rates = old; return true; }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        try
        {
            var bytes = await Web.GetByteArrayAsync(
                $"https://api.steampowered.com/ISteamUserStats/GetGlobalAchievementPercentagesForApp/v2/?gameid={appId}").ConfigureAwait(false);
            game.Rates = Rates(bytes);
            Directory.CreateDirectory(Dir);
            await using var file = File.Create(kept);
            await JsonSerializer.SerializeAsync(file, game.Rates, AchievementJsonContext.Default.DictionaryStringDouble).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or JsonException)
        {
            game.Rates ??= old; // last week's are better than none
        }
        return game.Rates is not null;
    });

    /// <summary>{"achievementpercentages":{"achievements":[{"name":"TheFool","percent":"88.5"}, …]}}</summary>
    private static Dictionary<string, double> Rates(byte[] json)
    {
        var rates = new Dictionary<string, double>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("achievementpercentages", out var inner)
            || inner.ValueKind != JsonValueKind.Object || !inner.TryGetProperty("achievements", out var list) || list.ValueKind != JsonValueKind.Array)
            return rates;
        foreach (var item in list.EnumerateArray())
            if (Text(item, "name") is { } name && Number(item, "percent") is { } percent) rates[name] = percent;
        return rates;
    }

    // ---------- JSON, carefully ----------

    private static JsonElement? Part(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : null;

    private static string? Text(JsonElement e, string name) =>
        Part(e, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    private static bool Yes(JsonElement e, string name) => Part(e, name) is { ValueKind: JsonValueKind.True };

    /// <summary>A number, also one written as text.</summary>
    private static double? Number(JsonElement e, string name) => Part(e, name) switch
    {
        { ValueKind: JsonValueKind.Number } v when v.TryGetDouble(out var d) => d,
        { ValueKind: JsonValueKind.String } v when double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
        _ => null,
    };
}

/// <summary>An EA game's list as the EA app's log had it last.</summary>
internal sealed class EaList
{
    public DateTime At { get; set; }
    public List<EaItem> Items { get; set; } = [];
}

internal sealed class EaItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Picture { get; set; } = "";
    public bool Unlocked { get; set; }
    public DateTime? When { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Dictionary<string, double>))]
[JsonSerializable(typeof(EaList))]
internal sealed partial class AchievementJsonContext : JsonSerializerContext;
