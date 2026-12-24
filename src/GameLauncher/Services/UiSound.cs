using System.Runtime.InteropServices;

namespace GameLauncher.Services;

/// <summary>
/// Console mode's sounds: short, soft and quiet, so they say "heard you" without asking for attention, and
/// a small rising chime when a game starts, the one moment worth marking. There are no sound files: each sound
/// is worked out once (sine tones with quick attacks and smooth decays, a few kilobytes of samples) the first
/// time console mode opens, then played straight from memory. A new sound cuts the last one short, which is
/// what quick moves through a row want anyway.
/// </summary>
internal static unsafe partial class UiSound
{
    public enum Kind { Move, Bump, Accept, Back, Open, Close, Toggle, Launch }

    [LibraryImport("winmm.dll", EntryPoint = "PlaySoundW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PlaySound(byte* sound, nint module, uint flags);

    private const uint Async = 0x0001, NoDefault = 0x0002, Memory = 0x0004;

    private const int Rate = 48000;

    /// <summary>Played from memory as they are, so they stay put (pinned) for the life of the launcher.</summary>
    private static byte[][]? _sounds;
    private static int _preparing;

    public static bool On { get; set; } = true;

    /// <summary>Makes the sounds (a few milliseconds) and wakes Windows' sound output with a moment of silence,
    /// so the first real sound isn't late. Off the UI thread: console mode doesn't wait for it, and a sound asked
    /// for before it is ready is simply skipped.</summary>
    public static void Prepare()
    {
        if (Interlocked.Exchange(ref _preparing, 1) == 1) return;
        Task.Run(MakeAll);
    }

    private static void MakeAll()
    {
        var sounds = new byte[Enum.GetValues<Kind>().Length][];
        sounds[(int)Kind.Move] = Make(0.05, t => Tone(t, 0, 1975, 0.006, 0.09) + Tone(t, 0, 3950, 0.003, 0.025));
        sounds[(int)Kind.Bump] = Make(0.09, t => Tone(t, 0, 196, 0.03, 0.2) + Tone(t, 0, 392, 0.012, 0.05));
        sounds[(int)Kind.Accept] = Make(0.24, t => Bell(t, 0, 1046.5, 0.05, 0.08) + Bell(t, 0.04, 1568, 0.07, 0.08));
        sounds[(int)Kind.Back] = Make(0.2, t => Bell(t, 0, 1318.5, 0.04, 0.065) + Bell(t, 0.035, 987.8, 0.06, 0.065));
        sounds[(int)Kind.Open] = Make(0.3, t => Bell(t, 0, 784, 0.07, 0.06) + Bell(t, 0.03, 1174.7, 0.08, 0.055) + Bell(t, 0.06, 1568, 0.08, 0.04));
        sounds[(int)Kind.Close] = Make(0.24, t => Bell(t, 0, 1174.7, 0.05, 0.055) + Bell(t, 0.03, 784, 0.07, 0.055));
        sounds[(int)Kind.Toggle] = Make(0.08, t => Tone(t, 0, 1480, 0.012, 0.1) + Tone(t, 0.018, 2217, 0.01, 0.06));
        sounds[(int)Kind.Launch] = Make(1.1, t =>
            Bell(t, 0, 523.3, 0.32, 0.07) + Bell(t, 0.075, 659.3, 0.32, 0.065)
            + Bell(t, 0.15, 784, 0.34, 0.065) + Bell(t, 0.225, 1046.5, 0.45, 0.07));
        var silence = Make(0.02, _ => 0);
        fixed (byte* p = silence) PlaySound(p, 0, NoDefault | Memory); // synchronous, 20 ms: Windows' output is awake after
        Volatile.Write(ref _sounds, sounds);
    }

    /// <summary>Told of every sound, also with sounds off: some are felt in the controller too.</summary>
    public static Action<Kind>? Felt { get; set; }

    public static void Play(Kind kind)
    {
        Felt?.Invoke(kind);
        if (!On || Volatile.Read(ref _sounds) is not { } sounds) return;
        fixed (byte* p = sounds[(int)kind]) PlaySound(p, 0, Async | NoDefault | Memory);
    }

    /// <summary>A plain sine that starts at <paramref name="at"/> seconds, rises in 1.5 ms and dies away
    /// (<paramref name="decay"/> is how long it takes to fall to about a third).</summary>
    private static double Tone(double t, double at, double hz, double decay, double gain)
    {
        t -= at;
        if (t < 0) return 0;
        var rise = Math.Min(1, t / 0.0015);
        return gain * rise * Math.Exp(-t / decay) * Math.Sin(2 * Math.PI * hz * t);
    }

    /// <summary>A soft bell: the tone with a quiet octave above it, which fades faster, like a struck glass.</summary>
    private static double Bell(double t, double at, double hz, double decay, double gain) =>
        Tone(t, at, hz, decay, gain) + Tone(t, at, hz * 2, decay * 0.4, gain * 0.22) + Tone(t, at, hz * 3, decay * 0.2, gain * 0.06);

    /// <summary>A 16 bit mono WAV in memory, pinned so Windows can play it from there. The last 10 ms fade out,
    /// so nothing ends in a click.</summary>
    private static byte[] Make(double seconds, Func<double, double> sample)
    {
        var count = (int)(seconds * Rate);
        var bytes = GC.AllocateArray<byte>(44 + count * 2, pinned: true);
        void Text(int at, string s) { for (var i = 0; i < 4; i++) bytes[at + i] = (byte)s[i]; }
        void Int(int at, int v) => System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(at), v);
        void Short(int at, short v) => System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(at), v);
        Text(0, "RIFF"); Int(4, 36 + count * 2); Text(8, "WAVE");
        Text(12, "fmt "); Int(16, 16); Short(20, 1); Short(22, 1); Int(24, Rate); Int(28, Rate * 2); Short(32, 2); Short(34, 16);
        Text(36, "data"); Int(40, count * 2);
        var fade = (int)(0.01 * Rate);
        for (var i = 0; i < count; i++)
        {
            var v = sample((double)i / Rate);
            if (i > count - fade) v *= (count - i) / (double)fade;
            Short(44 + i * 2, (short)Math.Round(Math.Clamp(v, -1, 1) * 32767));
        }
        return bytes;
    }
}
