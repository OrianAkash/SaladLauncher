using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Playback;

namespace GameLauncher.Services;

/// <summary>
/// The sound of console mode's opening (ConsoleView.Intro.cs): a low note swells up out of the dark, five soft bells climb
/// D, A, D, F sharp, A with the light rising through the mark, and as it is full they land on a warm chord that rings out
/// in the same room as the launcher's own music (Services/AmbientTheme.cs). It is that music's first chord, so the one
/// melts into the other. Made in memory like every other sound here: no file, nothing borrowed.
/// It plays through a Windows media player instead of the way the short sounds do (UiSound), so it can be faded out when
/// the opening is skipped, and a click right after doesn't cut its end off.
/// </summary>
internal static class OpeningSound
{
    private const int Rate = AmbientTheme.Rate;
    private const double Seconds = 4.4;
    private const float Level = 2.2f;

    /// <summary>For tests: plays as usual at no volume.</summary>
    private static readonly bool Muted = Environment.GetEnvironmentVariable("GAMELAUNCHER_MUSIC_MUTED") == "1";

    /// <summary>One note: when it starts, how long it takes to come up and (about) to die away, how loud, and where from
    /// (-1 left to 1 right). A bell has a quiet octave and twelfth that go first; a held note is two sines a few cents
    /// apart, so it shimmers.</summary>
    private readonly record struct Note(double At, int Midi, double Rise, double Decay, float Gain, float Pan, bool Bell);

    private static readonly Note[] Notes =
    [
        // Out of the dark
        new(0.00, 38, 0.42, 1.30, 0.062f, 0, false),
        new(0.05, 45, 0.50, 1.20, 0.036f, 0, false),
        // The light rises
        new(0.22, 62, 0.022, 0.80, 0.034f, -0.30f, true),
        new(0.43, 69, 0.020, 0.80, 0.037f, 0.25f, true),
        new(0.62, 74, 0.018, 0.85, 0.040f, -0.15f, true),
        new(0.79, 78, 0.016, 0.90, 0.042f, 0.20f, true),
        new(0.95, 81, 0.014, 1.00, 0.042f, 0.05f, true),
        // The mark is lit
        new(1.02, 50, 0.20, 1.15, 0.066f, 0, false),
        new(1.02, 57, 0.18, 1.10, 0.050f, -0.35f, false),
        new(1.04, 62, 0.18, 1.10, 0.044f, 0.30f, false),
        new(1.06, 64, 0.20, 1.05, 0.033f, -0.20f, false),
        new(1.06, 66, 0.20, 1.10, 0.041f, 0.35f, false),
        new(1.12, 86, 0.012, 1.30, 0.026f, -0.10f, true),
        new(1.30, 90, 0.012, 1.10, 0.011f, 0.30f, true),
    ];

    /// <summary>All of it, 16 bit stereo, left and right in turn. A few hundredths of a second of work.</summary>
    internal static short[] Make()
    {
        var frames = (int)(Seconds * Rate);
        var left = new float[frames];
        var right = new float[frames];
        var send = new float[frames];
        foreach (var n in Notes)
        {
            var hz = AmbientTheme.Hz(n.Midi);
            var (l, r) = ((float)Math.Sqrt((1 - n.Pan) / 2), (float)Math.Sqrt((1 + n.Pan) / 2));
            var decay = Math.Exp(-1 / (n.Decay * Rate));
            var (decay2, decay3) = (Math.Exp(-1 / (n.Decay * 0.45 * Rate)), Math.Exp(-1 / (n.Decay * 0.25 * Rate)));
            double e1 = 1, e2 = 1, e3 = 1, p1 = 0, p2 = 0.37, p3 = 0;
            var rise = n.Rise * Rate;
            for (var i = (int)(n.At * Rate); i < frames; i++)
            {
                var t = i - n.At * Rate;
                float x;
                if (n.Bell)
                {
                    x = (float)(e1 * AmbientTheme.S(p1) + 0.24 * e2 * AmbientTheme.S(p1 * 2 % 1) + 0.06 * e3 * AmbientTheme.S(p1 * 3 % 1));
                    (e2, e3) = (e2 * decay2, e3 * decay3);
                }
                else
                {
                    x = (float)(e1 * (0.5 * (AmbientTheme.S(p1) + AmbientTheme.S(p2)) + 0.3 * AmbientTheme.S(p3)));
                    p2 = (p2 + hz * 1.0021 / Rate) % 1;
                    p3 = (p3 + hz * 1.9986 / Rate) % 1;
                }
                p1 = (p1 + hz / Rate) % 1;
                if (t >= rise) e1 *= decay; // held until it is up
                else x *= (float)(0.5 - 0.5 * Math.Cos(Math.PI * t / rise));
                x *= n.Gain;
                left[i] += x * l;
                right[i] += x * r;
                send[i] += x * (n.Midi < 48 ? 0.1f : 0.75f);
            }
        }

        var room = new AmbientTheme.Room();
        var stereo = new short[frames * 2];
        var end = (int)(1.2 * Rate); // the last of the echo fades out, so it never just stops
        for (var i = 0; i < frames; i++)
        {
            room.Process(send[i], out var wl, out var wr);
            var fade = Math.Min(1, (frames - i) / (float)end);
            fade *= fade * Level;
            stereo[i * 2] = AmbientTheme.ToShort(fade * (0.95f * left[i] + 1.1f * wl));
            stereo[i * 2 + 1] = AmbientTheme.ToShort(fade * (0.95f * right[i] + 1.1f * wr));
        }
        return stereo;
    }

    // ---------- Playing it ----------

    private static readonly Lock Gate = new();
    private static MediaPlayer? _player;
    private static long _began;
    private static bool _stopped;

    /// <summary>Plays it, in step with an opening that began <paramref name="ago"/> ms ago when it is ready: making it and
    /// waking Windows' media player happen off the UI thread, and what the picture is already past is left out.</summary>
    public static void Play()
    {
        lock (Gate) (_stopped, _began) = (false, Environment.TickCount64);
        Task.Run(Start);
    }

    private static void Start()
    {
        try
        {
            var samples = Make();
            var made = Environment.TickCount64 - _began;
            var player = new MediaPlayer { AutoPlay = false, AudioCategory = MediaPlayerAudioCategory.GameMedia, Volume = Muted ? 0 : 1 };
            player.CommandManager.IsEnabled = false; // not in Windows' media controls
            player.MediaOpened += (_, _) =>
            {
                lock (Gate) if (_stopped) return;
                try { player.Play(); } catch (COMException) { }
                App.Note($"console: opening sound after {Environment.TickCount64 - _began} ms (made in {made} ms)");
            };
            player.MediaEnded += (_, _) => Close(player);
            player.MediaFailed += (_, e) =>
            {
                App.Note($"console: opening sound could not play ({e.Error})");
                Close(player);
            };
            lock (Gate)
            {
                if (_stopped) { player.Dispose(); return; }
                _player = player;
            }
            player.Source = MediaSource.CreateFromMediaStreamSource(Stream(samples));
        }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        {
            App.Note($"console: no opening sound ({e.Message})"); // Windows' sound isn't up yet: the picture goes on without
        }
    }

    /// <summary>The samples, a twentieth of a second at a time. The first ones leave out what the picture is already past.</summary>
    private static MediaStreamSource Stream(short[] samples)
    {
        const int piece = Rate / 20 * 2;
        var source = new MediaStreamSource(new AudioStreamDescriptor(AudioEncodingProperties.CreatePcm(Rate, 2, 16)))
        {
            CanSeek = false,
            BufferTime = TimeSpan.FromMilliseconds(150),
        };
        int at = -1, sent = 0;
        source.Starting += (_, e) => e.Request.SetActualStartPosition(TimeSpan.Zero);
        source.SampleRequested += (_, e) =>
        {
            if (at < 0) at = Math.Min(samples.Length, (int)((Environment.TickCount64 - _began) * Rate / 1000) * 2);
            var count = Math.Min(piece, samples.Length - at);
            if (count <= 0) return; // no sample: that was the end
            var bytes = new byte[count * 2];
            var part = MemoryMarshal.Cast<byte, short>(bytes.AsSpan());
            samples.AsSpan(at, count).CopyTo(part);
            if (sent == 0) // cut into: a quick fade in instead of a click
                for (var i = 0; i < part.Length; i++) part[i] = (short)(part[i] * ((float)i / part.Length));
            var sample = MediaStreamSample.CreateFromBuffer(bytes.AsBuffer(), TimeSpan.FromTicks(sent / 2 * TimeSpan.TicksPerSecond / Rate));
            sample.Duration = TimeSpan.FromTicks(count / 2 * TimeSpan.TicksPerSecond / Rate);
            (at, sent) = (at + count, sent + count);
            e.Request.Sample = sample;
        };
        return source;
    }

    /// <summary>The opening was skipped, or the window went behind another: out, quickly but without a click.</summary>
    public static async void Stop(int ms = 260)
    {
        MediaPlayer? player;
        lock (Gate)
        {
            _stopped = true;
            player = _player;
        }
        if (player is null) return;
        try
        {
            var from = player.Volume;
            for (var t = 0; t < ms; t += 16)
            {
                var left = 1 - t / (double)ms;
                player.Volume = from * left * left;
                await Task.Delay(16);
            }
        }
        catch (Exception e) when (e is COMException or ObjectDisposedException) { } // it just ended by itself
        Close(player);
    }

    private static void Close(MediaPlayer player)
    {
        lock (Gate)
        {
            if (_player != player) return; // closed already
            _player = null;
        }
        // Not from inside one of its own events.
        Task.Run(() =>
        {
            try
            {
                player.Pause();
                player.Source = null;
                player.Dispose();
            }
            catch (Exception e) when (e is COMException or ObjectDisposedException) { }
        });
    }
}
