using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Playback;
using Windows.Storage;

namespace GameLauncher.Services;

/// <summary>
/// The music under console mode, like a console's home screen: the focused game's own music when it has some on
/// this PC (Services/GameMusic.cs finds it), and the launcher's own theme (Services/AmbientTheme.cs) for every
/// other game. A new piece fades in as the last one fades out; the theme isn't started again between games that
/// both use it, it just carries on.
/// Each piece is a Windows media player of its own (Windows decodes MP3, FLAC, AAC and the rest), kept out of
/// Windows' media controls so nothing shows up in the volume flyout. The theme is handed over as it is made, a
/// twentieth of a second at a time. Fades run on a timer off the UI thread; a player that has faded out is
/// closed, so nothing is left running once console mode is quiet. Call from the UI thread.
/// </summary>
internal static class ConsoleMusic
{
    /// <summary>What <see cref="Play"/> takes for the launcher's own theme (anything else is a music file).</summary>
    public const string Theme = "";

    /// <summary>Loudness of a game's music: soundtracks are mastered loud, this sits them near the theme and
    /// under console mode's own sounds.</summary>
    private const double TrackLevel = 0.32, ThemeLevel = 1;
    private const double FadeIn = 1.6, FadeOut = 0.5;

    /// <summary>For tests: everything plays as usual at no volume.</summary>
    private static readonly bool Muted = Environment.GetEnvironmentVariable("GAMELAUNCHER_MUSIC_MUTED") == "1";

    private sealed class Piece(string key, MediaPlayer player)
    {
        public string Key { get; } = key;
        public MediaPlayer Player { get; } = player;
        public double Level;        // 0 to 1 along the fade; the volume is its square, which sounds even
        public double Goal;          // where the fade is heading
        public double Speed;         // level per second
        public bool Leaving;         // closed once it has faded out
        public bool Ready;           // opened and playing
        public long Asked = Environment.TickCount64;
    }

    private static readonly Lock Gate = new();
    private static readonly List<Piece> Pieces = [];
    private static Timer? _timer;
    private static long _lastTick;
    private static AmbientTheme? _theme;

    /// <summary>What is playing (or about to): <see cref="Theme"/>, a file, or null for nothing.</summary>
    public static string? Now
    {
        get { lock (Gate) return Pieces.LastOrDefault(p => !p.Leaving)?.Key; }
    }

    /// <summary>Fades to <paramref name="key"/>: <see cref="Theme"/> or a music file. Nothing changes if it is already playing.</summary>
    public static void Play(string key)
    {
        Piece? piece;
        lock (Gate)
        {
            piece = Pieces.Find(p => p.Key == key);
            foreach (var p in Pieces)
                if (p != piece) FadeTo(p, 0, FadeOut, leaving: true);
            if (piece is not null)
            {
                FadeTo(piece, 1, FadeIn, leaving: false); // still there (maybe fading out): it comes back from where it is
                Pieces.Remove(piece);
                Pieces.Add(piece);
                StartTimer();
                return;
            }
            StartTimer();
        }
        Open(key);
    }

    /// <summary>Fades everything out (and closes it) over <paramref name="seconds"/>.</summary>
    public static void Stop(double seconds = FadeOut)
    {
        lock (Gate)
        {
            foreach (var p in Pieces) FadeTo(p, 0, seconds, leaving: true);
            StartTimer();
        }
    }

    /// <summary>Call inside Gate.</summary>
    private static void FadeTo(Piece piece, double goal, double seconds, bool leaving)
    {
        piece.Goal = goal;
        piece.Speed = 1 / Math.Max(seconds, 0.01);
        piece.Leaving = leaving;
    }

    private static void Open(string key)
    {
        MediaPlayer player;
        try
        {
            player = new MediaPlayer
            {
                AutoPlay = false,
                IsLoopingEnabled = key != Theme, // the theme never ends
                Volume = 0,
                AudioCategory = MediaPlayerAudioCategory.GameMedia,
            };
            player.CommandManager.IsEnabled = false; // not in Windows' media controls
        }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        {
            App.Note($"console: no music player ({e.Message})");
            return;
        }
        var piece = new Piece(key, player);
        lock (Gate)
        {
            FadeTo(piece, 1, FadeIn, leaving: false);
            Pieces.Add(piece);
        }
        player.MediaOpened += (_, _) =>
        {
            bool play;
            lock (Gate)
            {
                play = !piece.Leaving;
                piece.Ready = true;
            }
            if (play)
            {
                try { player.Play(); } catch (COMException) { }
                App.Note($"console: music {(key == Theme ? "theme" : Path.GetFileName(key))} in {Environment.TickCount64 - piece.Asked} ms");
            }
            lock (Gate) StartTimer();
        };
        player.MediaFailed += (_, e) =>
        {
            App.Note($"console: music {Path.GetFileName(key)} could not play ({e.Error})");
            bool wanted;
            lock (Gate)
            {
                wanted = !piece.Leaving;
                Pieces.Remove(piece);
            }
            Close(piece);
            if (wanted && key != Theme) Play(Theme); // a file Windows can't play: the theme instead
        };
        _ = SetSourceAsync(piece);
    }

    private static async Task SetSourceAsync(Piece piece)
    {
        try
        {
            if (piece.Key == Theme)
            {
                piece.Player.Source = MediaSource.CreateFromMediaStreamSource(ThemeStream());
                return;
            }
            var file = await StorageFile.GetFileFromPathAsync(piece.Key);
            lock (Gate) if (piece.Leaving && !Pieces.Contains(piece)) return;
            piece.Player.Source = MediaSource.CreateFromStorageFile(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or COMException or ArgumentException)
        {
            App.Note($"console: music {Path.GetFileName(piece.Key)} could not open ({e.Message})");
            bool wanted;
            lock (Gate)
            {
                wanted = !piece.Leaving;
                Pieces.Remove(piece);
            }
            Close(piece);
            if (wanted) Play(Theme);
        }
    }

    /// <summary>The theme as an endless stream of 16 bit stereo, made a twentieth of a second at a time as
    /// Windows asks for it. One theme for the life of the launcher, so it picks up where it left off.</summary>
    private static MediaStreamSource ThemeStream()
    {
        var theme = _theme ??= new AmbientTheme();
        const int frames = AmbientTheme.Rate / 20;
        var encoding = AudioEncodingProperties.CreatePcm(AmbientTheme.Rate, 2, 16);
        var source = new MediaStreamSource(new AudioStreamDescriptor(encoding))
        {
            CanSeek = false,
            BufferTime = TimeSpan.FromMilliseconds(250),
        };
        long sent = 0;
        source.Starting += (_, e) => e.Request.SetActualStartPosition(TimeSpan.Zero);
        source.SampleRequested += (_, e) =>
        {
            var bytes = new byte[frames * 4];
            theme.Fill(MemoryMarshal.Cast<byte, short>(bytes.AsSpan()));
            var sample = MediaStreamSample.CreateFromBuffer(bytes.AsBuffer(), TimeSpan.FromTicks(sent * TimeSpan.TicksPerSecond / AmbientTheme.Rate));
            sample.Duration = TimeSpan.FromTicks(frames * TimeSpan.TicksPerSecond / AmbientTheme.Rate);
            sent += frames;
            e.Request.Sample = sample;
        };
        return source;
    }

    /// <summary>Call inside Gate.</summary>
    private static void StartTimer()
    {
        if (_timer is not null) return;
        _lastTick = Environment.TickCount64;
        _timer = new Timer(_ => Tick(), null, 0, 16);
    }

    private static void Tick()
    {
        List<Piece>? done = null;
        lock (Gate)
        {
            var now = Environment.TickCount64;
            var dt = Math.Clamp((now - _lastTick) / 1000.0, 0, 0.1);
            _lastTick = now;
            var moving = false;
            foreach (var p in Pieces)
            {
                if (!p.Ready)
                {
                    moving |= p.Leaving; // opening: it says when it is ready, unless it is given up on
                    if (p.Leaving && now - p.Asked > 10_000) (done ??= []).Add(p); // never opened: give up on it
                    continue;
                }
                if (p.Level != p.Goal)
                {
                    p.Level = p.Level < p.Goal ? Math.Min(p.Goal, p.Level + p.Speed * dt) : Math.Max(p.Goal, p.Level - p.Speed * dt);
                    moving = true;
                }
                var volume = Muted ? 0 : p.Level * p.Level * (p.Key == Theme ? ThemeLevel : TrackLevel);
                try { if (p.Player.Volume != volume) p.Player.Volume = volume; } catch (COMException) { }
                if (p.Leaving && p.Level <= 0) (done ??= []).Add(p);
            }
            if (done is not null) foreach (var p in done) Pieces.Remove(p);
            if (!moving && done is null)
            {
                _timer?.Dispose();
                _timer = null;
            }
        }
        if (done is not null) foreach (var p in done) Close(p);
    }

    private static void Close(Piece piece)
    {
        try
        {
            if (piece.Ready)
                App.Note($"console: music {(piece.Key == Theme ? "theme" : Path.GetFileName(piece.Key))} off after {piece.Player.PlaybackSession.Position.TotalSeconds:F1} s");
            piece.Player.Pause();
            piece.Player.Source = null;
            piece.Player.Dispose();
        }
        catch (Exception e) when (e is COMException or ObjectDisposedException) { }
    }
}
