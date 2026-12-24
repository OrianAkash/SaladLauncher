using System.Text;

namespace GameLauncher.Services;

/// <summary>
/// What Epic's launcher is doing with a game that is starting, from the log it keeps on this PC. From outside, its windows
/// look alike: the one asking which save to use, and the one that only says it is updating itself. Its log tells them
/// apart, and also when the question was answered and whether an update made it forget the game.
///
/// Only what is added after Play is read, and nothing is kept. When there is no log, or Epic words it differently one
/// day, nothing is known and GameStart goes by time alone.
/// </summary>
internal sealed class EpicLog
{
    private const int ForgottenAfter = 3000; // a launcher that was ready this long without starting anything won't

    private static readonly string Folder = Environment.GetEnvironmentVariable("GAMELAUNCHER_EPICLOG") // tests
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "com.epicgames.eglv2", "logs");

    private readonly Dictionary<string, long> _read = new(StringComparer.OrdinalIgnoreCase);
    private string _part = ""; // a last line that isn't complete yet
    private bool _updated, _started;
    private long _ready;

    /// <summary>Its log was found and grew since Play.</summary>
    public bool Known { get; private set; }
    /// <summary>It needs an answer (which save to use), or can't start the game and says why.</summary>
    public bool Asks { get; private set; }
    /// <summary>It got its answer, or is starting the game.</summary>
    public bool Going { get; private set; }
    /// <summary>It is updating itself, and will restart.</summary>
    public bool Updating { get; private set; }

    public EpicLog()
    {
        foreach (var file in Files()) _read[file] = Length(file);
    }

    /// <summary>It restarted for an update and doesn't know about the game any more.</summary>
    public bool Forgot(long now) => _updated && !_started && _ready != 0 && now - _ready > ForgottenAfter;

    public void Read(long now)
    {
        foreach (var file in Files())
        {
            var from = _read.GetValueOrDefault(file);
            if (Length(file) <= from) continue;
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                stream.Seek(from, SeekOrigin.Begin);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var text = _part + reader.ReadToEnd();
                _read[file] = stream.Position;
                var end = text.LastIndexOf('\n') + 1;
                _part = text[end..];
                foreach (var line in text.AsSpan(0, end).EnumerateLines()) Take(line, now);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private void Take(ReadOnlySpan<char> line, long now)
    {
        if (line.IsEmpty) return;
        Known = true;
        bool Is(ReadOnlySpan<char> line, string what) => line.Contains("category=" + what, StringComparison.Ordinal);

        if (Is(line, "Launch.PromptHeld") || Is(line, "DeepLink.WindowSurfaced")) (Asks, Going) = (true, false);
        else if (Is(line, "User.CloudSavesConflictResolved") || Is(line, "Launch.GameSpawning")) (Asks, Going) = (false, true);
        else if (Is(line, "Launch.PromptSettled")) Asks = false;
        else if (Is(line, "Launch.Requested")) _started = true;
        else if (Is(line, "SelfUpdate.Forced.DownloadStarted")) Updating = true;
        else if (Is(line, "SelfUpdate.InstallStarted"))
        {
            (Updating, _updated, Asks, Going) = (true, true, false, false);
            (_started, _ready) = (false, 0);
        }
        else if (Is(line, "App.Startup.Summary")) // up and running, for the first time or again
        {
            if (_updated) Updating = false;
            _ready = now;
        }
    }

    /// <summary>The last few logs, oldest first (their names are their times).</summary>
    private static IEnumerable<string> Files()
    {
        try { return Directory.GetFiles(Folder, "EpicGamesLauncher_*.log").Order(StringComparer.OrdinalIgnoreCase).TakeLast(3).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static long Length(string file)
    {
        try { return new FileInfo(file).Length; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }
}
