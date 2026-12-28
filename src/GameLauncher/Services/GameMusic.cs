using System.Text.Json;
using System.Text.Json.Serialization;
using GameLauncher.Models;
using GameLauncher.Services.Sounds;

namespace GameLauncher.Services;

/// <summary>
/// A game's own music on this PC, for console mode. No store hands out a game's theme, so this only finds music
/// that is already here, in this order:
/// - The sound a PlayStation game brings for its place on the console's home screen.
/// - A Steam soundtrack, which Steam puts in steamapps\music next to the game's library, named after the game
///   ("Hades Original Soundtrack" for Hades, but not "Hades II Soundtrack").
/// - A soundtrack that came with the game, in a folder of its own inside the game's folder ("Soundtrack", "OST",
///   "Music" or "BGM" in the name, a few levels down at most), like the ones in deluxe editions, or next to it when
///   the game's program is only one part of the game's whole folder.
/// - The theme or title music inside the game's own sound files (Services/Sounds/GameFiles.cs), read where it is.
/// From a soundtrack it picks one piece: a main theme, title or menu piece if one is named that, else the piece named
/// after the album, else the first that is long enough and not noise. Nothing is downloaded or copied, and nothing is
/// sent anywhere. Each game's folder is looked through once (names only, a few thousand at most) and the answer is
/// kept in music.json for a week, or until the game moves, is updated or the file goes.
/// </summary>
internal static class GameMusic
{
    private static readonly string RecordsFile = Path.Combine(App.DataDir, "music.json");
    private static readonly TimeSpan LookAgainAfter = TimeSpan.FromDays(7);

    /// <summary>Goes up when this learns to find more, so what was looked for before is looked for again.</summary>
    private const int Rules = 3;

    private static readonly Lock Gate = new();
    private static Dictionary<string, MusicRecord>? _records;

    private static readonly HashSet<string> Playable =
        new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".flac", ".m4a", ".aac", ".ogg", ".opus", ".wma", ".wav" };

    /// <summary>Folders that never hold music and can be large, so they aren't looked through.</summary>
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
    {
        "_CommonRedist", "Redist", "Redistributables", "DirectX", "Engine", "Binaries", "shadercache", "__Installer",
        "Support", "Prerequisites", ".git", "__MACOSX", "dev_flash", "dev_hdd1", "shaders", "logs", "crashes",
    };

    /// <summary>The music to play for <paramref name="game"/>, or null when it has none here. Off the UI thread.</summary>
    public static Task<GameTrack?> TrackAsync(Game game)
    {
        var (id, name) = (game.Id, game.Name);
        return Task.Run(() =>
        {
            try { return Find(game, id, name); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                App.Note($"console: music for {name} not looked for ({e.GetType().Name})"); // a best effort: the theme plays
                return null;
            }
        });
    }

    private static GameTrack? Find(Game game, string id, string name)
    {
        var minecraft = IsMinecraft(name);
        var folder = minecraft ? "" : FolderOf(game, name);
        if (folder is null) return null;
        lock (Gate)
        {
            if (Records().TryGetValue(id, out var known) && known.Rules == Rules && string.Equals(known.Folder, folder, StringComparison.OrdinalIgnoreCase)
                && known.On > DateTime.UtcNow - LookAgainAfter && (known.Music is null || known.Music.StillThere()))
                return known.Music;
        }
        var started = Environment.TickCount64;
        var track = minecraft ? Heard(GameFiles.Minecraft()) : Music(folder, name);
        App.Note($"console: music for {name} {track?.Name ?? "none"}, looked in {Environment.TickCount64 - started} ms");
        lock (Gate)
        {
            Records()[id] = new MusicRecord { Folder = folder, Music = track, On = DateTime.UtcNow, Rules = Rules };
            Save();
        }
        return track;
    }

    private static GameTrack? Music(string folder, string name)
    {
        var files = GameFiles.Look(folder);
        if (Heard(GameFiles.Tile(files)) is { } tile) return tile;
        if ((SteamSoundtrack(folder, name) ?? FolderSoundtrack(folder, name)) is { } file
            && Heard(new GameTrack { File = file, Kind = OggSound.Is(file) ? GameTrack.Ogg : null }.Stamped()) is { } soundtrack) return soundtrack;
        return GameFiles.Themes(files, Words(name)).Select(Heard).FirstOrDefault(t => t is { Loud: > Room });
    }

    /// <summary>What a game's files call menu music and is quieter than this (in LUFS) is the sound of the room behind it.</summary>
    private const double Room = -35;

    /// <summary>Tries out a piece and notes how loud it is, or null when it can't be played.</summary>
    private static GameTrack? Heard(GameTrack? track)
    {
        if (track is null) return null;
        try
        {
            using var sound = SoundOf.Open(track);
            track.Loud = SoundOf.Loud(sound);
            return track;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            App.Note($"console: music {track.Name} can't be played ({e.GetType().Name}: {e.Message})");
            return null;
        }
    }

    // ---------- Finding it ----------

    /// <summary>
    /// The folder to look through: the game's own, or the one it is a part of when that is named after the game too
    /// ("D:\Games\Some Game\bin\win64" is only where Some Game's program is). Never a folder that holds other games.
    /// </summary>
    private static string? FolderOf(Game game, string name)
    {
        var folder = Turbo.GameFolder(game);
        var from = folder ?? game.InstallDir;
        if (from is null || !Path.IsPathFullyQualified(from)) return null;
        from = Path.TrimEndingDirectorySeparator(Path.GetFullPath(from));
        var words = Words(name);
        var above = Path.GetDirectoryName(from);
        for (var i = 0; i < 3 && above is not null; i++, above = Path.GetDirectoryName(above))
        {
            if (above.Count(c => c == Path.DirectorySeparatorChar) < 2) break; // a drive or a top folder like D:\Games
            var leaf = Words(Path.GetFileName(above));
            var same = words.Count > 0 && string.Concat(words).Length >= 4 && leaf.Count >= words.Count && leaf.Take(words.Count).SequenceEqual(words);
            if ((same || Path.GetFileName(above).Equals(Path.GetFileName(from), StringComparison.OrdinalIgnoreCase)) && Directory.Exists(above)) folder = above;
        }
        return folder;
    }

    private static readonly HashSet<string> MinecraftWords = ["minecraft", "launcher", "java", "edition", "for", "windows"];

    /// <summary>Minecraft itself, not Minecraft Dungeons or Legends.</summary>
    private static bool IsMinecraft(string name) => Words(name) is ["minecraft", ..] words && words.All(MinecraftWords.Contains);

    /// <summary>A Steam soundtrack for a game in a Steam library: steamapps\music\(the game's name and soundtrack words).</summary>
    private static string? SteamSoundtrack(string folder, string name)
    {
        var marker = $"{Path.DirectorySeparatorChar}steamapps{Path.DirectorySeparatorChar}common{Path.DirectorySeparatorChar}";
        var at = folder.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return null;
        var music = Path.Combine(folder[..at], "steamapps", "music");
        var game = Words(name);
        if (game.Count == 0) return null;
        try
        {
            if (!Directory.Exists(music)) return null;
            foreach (var dir in Directory.EnumerateDirectories(music))
                if (IsSoundtrackOf(Words(Path.GetFileName(dir)), game) && Pick(dir) is { } track)
                    return track;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private static readonly HashSet<string> SoundtrackWords = ["soundtrack", "soundtracks", "ost", "music", "score"];
    private static readonly HashSet<string> FillerWords =
        ["the", "original", "official", "game", "video", "digital", "deluxe", "complete", "extended", "collection", "edition"];

    /// <summary>"Hades Original Soundtrack" is Hades's: the game's words first, then only soundtrack words.</summary>
    private static bool IsSoundtrackOf(List<string> album, List<string> game)
    {
        if (album.Count <= game.Count || !album.Take(game.Count).SequenceEqual(game)) return false;
        var rest = album.Skip(game.Count).ToList();
        return rest.Any(SoundtrackWords.Contains) && rest.All(w => SoundtrackWords.Contains(w) || FillerWords.Contains(w));
    }

    /// <summary>
    /// A soundtrack folder inside the game's own folder, the shallowest first. Only folder names are read on the
    /// way (four levels down at most, a few thousand folders), so a big game takes a moment at most, once.
    /// </summary>
    private static string? FolderSoundtrack(string folder, string name)
    {
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((folder, 0));
        var seen = 0;
        var until = Environment.TickCount64 + 2000;
        while (queue.Count > 0 && seen < 4000 && Environment.TickCount64 < until)
        {
            var (dir, depth) = queue.Dequeue();
            IEnumerable<string> children;
            try { children = Directory.EnumerateDirectories(dir).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var child in children)
            {
                seen++;
                var leaf = Path.GetFileName(child);
                if (Skipped.Contains(leaf)) continue;
                try { if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) continue; } // links lead elsewhere
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                if (LooksLikeMusic(leaf) && Pick(child) is { } track) return track;
                if (depth < 3) queue.Enqueue((child, depth + 1));
            }
        }
        return null;
    }

    private static bool LooksLikeMusic(string folder)
    {
        if (folder.Contains("soundtrack", StringComparison.OrdinalIgnoreCase)) return true; // "OriginalSoundtrack" too
        foreach (var w in Words(folder)) if (w is "ost" or "music" or "bgm") return true;
        return false;
    }

    /// <summary>
    /// The piece to play from an album folder (and the folders in it, like "flac" and "mp3"). The same piece in
    /// two formats counts once, the best format kept. Pieces too short to be music (under about a minute) and
    /// noise are passed over.
    /// </summary>
    private static string? Pick(string album)
    {
        List<string> files;
        try
        {
            files = Directory.EnumerateFiles(album, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true })
                             .Where(f => Playable.Contains(Path.GetExtension(f)))
                             .Take(500).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        if (files.Count == 0) return null;

        var pieces = files
            .GroupBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(f => FormatRank(Path.GetExtension(f))).First())
            .Where(f => !Words(Path.GetFileNameWithoutExtension(f)).Any(w => w is "noise" or "sfx") && LongEnough(f))
            .OrderBy(f => Path.GetFileNameWithoutExtension(f), NaturalOrder.Instance)
            .ToList();
        if (pieces.Count == 0) return null;

        string Title(string f) => string.Join(' ', Words(Path.GetFileNameWithoutExtension(f)));
        var albumName = string.Join(' ', Words(AlbumName(album)));
        return pieces.FirstOrDefault(f => Title(f).Contains("main theme", StringComparison.Ordinal))
            ?? pieces.FirstOrDefault(f => Words(Path.GetFileNameWithoutExtension(f)).Any(w => w is "theme" or "title" or "menu"))
            ?? (albumName.Length >= 4 ? pieces.FirstOrDefault(f => Title(f).Contains(albumName, StringComparison.Ordinal)) : null)
            ?? pieces[0];
    }

    /// <summary>The album's own name: its folder without soundtrack and format words ("Blood and Wine OST" is
    /// "Blood and Wine"); for a format folder like "flac", the folder above it.</summary>
    private static string AlbumName(string album)
    {
        var name = Path.GetFileName(album);
        if (Playable.Contains("." + name) && Path.GetDirectoryName(album) is { } parent) name = Path.GetFileName(parent);
        return string.Join(' ', Words(name).Where(w => !SoundtrackWords.Contains(w) && !FillerWords.Contains(w) && w is not "bgm"));
    }

    private static int FormatRank(string ext) => ext.ToLowerInvariant() switch
    {
        ".flac" => 0, ".m4a" => 1, ".mp3" => 2, ".aac" => 3, ".opus" => 4, ".ogg" => 5, ".wma" => 6, _ => 7,
    };

    /// <summary>About a minute or more, judged by size: compressed music is a megabyte a minute or more.</summary>
    private static bool LongEnough(string file)
    {
        try
        {
            var size = new FileInfo(file).Length;
            var ext = Path.GetExtension(file).ToLowerInvariant();
            return size >= (ext is ".flac" or ".wav" ? 4_000_000 : 1_000_000);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static List<string> Words(string text)
    {
        var words = new List<string>();
        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var letter = i < text.Length && char.IsLetterOrDigit(text[i]);
            if (letter && start < 0) start = i;
            else if (!letter && start >= 0)
            {
                words.Add(text[start..i].ToLowerInvariant());
                start = -1;
            }
        }
        return words;
    }

    /// <summary>"2 Song" before "10 Song".</summary>
    private sealed class NaturalOrder : IComparer<string>
    {
        public static readonly NaturalOrder Instance = new();

        public int Compare(string? a, string? b)
        {
            a ??= "";
            b ??= "";
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
                {
                    var si = i; while (i < a.Length && char.IsDigit(a[i])) i++;
                    var sj = j; while (j < b.Length && char.IsDigit(b[j])) j++;
                    var na = a[si..i].TrimStart('0');
                    var nb = b[sj..j].TrimStart('0');
                    var c = na.Length != nb.Length ? na.Length.CompareTo(nb.Length) : string.CompareOrdinal(na, nb);
                    if (c != 0) return c;
                }
                else
                {
                    var c = char.ToLowerInvariant(a[i]).CompareTo(char.ToLowerInvariant(b[j]));
                    if (c != 0) return c;
                    i++;
                    j++;
                }
            }
            return (a.Length - i).CompareTo(b.Length - j);
        }
    }

    // ---------- Records ----------

    /// <summary>Call inside Gate.</summary>
    private static Dictionary<string, MusicRecord> Records()
    {
        if (_records is not null) return _records;
        try
        {
            if (File.Exists(RecordsFile))
            {
                using var fs = File.OpenRead(RecordsFile);
                _records = JsonSerializer.Deserialize(fs, MusicJsonContext.Default.DictionaryStringMusicRecord);
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return _records ??= [];
    }

    /// <summary>Call inside Gate.</summary>
    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(App.DataDir);
            var tmp = RecordsFile + ".tmp";
            using (var fs = File.Create(tmp))
                JsonSerializer.Serialize(fs, Records(), MusicJsonContext.Default.DictionaryStringMusicRecord);
            File.Move(tmp, RecordsFile, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>What was found for one game, by game id in music.json.</summary>
public sealed class MusicRecord
{
    /// <summary>The game's folder when it was looked through: a game that moved is looked through again.</summary>
    public string Folder { get; set; } = "";
    /// <summary>The music, or null for none.</summary>
    public GameTrack? Music { get; set; }
    /// <summary>What the launcher knew to look for (<c>GameMusic.Rules</c>).</summary>
    public int Rules { get; set; }
    public DateTime On { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Dictionary<string, MusicRecord>))]
internal sealed partial class MusicJsonContext : JsonSerializerContext;
