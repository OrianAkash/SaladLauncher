using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameLauncher.Models;
using GameLauncher.Scanners;

namespace GameLauncher.Services;

/// <summary>
/// Hours played. Every game started from the launcher is timed from when its program shows up until it closes, found by
/// its folder the way Turbo does (Turbo.GameFolder, GameWatch). Next to nothing runs for it meanwhile: Windows says when
/// the game's program ends, and once a minute the time so far is saved (playtime.json), so a crash loses a minute at
/// most. A launcher that is closed and opened again while the game still runs picks up where it left off. The clock used
/// stops while the PC sleeps.
/// Steam and Epic also keep how long a game was played in a plain file on this PC, which includes what was played before
/// this launcher or without it. That is read too (only those numbers). It has our time in it, so the two are never added
/// up: what the store counted beyond ours is kept (Epic deletes its file after every game, until it next asks its server).
/// </summary>
public static class Playtime
{
    private static readonly string RecordsFile = Path.Combine(App.DataDir, "playtime.json");
    private static readonly Lock Gate = new();
    private static Dictionary<string, PlayRecord>? _records;
    private static readonly List<Followed> Following = [];

    private const int SaveMs = 60_000, LookMs = 3000;
    private const int QuietLooksToEnd = 3; // a game that restarts itself isn't taken as closed

    private sealed class Followed(string id, string folder)
    {
        public readonly string Id = id, Folder = folder;
        public readonly CancellationTokenSource Stop = new();
        /// <summary>Counted up to here (Native.AwakeTime). 0 while the game isn't running.</summary>
        public ulong From;
    }

    /// <summary>A game's program showed up, or is gone. Not on the window's thread.</summary>
    public static event Action? PlayingChanged;

    /// <summary>The ids of the games being played now.</summary>
    public static HashSet<string> Playing()
    {
        lock (Gate) return [.. Following.Where(f => f.From != 0).Select(f => f.Id)];
    }

    // ---------- Following a game ----------

    /// <summary>A game was just started: its time counts from when its program shows up.</summary>
    public static void Follow(Game game) => Task.Run(() =>
    {
        if (Turbo.GameFolder(game) is { } folder) Begin(new Followed(game.Id, folder), playing: false);
    });

    /// <summary>On start: a game that was being timed when the launcher closed or crashed, and still runs. And what the
    /// stores know today, while it is there to read.</summary>
    public static void Recover(IReadOnlyList<Game> games)
    {
        PickUp(games);
        foreach (var game in games) Of(game);
    }

    private static void PickUp(IReadOnlyList<Game> games)
    {
        lock (Gate)
        {
            var open = Records().Where(r => r.Value.RunningOn is not null).ToList();
            foreach (var (id, record) in open)
            {
                var (seen, clock) = (record.RunningOn!.Value, record.RunningAt);
                (record.RunningOn, record.RunningAt) = (null, 0);
                if (games.FirstOrDefault(g => g.Id == id) is not { } game || Turbo.GameFolder(game) is not { } folder) continue;
                // The same program as then, not one started since: so it ran all along, and this is still the same clock.
                if (!Programs(folder).Any(pid => Native.ProcessStart(pid) < seen)) continue;
                Begin(new Followed(id, folder) { From = clock }, playing: true);
            }
            if (open.Count > 0) Save();
        }
    }

    private static void Begin(Followed game, bool playing)
    {
        lock (Gate)
        {
            // Two games in one folder (an emulator's): only the one started last is being played.
            foreach (var other in Following.Where(f => f.Id == game.Id || f.Folder.Equals(game.Folder, StringComparison.OrdinalIgnoreCase)).ToList())
                LetGo(other);
            Following.Add(game);
        }
        if (playing) Task.Run(() => PlayingChanged?.Invoke());
        _ = Task.Run(() => FollowAsync(game, playing));
    }

    private static async Task FollowAsync(Followed game, bool playing)
    {
        try
        {
            var stop = game.Stop.Token;
            var before = Native.ProcessPaths().Select(p => p.Path).Where(Turbo.IsStoreLauncher).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var watch = new GameWatch(DateTime.UtcNow, QuietLooksToEnd, TimeSpan.Zero, playing);
            while (true)
            {
                var processes = Native.ProcessPaths();
                var program = Programs(game.Folder, processes).FirstOrDefault();
                var opened = program == 0 && processes.Any(p => Turbo.IsStoreLauncher(p.Path) && !before.Contains(p.Path));
                lock (Gate)
                {
                    if (stop.IsCancellationRequested) return;
                    if (program != 0 || game.From != 0)
                    {
                        Count(game, running: program != 0);
                        Save();
                    }
                }
                if (watch.Check(DateTime.UtcNow, program != 0, opened) is GameWatch.State.Over or GameWatch.State.NeverStarted) break;
                if (program == 0) await Task.Delay(LookMs, stop).ConfigureAwait(false);
                else await WaitForEndAsync(program, stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception e) { App.Note($"playtime: no longer following {game.Id}: {e.Message}"); }
        lock (Gate)
        {
            if (!Following.Contains(game)) return;
            LetGo(game);
            Save();
        }
    }

    /// <summary>Until a program ends, or a minute is over, without a thread or a look at it meanwhile: Windows tells. One it
    /// doesn't let us wait for is looked at every few seconds instead.</summary>
    private static async Task WaitForEndAsync(int pid, CancellationToken stop)
    {
        using var end = Native.EndOf(pid);
        if (end is null) { await Task.Delay(LookMs * 3, stop).ConfigureAwait(false); return; }
        var over = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = ThreadPool.RegisterWaitForSingleObject(end, (_, _) => over.TrySetResult(), null, SaveMs, executeOnlyOnce: true);
        try
        {
            using var stopped = stop.Register(() => over.TrySetCanceled(stop));
            await over.Task.ConfigureAwait(false);
        }
        finally { wait.Unregister(null); }
    }

    /// <summary>What is running from the game's folder, without the little programs that can outlive a game (crash reporters,
    /// anti cheat): a game isn't being played because one of those stayed open.</summary>
    private static List<int> Programs(string folder, List<(int Pid, string Path)>? processes = null)
    {
        var inside = folder + Path.DirectorySeparatorChar;
        return (processes ?? Native.ProcessPaths())
            .Where(p => p.Path.StartsWith(inside, StringComparison.OrdinalIgnoreCase) && p.Pid != Environment.ProcessId)
            .Where(p => !NotTheGame.Any(n => Path.GetFileName(p.Path).Contains(n, StringComparison.OrdinalIgnoreCase)))
            .Select(p => p.Pid).ToList();
    }

    private static readonly string[] NotTheGame = ["crash", "bugreport", "errorreport", "anticheat", "beservice", "battleye"];

    /// <summary>Adds the time since the last look. Call inside Gate.</summary>
    /// <param name="running">It is still running, so it carries on from here.</param>
    private static void Count(Followed game, bool running)
    {
        var now = Native.AwakeTime();
        if (!Records().TryGetValue(game.Id, out var record)) Records()[game.Id] = record = new PlayRecord();
        if (game.From != 0 && now > game.From) record.Seconds += (now - game.From) / (double)TimeSpan.TicksPerSecond;
        if (running != (game.From != 0)) Task.Run(() => PlayingChanged?.Invoke());
        game.From = running ? now : 0;
        (record.RunningOn, record.RunningAt) = (running ? DateTime.UtcNow : null, running ? now : 0);
    }

    /// <summary>Call inside Gate.</summary>
    private static void LetGo(Followed game)
    {
        if (game.From != 0) Count(game, running: false);
        Following.Remove(game);
        game.Stop.Cancel();
    }

    /// <summary>The launcher closes: what was played up to now is saved, and that the game is still running.</summary>
    public static void Shutdown()
    {
        lock (Gate)
        {
            var open = Following.Where(f => f.From != 0).ToList();
            foreach (var game in open) Count(game, running: true);
            foreach (var game in Following) game.Stop.Cancel();
            Following.Clear();
            if (open.Count > 0) Save();
        }
    }

    // ---------- How long a game was played ----------

    /// <summary>All the time a game was played, as far as anything on this PC knows. Zero when nothing does. It reads the
    /// stores' files, so never call it on the UI thread.</summary>
    public static TimeSpan Of(Game game)
    {
        var store = game.Source switch
        {
            "Steam" when SteamKey(game) is { } key => Steam().GetValueOrDefault(key),
            "Epic" when game.Id.StartsWith("epic:", StringComparison.Ordinal) => Epic().GetValueOrDefault(game.Id[5..]),
            _ => 0,
        };
        lock (Gate)
        {
            if (Following.FirstOrDefault(f => f.Id == game.Id) is { From: not 0 } now) Count(now, running: true);
            var record = Records().GetValueOrDefault(game.Id);
            var (ours, elsewhere) = (record?.Seconds ?? 0, record?.Elsewhere ?? 0);
            if (store - ours > elsewhere + 30) // stores count in minutes: less is only rounding
            {
                if (record is null) Records()[game.Id] = record = new PlayRecord();
                record.Elsewhere = elsewhere = store - ours;
                Save();
            }
            return TimeSpan.FromSeconds(ours + elsewhere);
        }
    }

    /// <summary>"45 minutes", "3.5 hours", "128 hours". Null for less than a minute.</summary>
    public static string? Text(TimeSpan played)
    {
        if (played < TimeSpan.FromMinutes(1)) return null;
        if (played < TimeSpan.FromHours(1)) return Game.Plural((int)played.TotalMinutes, "minute");
        var hours = Math.Floor(played.TotalHours * 10) / 10;
        if (hours >= 10 || hours == Math.Floor(hours)) return Game.Plural((int)hours, "hour");
        return $"{hours.ToString("0.0", CultureInfo.CurrentCulture)} hours";
    }

    // Each file is read again only when its store has written it since.
    private static (string File, DateTime Written, Dictionary<string, double> Seconds) _steam = ("", default, []), _epic = ("", default, []);

    /// <summary>Steam: userdata\(account)\config\localconfig.vdf, in minutes by app id. A game added to Steam by hand is in it
    /// under its own id as a negative number.</summary>
    private static Dictionary<string, double> Steam()
    {
        if (SteamScanner.FindSteamPath() is not { } steam) return [];
        return Read(ref _steam, Path.Combine(steam, "userdata"), Path.Combine("config", "localconfig.vdf"), text =>
        {
            var apps = VdfNode.Parse(text).Child("UserLocalConfigStore")?.Child("Software")?.Child("Valve")?.Child("Steam")?.Child("apps");
            var played = new Dictionary<string, double>();
            foreach (var (id, app) in apps?.Children ?? [])
                if (double.TryParse(app["Playtime"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes) && minutes > 0)
                    played[id] = minutes * 60;
            return played;
        });
    }

    private static string? SteamKey(Game game) =>
        GameLibrary.SteamId(game) is not { } id ? null
        : (id <= uint.MaxValue ? (long)id : unchecked((int)(uint)(id >> 32))).ToString(CultureInfo.InvariantCulture);

    /// <summary>Epic: the times its launcher last got from its store, in seconds by the game's name there.</summary>
    private static Dictionary<string, double> Epic()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "com.epicgames.eglv2");
        return Read(ref _epic, Path.Combine(root, "cache", "prod", "account"), "playtime-cache.json", text =>
        {
            var played = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("items", out var items)
                || items.ValueKind != JsonValueKind.Array) return played;
            foreach (var item in items.EnumerateArray())
                if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("artifactId", out var id) && id.ValueKind == JsonValueKind.String
                    && item.TryGetProperty("totalTime", out var time) && time.ValueKind == JsonValueKind.Number)
                    played[id.GetString()!] = time.GetDouble();
            return played;
        });
    }

    /// <summary>The file of the account that was signed in last (each has a folder of its own), read when it has changed.</summary>
    private static Dictionary<string, double> Read(ref (string File, DateTime Written, Dictionary<string, double> Seconds) known,
                                                   string accounts, string name, Func<string, Dictionary<string, double>> parse)
    {
        lock (Gate)
        {
            try
            {
                if (!Directory.Exists(accounts)) return [];
                var file = Directory.EnumerateDirectories(accounts).Select(a => new FileInfo(Path.Combine(a, name)))
                                    .Where(f => f.Exists).MaxBy(f => f.LastWriteTimeUtc);
                if (file is null) return [];
                if (file.FullName == known.File && file.LastWriteTimeUtc == known.Written) return known.Seconds;
                using var reader = new StreamReader(new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                known = (file.FullName, file.LastWriteTimeUtc, parse(reader.ReadToEnd()));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { } // the store is writing it
            return known.Seconds;
        }
    }

    // ---------- Records ----------

    /// <summary>Call inside Gate.</summary>
    private static Dictionary<string, PlayRecord> Records()
    {
        if (_records is not null) return _records;
        try
        {
            if (File.Exists(RecordsFile))
                _records = JsonSerializer.Deserialize(File.ReadAllText(RecordsFile), PlaytimeJsonContext.Default.DictionaryStringPlayRecord);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // Never written over: hours can't be counted again. The old file stays next to the new one.
            App.Note($"playtime: could not read playtime.json: {e.Message}");
            try { File.Copy(RecordsFile, RecordsFile + ".old", overwrite: true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        }
        return _records ??= [];
    }

    /// <summary>Call inside Gate.</summary>
    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(App.DataDir);
            var tmp = RecordsFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Records(), PlaytimeJsonContext.Default.DictionaryStringPlayRecord));
            File.Move(tmp, RecordsFile, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>How long one game was played from this launcher, by game id in playtime.json.</summary>
public sealed class PlayRecord
{
    public double Seconds { get; set; }
    /// <summary>What its store counted on top of that: played before this launcher, or without it.</summary>
    public double Elsewhere { get; set; }
    /// <summary>When it was last seen running, and what the clock that stops during sleep said then: how a launcher that
    /// was closed mid game knows what to add. Null once the game closed.</summary>
    public DateTime? RunningOn { get; set; }
    public ulong RunningAt { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault)]
[JsonSerializable(typeof(Dictionary<string, PlayRecord>))]
internal sealed partial class PlaytimeJsonContext : JsonSerializerContext;
