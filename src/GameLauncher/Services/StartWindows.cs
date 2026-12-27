using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace GameLauncher.Services;

/// <summary>
/// The windows of a game's own launcher that go by themselves: they build shaders, look for an update or sign in, and open
/// the game (GTA VI, Red Dead Redemption 2, God of War III). Seen once without anybody touching them, they stay behind the
/// loading screen from the next start on (GameStart). Kept per game in start-windows.json, with how long each took, so that
/// one that takes clearly longer than it did is shown after all: it may be asking something this time.
/// One that was clicked, or typed into, is forgotten and shows at once, as ever.
/// </summary>
internal static partial class StartWindows
{
    private const int Remembered = 3;           // starts
    private const int Longer = 8000;            // ms: this much more than the longest of them is still the same
    private const double MuchLonger = 1.4;      // or this many times as long
    private const int HoldAtMost = 120_000;     // nobody should look at the ring for longer than this without knowing why

    private static readonly string File = Path.Combine(App.DataDir, "start-windows.json");
    private static readonly Lock Gate = new();
    private static Dictionary<string, List<StartWindow>>? _all;

    /// <summary>What is known about this game's.</summary>
    public static List<StartWindow> Of(string game)
    {
        lock (Gate) return All().TryGetValue(game, out var known) ? [.. known] : [];
    }

    /// <summary>How long this one may take before it is shown.</summary>
    public static int Allowed(StartWindow window)
    {
        var longest = window.Took.Count == 0 ? 0 : window.Took.Max();
        return (int)Math.Min(HoldAtMost, Math.Max(longest * MuchLonger, longest + Longer));
    }

    /// <summary>After a start: these went by themselves, and those did not.</summary>
    public static void Learn(string game, IReadOnlyList<StartWindow> went, IReadOnlyList<StartWindow> asked)
    {
        lock (Gate)
        {
            var known = All().TryGetValue(game, out var some) ? some : [];
            var changed = known.RemoveAll(k => asked.Any(k.Is)) > 0;
            foreach (var window in went)
            {
                if (asked.Any(window.Is)) continue;
                changed = true;
                if (known.Find(window.Is) is not { } same) { known.Add(window); continue; }
                same.Took = [.. same.Took.Concat(window.Took).TakeLast(Remembered)];
                same.Titles = [.. window.Titles.Union(same.Titles).Take(6)];
                (same.Width, same.Height) = (window.Width, window.Height);
            }
            if (!changed) return;
            if (known.Count == 0) All().Remove(game);
            else All()[game] = known;
            try
            {
                var temporary = File + ".tmp";
                System.IO.File.WriteAllText(temporary, JsonSerializer.Serialize(All(), StartWindowsJsonContext.Default.DictionaryStringListStartWindow));
                System.IO.File.Move(temporary, File, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Note($"start windows not saved: {e.Message}"); }
        }
    }

    private static Dictionary<string, List<StartWindow>> All()
    {
        if (_all is not null) return _all;
        try { _all = JsonSerializer.Deserialize(System.IO.File.ReadAllText(File), StartWindowsJsonContext.Default.DictionaryStringListStartWindow); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return _all ??= [];
    }

    /// <summary>A kind of window without what changes from run to run: Windows Forms and WPF put an address or a number of
    /// their own behind the name.</summary>
    public static string Plain(string kind)
    {
        var end = kind.StartsWith("WindowsForms", StringComparison.Ordinal) ? kind.IndexOf(".app.", StringComparison.Ordinal)
                : kind.StartsWith("HwndWrapper[", StringComparison.Ordinal) ? kind.IndexOf(';') : -1;
        return LongNumbers().Replace(end > 0 ? kind[..end] : kind, "");
    }

    /// <summary>A title's words, without the numbers in it: "Compiling shaders 34%" is the same at every percent.</summary>
    public static string Words(string title) => string.Concat(title.Where(char.IsLetter)).ToLowerInvariant();

    [GeneratedRegex("[0-9a-fA-F]{6,}")]
    private static partial Regex LongNumbers();
}

/// <summary>One of them, by what stays the same from start to start.</summary>
internal sealed class StartWindow
{
    public string Program { get; set; } = "";
    public string Kind { get; set; } = "";
    /// <summary>The words its title showed (StartWindows.Words).</summary>
    public List<string> Titles { get; set; } = [];
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>How long it was up the last few times, in ms.</summary>
    public List<int> Took { get; set; } = [];

    /// <summary>The same window as that one. Another one of the same program (a question, an error) has another title or
    /// another size, even where the program makes all of its windows the same kind.</summary>
    public bool Is(StartWindow other) =>
        string.Equals(Program, other.Program, StringComparison.OrdinalIgnoreCase) && Kind == other.Kind
        && other.Titles.Any(Titles.Contains) && Near(Width, other.Width) && Near(Height, other.Height);

    private static bool Near(int one, int other) => Math.Abs(one - other) <= Math.Max(one, other) * 0.08 + 4;
}

[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(Dictionary<string, List<StartWindow>>))]
internal sealed partial class StartWindowsJsonContext : JsonSerializerContext;
