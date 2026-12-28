namespace GameLauncher.Services.Sounds;

/// <summary>
/// Plays a piece as loud as the launcher's own theme, whatever level it was made at. Games' music is mixed anywhere
/// from very loud to barely there, and much of it starts with a quiet minute, which is all that is heard while
/// resting on a game. So one volume per piece isn't enough: this hears a few seconds ahead of what plays and turns the
/// volume slowly up and down, like a hand on the knob. Notes and phrases keep their shape, since it moves over seconds.
/// Nothing is set per game.
/// </summary>
internal sealed class Leveler : IDisposable
{
    /// <summary>The theme's own loudness (<see cref="AmbientTheme"/>), which everything is brought to.</summary>
    public const double Goal = -21;

    private const int Ahead = 60, Back = 30;           // tenths of a second it hears before and after now
    private const int Near = 15, NearBack = 10;         // and the ones that make up a passage
    private const double Quietest = 24;                 // dB under the piece's own level: from there it is a pause, left quiet
    private const double Up = 0.5, Down = 0.8;          // dB in a tenth of a second at most
    private const double Top = 0.9;                     // no peak above this

    private readonly record struct Tenth(float[] Samples, double Energy, double Peak);

    private readonly Lock _gate = new();
    private readonly EndlessSound _sound;
    private readonly Loudness _ear;
    private readonly double _floor;
    private readonly List<Tenth> _tenths = [];          // Back that have played, the one that plays, and what comes
    private readonly double[] _passage = new double[Back + 1 + Ahead - Near]; // what the first look does to each tenth, in dB
    private int _now = -1, _used;
    private double _from, _to = double.NaN;             // the volume at the start and the end of this tenth, in dB
    private bool _closed;

    /// <param name="loud">How loud the piece is as a whole, in LUFS.</param>
    public Leveler(PcmSource source, double loud)
    {
        _sound = new EndlessSound(source);
        _ear = new Loudness(source.Rate);
        _floor = loud - Quietest;
    }

    public int Rate => _sound.Rate;

    /// <summary>Fills <paramref name="to"/> (left, right, left...). Silence once it is closed or broken.</summary>
    public void Fill(Span<short> to)
    {
        lock (_gate)
        {
            var at = 0;
            while (at < to.Length && !_closed)
            {
                if (_now < 0 || _used >= _tenths[_now].Samples.Length) Step();
                var samples = _tenths[_now].Samples;
                double start = Math.Pow(10, _from / 20), end = Math.Pow(10, _to / 20);
                for (; at + 1 < to.Length && _used < samples.Length; _used += 2)
                {
                    var volume = (float)(start + (end - start) * _used / samples.Length) * 32767;
                    to[at++] = (short)(samples[_used] * volume);
                    to[at++] = (short)(samples[_used + 1] * volume);
                }
            }
            to[at..].Clear();
        }
    }

    /// <summary>On to the next tenth of a second, and the volume at its end.</summary>
    private void Step()
    {
        if (_now < 0) // the start, without the silence in front of it
            for (var i = 0; i < 50 && (_tenths.Count == 0 || Loudness.Lufs(_tenths[0].Energy) < Math.Min(-60, _floor)); i++)
            {
                _tenths.Clear();
                _tenths.Add(Next());
            }
        _now++;
        _used = 0;
        while (_tenths.Count <= _now + Ahead) _tenths.Add(Next());
        while (_now > Back)
        {
            _tenths.RemoveAt(0);
            _now--;
        }

        var volume = Volume();
        if (double.IsNaN(_to)) _to = Math.Min(volume, Room(_now));
        _from = _to;
        _to = Math.Clamp(volume, _from - Down, _from + Up);
        // Room for the peaks that come: down in time, never in a jump.
        for (var i = 0; i <= 10; i++) _to = Math.Min(_to, Room(_now + i) + Math.Max(0, i - 1) * 1.5);
        _from = Math.Min(_from, Room(_now));
    }

    /// <summary>How far this tenth can be turned up before it clips, in dB.</summary>
    private double Room(int at) => 20 * Math.Log10(Top / Math.Max(_tenths[at].Peak, 1e-6));

    private double Volume()
    {
        // First every passage to the goal, by the average of what is around it: a loud entry after a quiet passage
        // is still one, only smaller. Then all of it together, which counts loud moments more, like the ear does.
        var last = _now + Ahead - Near;
        double sum = 0;
        for (var i = 0; i <= last; i++) _passage[i] = Goal - Around(i);
        for (var i = 0; i <= last; i++) sum += _tenths[i].Energy * Math.Pow(10, _passage[i] / 10);
        var over = Loudness.Lufs(sum / (last + 1)) - Goal;
        return _passage[_now] - Math.Clamp(over, -6, 12);
    }

    private double Around(int at)
    {
        double sum = 0;
        int from = Math.Max(0, at - NearBack), to = Math.Min(_tenths.Count - 1, at + Near);
        for (var i = from; i <= to; i++)
        {
            // Four tenths at a time, so the gaps between beats don't count as quiet.
            double energy = 0;
            int first = Math.Max(from, i - 1), end = Math.Min(to, i + 2);
            for (var k = first; k <= end; k++) energy += _tenths[k].Energy;
            sum += Math.Max(_floor, Loudness.Lufs(energy / (end - first + 1)));
        }
        return sum / (to - from + 1);
    }

    private Tenth Next()
    {
        var samples = new float[Rate / 10 * 2];
        _sound.Fill(samples);
        double peak = 0;
        foreach (var x in samples) peak = Math.Max(peak, Math.Abs(x));
        return new Tenth(samples, _ear.Energy(samples), peak);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
            _sound.Dispose();
        }
    }
}
