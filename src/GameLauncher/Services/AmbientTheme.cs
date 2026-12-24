namespace GameLauncher.Services;

/// <summary>
/// Console mode's own music, for games that bring none of their own: a slow, warm wash of chords with a soft
/// bell now and then, in a big room. It is made here while it plays (no file, nothing borrowed), so it costs no
/// download and never repeats exactly: four chords in D (D major nine, B minor eleven, G major with a raised
/// eleventh, A add nine) over a falling bass, eleven seconds each. Notes the next chord shares are held over, the
/// others fade out while the new ones fade in, so the chords melt into each other. The bells pick notes that fit
/// the chord, at random moments, left or right, mostly heard in the room's echo.
/// About one percent of one core while it plays: sines come from a table, and the room is the classic Freeverb
/// (eight combs and four all passes a side, public domain).
/// </summary>
internal sealed class AmbientTheme
{
    public const int Rate = 48000;

    private const int TableSize = 4096;
    private static readonly float[] Sine = MakeSine();

    private static float[] MakeSine()
    {
        var table = new float[TableSize + 1];
        for (var i = 0; i <= TableSize; i++) table[i] = (float)Math.Sin(2 * Math.PI * i / TableSize);
        return table;
    }

    internal static float S(double phase)
    {
        var x = phase * TableSize;
        var i = (int)x;
        var f = (float)(x - i);
        return Sine[i] + (Sine[i + 1] - Sine[i]) * f;
    }

    internal static double Hz(int midi) => 440 * Math.Pow(2, (midi - 69) / 12.0);

    /// <summary>Each chord: its bass note, the notes held in the middle, and the notes the bells may ring (MIDI).</summary>
    private static readonly (int Bass, int[] Pad, int[] Bells)[] Chords =
    [
        (38, [57, 61, 64, 66], [74, 76, 78, 81, 85]), // D major nine: A C# E F# over D
        (35, [57, 62, 64, 66], [71, 74, 76, 78, 81]), // B minor eleven: A D E F# over B
        (31, [59, 62, 66, 73], [71, 73, 74, 78, 83]), // G major, raised eleventh: B D F# C# over G
        (33, [59, 61, 64, 69], [69, 71, 73, 76, 81]), // A add nine: B C# E A over A
    ];

    private const double ChordSeconds = 11;

    /// <summary>Overall loudness: about 23 dB under full scale on average, peaks near 8 dB under.</summary>
    private const float Level = 2f;

    /// <summary>One held note: two sines a few cents apart (a slow shimmer), a soft octave and a softer twelfth.</summary>
    private sealed class Held
    {
        public int Note;
        public double Inc1, Inc2, Inc3, Inc4, P1, P2, P3, P4;
        public float Level, Target, Up, Down, Gain, Octave, Twelfth, Left, Right, Send;
        public double Swell, SwellInc; // a slow rise and fall of its own, so the chord breathes
    }

    /// <summary>One bell: three partials that die away at different speeds, like a struck glass.</summary>
    private sealed class Bell
    {
        public bool Live;
        public double Inc, P1, P2, P3;
        public float E1, E2, E3, D1, D2, D3, Rise, Gain, Left, Right;
    }

    private readonly List<Held> _held = [];
    private readonly Bell[] _bells = [new(), new(), new(), new(), new(), new()];
    private readonly Room _room = new();
    private readonly Random _random = new(17);
    private readonly Lock _gate = new();
    private long _frame;
    private int _chord = -1;
    private long _nextChord;
    private long _nextBell = (long)(Rate * 3.5);
    private long _echoAt = -1;
    private int _lastBell = -1;
    private double _bright, _brightInc = 1.0 / (Rate * 23);

    /// <summary>The next stretch of the music as 16 bit stereo, left and right in turn.</summary>
    public void Fill(Span<short> stereo)
    {
        lock (_gate)
        {
            for (var i = 0; i + 1 < stereo.Length; i += 2)
            {
                Step(out var l, out var r);
                stereo[i] = ToShort(l);
                stereo[i + 1] = ToShort(r);
            }
        }
    }

    internal static short ToShort(float x) => (short)Math.Clamp(MathF.Round(x * 32767), -32767, 32767);

    private void Step(out float outL, out float outR)
    {
        if (_frame >= _nextChord)
        {
            NextChord();
            _nextChord = _frame + (long)(ChordSeconds * Rate);
        }
        if (_frame >= _nextBell) RingBell(echo: false);
        if (_frame == _echoAt) RingBell(echo: true);

        // The octaves come and go a little over about twenty seconds: brighter, then softer.
        _bright += _brightInc;
        if (_bright >= 1) _bright -= 1;
        var bright = 0.7f + 0.3f * S(_bright);

        float l = 0, r = 0, send = 0;
        for (var n = _held.Count - 1; n >= 0; n--)
        {
            var h = _held[n];
            h.Level += (h.Target - h.Level) * (h.Target > h.Level ? h.Up : h.Down);
            if (h.Target == 0 && h.Level < 0.0005f) { _held.RemoveAt(n); continue; }
            h.Swell += h.SwellInc;
            if (h.Swell >= 1) h.Swell -= 1;
            var x = 0.5f * (S(h.P1) + S(h.P2)) + h.Octave * bright * S(h.P3) + h.Twelfth * S(h.P4);
            x *= h.Gain * h.Level * (0.86f + 0.14f * S(h.Swell));
            l += x * h.Left;
            r += x * h.Right;
            send += x * h.Send;
            h.P1 += h.Inc1; if (h.P1 >= 1) h.P1 -= 1;
            h.P2 += h.Inc2; if (h.P2 >= 1) h.P2 -= 1;
            h.P3 += h.Inc3; if (h.P3 >= 1) h.P3 -= 1;
            h.P4 += h.Inc4; if (h.P4 >= 1) h.P4 -= 1;
        }

        float bl = 0, br = 0;
        foreach (var b in _bells)
        {
            if (!b.Live) continue;
            b.E1 *= b.D1;
            b.E2 *= b.D2;
            b.E3 *= b.D3;
            var rise = b.Rise < 1 ? (b.Rise += 1f / (Rate * 0.012f)) : 1;
            var x = b.Gain * Math.Min(rise, 1) * (b.E1 * S(b.P1) + 0.26f * b.E2 * S(b.P2) + 0.07f * b.E3 * S(b.P3));
            bl += x * b.Left;
            br += x * b.Right;
            b.P1 += b.Inc; if (b.P1 >= 1) b.P1 -= 1;
            b.P2 += b.Inc * 2; if (b.P2 >= 1) b.P2 -= 1;
            b.P3 += b.Inc * 3; if (b.P3 >= 1) b.P3 -= 1;
            if (b.E1 < 0.0003f) b.Live = false;
        }
        send += 0.9f * (bl + br);

        _room.Process(send, out var wl, out var wr);
        outL = Level * (0.82f * l + 0.55f * bl + wl);
        outR = Level * (0.82f * r + 0.55f * br + wr);
        _frame++;
    }

    private void NextChord()
    {
        _chord = (_chord + 1) % Chords.Length;
        var (bass, pad, _) = Chords[_chord];
        foreach (var h in _held) h.Target = 0;
        Hold(bass, bass: true);
        foreach (var note in pad) Hold(note, bass: false);
    }

    /// <summary>Keeps a note the chords share; starts a new one otherwise.</summary>
    private void Hold(int note, bool bass)
    {
        foreach (var h in _held)
            if (h.Note == note) { h.Target = 1; return; }
        var f = Hz(note);
        // Low notes in the middle, the others spread a little to either side.
        var pan = bass ? 0 : Math.Clamp((note - 63) / 14.0, -0.45, 0.45) * (note % 2 == 0 ? 1 : -1);
        var held = new Held
        {
            Note = note,
            Inc1 = f / Rate,
            Inc2 = f * 1.0021 / Rate,
            Inc3 = f * 2 * 0.9993 / Rate,
            Inc4 = f * 3 / Rate,
            P2 = _random.NextDouble(),
            P3 = _random.NextDouble(),
            Target = 1,
            Up = Coef(bass ? 2.6 : 1.7),
            Down = Coef(bass ? 2.8 : 2.4),
            Gain = bass ? 0.085f : 0.05f,
            Octave = bass ? 0.55f : 0.22f,
            Twelfth = bass ? 0.08f : 0.05f,
            Left = (float)Math.Sqrt((1 - pan) / 2),
            Right = (float)Math.Sqrt((1 + pan) / 2),
            Send = bass ? 0.08f : 0.6f,
            Swell = _random.NextDouble(),
            SwellInc = (0.05 + 0.07 * _random.NextDouble()) / Rate,
        };
        _held.Add(held);
    }

    /// <summary>Per sample share for a smooth approach that gets about two thirds of the way in <paramref name="seconds"/>.</summary>
    private static float Coef(double seconds) => (float)(1 - Math.Exp(-1 / (seconds * Rate)));

    private void RingBell(bool echo)
    {
        var notes = Chords[Math.Max(_chord, 0)].Bells;
        int pick;
        if (echo && _lastBell >= 0) pick = Math.Clamp(_lastBell + (_random.Next(2) == 0 ? -1 : 1), 0, notes.Length - 1);
        else
        {
            do pick = _random.Next(notes.Length); while (pick == _lastBell && notes.Length > 1);
        }
        _lastBell = pick;

        var bell = Array.Find(_bells, b => !b.Live) ?? _bells.MinBy(b => b.E1)!;
        var decay = 2.2 + 1.4 * _random.NextDouble();
        var pan = (_random.NextDouble() * 2 - 1) * 0.65;
        bell.Live = true;
        bell.Inc = Hz(notes[pick]) / Rate;
        bell.P1 = bell.P2 = bell.P3 = 0;
        bell.E1 = bell.E2 = bell.E3 = 1;
        bell.D1 = (float)Math.Exp(-1 / (decay * Rate));
        bell.D2 = (float)Math.Exp(-1 / (decay * 0.45 * Rate));
        bell.D3 = (float)Math.Exp(-1 / (decay * 0.25 * Rate));
        bell.Rise = 0;
        bell.Gain = (float)((echo ? 0.026 : 0.04) + 0.016 * _random.NextDouble());
        bell.Left = (float)Math.Sqrt((1 - pan) / 2);
        bell.Right = (float)Math.Sqrt((1 + pan) / 2);

        if (!echo)
        {
            _nextBell = _frame + (long)((2.6 + 3.9 * _random.NextDouble()) * Rate);
            // Now and then a second, softer note answers the first.
            _echoAt = _random.NextDouble() < 0.3 ? _frame + (long)((0.3 + 0.15 * _random.NextDouble()) * Rate) : -1;
        }
    }

    /// <summary>
    /// The room: Jezar's Freeverb (public domain), tuned for 48 kHz. Eight damped combs in parallel and four
    /// all passes in a row for each side, the right side's delays a little longer, so the echo is wide.
    /// </summary>
    internal sealed class Room
    {
        private const float Feedback = 0.93f, Damp = 0.22f, Gain = 0.015f, Wet = 0.95f;
        private static readonly int[] CombLengths = [1116, 1188, 1277, 1356, 1422, 1491, 1557, 1617];
        private static readonly int[] PassLengths = [556, 441, 341, 225];
        private const int Spread = 23;

        private readonly Comb[] _combL, _combR;
        private readonly Pass[] _passL, _passR;

        public Room()
        {
            static int Scaled(int length) => (int)Math.Round(length * Rate / 44100.0);
            _combL = CombLengths.Select(n => new Comb(Scaled(n))).ToArray();
            _combR = CombLengths.Select(n => new Comb(Scaled(n + Spread))).ToArray();
            _passL = PassLengths.Select(n => new Pass(Scaled(n))).ToArray();
            _passR = PassLengths.Select(n => new Pass(Scaled(n + Spread))).ToArray();
        }

        public void Process(float input, out float left, out float right)
        {
            input *= Gain;
            float l = 0, r = 0;
            for (var i = 0; i < _combL.Length; i++)
            {
                l += _combL[i].Process(input);
                r += _combR[i].Process(input);
            }
            for (var i = 0; i < _passL.Length; i++)
            {
                l = _passL[i].Process(l);
                r = _passR[i].Process(r);
            }
            left = l * Wet;
            right = r * Wet;
        }

        private sealed class Comb(int length)
        {
            private readonly float[] _buffer = new float[length];
            private int _at;
            private float _low;

            public float Process(float input)
            {
                var output = _buffer[_at];
                _low = output * (1 - Damp) + _low * Damp;
                _buffer[_at] = input + _low * Feedback;
                if (++_at == _buffer.Length) _at = 0;
                return output;
            }
        }

        private sealed class Pass(int length)
        {
            private readonly float[] _buffer = new float[length];
            private int _at;

            public float Process(float input)
            {
                var delayed = _buffer[_at];
                _buffer[_at] = input + delayed * 0.5f;
                if (++_at == _buffer.Length) _at = 0;
                return delayed - input;
            }
        }
    }
}
