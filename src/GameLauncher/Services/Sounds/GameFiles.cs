using System.Text.Json;

namespace GameLauncher.Services.Sounds;

/// <summary>
/// Finds a game's theme inside its own files: the sound a PlayStation game brings for the console's home screen, or
/// the sound a sound bank names as its main theme, title or menu music (FMOD banks, Unity's own files, Telltale's
/// archives). It only reads lists of names, never whole files, and never opens anything that is locked. Most of what
/// games ship in other forms doesn't say which piece is which, so those keep the launcher's theme.
/// </summary>
internal static class GameFiles
{
    /// <summary>How long to look, at most. Off the UI thread, once per game.</summary>
    private const int LookMs = 4000;

    /// <summary>Folders with nothing to hear that can be large.</summary>
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
    {
        "_CommonRedist", "Redist", "Redistributables", "DirectX", "Engine", "Binaries", "shadercache", "__Installer",
        "Prerequisites", ".git", "__MACOSX", "dev_flash", "dev_hdd1", "shaders", "logs", "crashes", "Saved", "il2cpp_data", "Managed",
        "EasyAntiCheat", "BattlEye",
    };

    /// <summary>Games whose files stay closed: anti cheat watches over them.</summary>
    private static readonly string[] Guarded = ["EasyAntiCheat", "BattlEye", "EasyAntiCheat_EOS", "vgk", "ACE"];

    /// <summary>The files in a game's folder that can hold music.</summary>
    internal sealed class Seen
    {
        public string? Tile;
        public readonly List<string> Banks = [], Archives = [], Bundles = [], Assets = [];
        public bool Guarded;
    }

    private readonly record struct Found(GameTrack Track, int Score, double Seconds);

    /// <summary>The sound for the console's home screen that a PlayStation game brings, or null.</summary>
    public static GameTrack? Tile(Seen seen) => seen.Tile is { } tile ? new GameTrack { File = tile, Kind = GameTrack.Tile }.Stamped() : null;

    /// <summary>What sounds like the theme or title music in the game's sound banks, best first, a few at most.
    /// <paramref name="words"/> is the game's name in lower case words.</summary>
    public static List<GameTrack> Themes(Seen seen, IReadOnlyCollection<string> words)
    {
        var until = Environment.TickCount64 + LookMs;
        var found = new List<Found>();
        if (seen.Guarded) return [];
        void Try(string name, string file, double seconds, int channels, Func<GameTrack> track)
        {
            var score = ThemeName.Score(name, Path.GetFileNameWithoutExtension(file), words, seconds, channels);
            if (score < ThemeName.Enough) return;
            var same = found.FindIndex(f => f.Track.Title == name && f.Seconds == seconds); // the same piece in two banks: the one that says more
            if (same >= 0)
            {
                if (score <= found[same].Score) return;
                found.RemoveAt(same);
            }
            var made = track();
            made.Title = name;
            found.Add(new Found(made, score, seconds));
        }

        foreach (var file in seen.Banks.OrderByDescending(Promising))
        {
            if (Environment.TickCount64 > until) break;
            Safely(file, stream =>
            {
                foreach (var at in SoundBank.Inside(stream, 0, stream.Length)) Bank(stream, file, file, at);
            });
        }
        foreach (var file in seen.Archives)
        {
            if (Environment.TickCount64 > until) break;
            Safely(file, stream =>
            {
                foreach (var (name, at, size) in TelltaleArchive.Files(stream))
                    if (name.EndsWith(".bank", StringComparison.OrdinalIgnoreCase))
                        foreach (var bank in SoundBank.Inside(stream, at, size)) Bank(stream, file, name, bank);
            });
        }
        foreach (var file in seen.Assets)
        {
            if (Environment.TickCount64 > until) break;
            Safely(file, stream =>
            {
                foreach (var clip in UnityAssets.Clips(stream))
                    Try(clip.Name, file, clip.Seconds, clip.Channels, () => new GameTrack
                    {
                        File = Path.Combine(Path.GetDirectoryName(file)!, Path.GetFileName(clip.Source)), Kind = GameTrack.Bank, At = clip.At,
                    });
            });
        }
        foreach (var file in seen.Bundles.OrderByDescending(Promising))
        {
            if (Environment.TickCount64 > until) break;
            Safely(file, stream =>
            {
                using var bundle = UnityBundle.Open(stream);
                if (bundle is null) return;
                foreach (var (name, _, _) in bundle.Files)
                {
                    if (name.EndsWith(".resS", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".resource", StringComparison.OrdinalIgnoreCase)) continue;
                    using var assets = bundle.OpenFile(name)!;
                    foreach (var clip in UnityAssets.Clips(assets))
                        Try(clip.Name, file, clip.Seconds, clip.Channels, () => new GameTrack
                        {
                            File = file, Kind = GameTrack.Bundle, Inner = clip.Source[(clip.Source.LastIndexOf('/') + 1)..], At = clip.At,
                        });
                }
            });
        }
        return [.. found.OrderByDescending(f => f.Score).ThenByDescending(f => f.Seconds).Take(5).Select(f => f.Track.Stamped())];

        void Bank(Stream stream, string file, string called, long at)
        {
            var sounds = SoundBank.Read(stream, at);
            for (var i = 0; i < sounds.Count; i++)
            {
                var (sound, index) = (sounds[i], i);
                if (!BankVorbis.Knows(sound.Setup)) continue;
                Try(sound.Name, called, sound.Seconds, sound.Channels, () => new GameTrack { File = file, Kind = GameTrack.Bank, At = at, Index = index });
            }
        }
    }

    /// <summary>The ones that sound like it first, since looking stops after a while.</summary>
    private static int Promising(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
        return (name.Contains("menu") || name.Contains("title") || name.Contains("theme") || name.Contains("main") ? 4 : 0)
             + (name.Contains("music") || name.Contains("mus_") || name.Contains("_mus") || name.Contains("bgm") ? 2 : 0)
             + (name.Contains("master") || name.Contains("ui") ? 1 : 0);
    }

    private static void Safely(string file, Action<Stream> read)
    {
        try
        {
            using var stream = Files.Open(file);
            read(stream);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            App.Note($"console: {Path.GetFileName(file)} not read for music ({e.GetType().Name})"); // laid out another way
        }
    }

    /// <summary>Goes through the game's folder for files that can hold music: six levels down, a few thousand folders
    /// and two seconds at most.</summary>
    public static Seen Look(string folder)
    {
        var seen = new Seen();
        var queue = new Queue<(DirectoryInfo Dir, int Depth)>();
        queue.Enqueue((new DirectoryInfo(folder), 0));
        var folders = 0;
        var until = Environment.TickCount64 + LookMs / 2;
        while (queue.Count > 0 && folders < 5000 && Environment.TickCount64 < until)
        {
            var (dir, depth) = queue.Dequeue();
            try
            {
                foreach (var entry in dir.EnumerateFileSystemInfos())
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue; // links lead elsewhere
                    if (entry is DirectoryInfo child)
                    {
                        folders++;
                        if (Guarded.Contains(child.Name, StringComparer.OrdinalIgnoreCase)) seen.Guarded = true;
                        if (depth < 6 && !Skipped.Contains(child.Name)) queue.Enqueue((child, depth + 1));
                        continue;
                    }
                    var name = entry.Name;
                    if (name.EndsWith(".bank", StringComparison.OrdinalIgnoreCase)) seen.Banks.Add(entry.FullName);
                    else if (name.EndsWith(".ttarch2", StringComparison.OrdinalIgnoreCase))
                    {
                        if (name.Contains("_ms", StringComparison.OrdinalIgnoreCase)) seen.Archives.Add(entry.FullName);
                    }
                    else if (name.Equals("snd0.at9", StringComparison.OrdinalIgnoreCase)) seen.Tile ??= entry.FullName;
                    else if (name.Equals("data.unity3d", StringComparison.OrdinalIgnoreCase)
                             || (name.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase) && Promising(name) > 1)) seen.Bundles.Add(entry.FullName);
                    else if (name.EndsWith(".assets", StringComparison.OrdinalIgnoreCase)
                             && (name.StartsWith("sharedassets", StringComparison.OrdinalIgnoreCase) || name.StartsWith("resources", StringComparison.OrdinalIgnoreCase)))
                        seen.Assets.Add(entry.FullName);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the others still count
        }
        return seen;
    }

    // ---------- Minecraft ----------

    /// <summary>
    /// Minecraft keeps its sounds outside its own folder, under numbers, with a list that says which is which. The
    /// first of the pieces its menu plays.
    /// </summary>
    public static GameTrack? Minecraft()
    {
        var assets = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft", "assets");
        var lists = new DirectoryInfo(Path.Combine(assets, "indexes"));
        if (!lists.Exists) return null;
        foreach (var list in lists.EnumerateFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Take(3))
        {
            using var stream = Files.Open(list.FullName);
            using var json = JsonDocument.Parse(stream);
            if (!json.RootElement.TryGetProperty("objects", out var objects)) continue;
            foreach (var entry in objects.EnumerateObject().Where(o => o.Name.StartsWith("minecraft/sounds/music/menu/", StringComparison.Ordinal)).OrderBy(o => o.Name, StringComparer.Ordinal))
            {
                if (entry.Value.GetProperty("hash").GetString() is not { Length: > 2 } hash || !hash.All(char.IsAsciiHexDigit)) continue;
                var file = Path.Combine(assets, "objects", hash[..2], hash);
                if (File.Exists(file) && OggSound.Is(file))
                    return new GameTrack { File = file, Kind = GameTrack.Ogg, Title = Path.GetFileNameWithoutExtension(entry.Name) }.Stamped();
            }
        }
        return null;
    }
}
