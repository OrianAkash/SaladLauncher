namespace GameLauncher.Services.Sounds;

/// <summary>A sound decoded piece by piece while it plays: interleaved samples from -1 to 1.</summary>
internal abstract class PcmSource : IDisposable
{
    public int Rate { get; protected init; }
    public int Channels { get; protected init; }

    /// <summary>Its length in frames, or 0 when that is only known once it ends.</summary>
    public long Frames { get; protected init; }

    /// <summary>The part to repeat, in frames; the whole piece when the end is 0.</summary>
    public long LoopStart { get; protected init; }
    public long LoopEnd { get; protected init; }

    /// <summary>Fills whole frames and says how many samples it was; 0 at the end.</summary>
    public abstract int Read(Span<float> to);

    /// <summary>Back to the first frame.</summary>
    public abstract void Rewind();

    public abstract void Dispose();
}

/// <summary>
/// A <see cref="PcmSource"/> as an endless stream of 16 bit stereo, for ConsoleMusic: it goes round at the loop the
/// game's makers marked, else from the end to the start.
/// </summary>
internal sealed class EndlessSound(PcmSource source, float gain) : IDisposable
{
    private readonly Lock _gate = new();
    private readonly float[] _buffer = new float[4096 / source.Channels * source.Channels];
    private int _have, _used;
    private long _frame;
    private bool _over, _closed;

    public int Rate => source.Rate;

    /// <summary>Fills <paramref name="to"/> (left, right, left...). Silence once it is closed or broken.</summary>
    public void Fill(Span<short> to)
    {
        lock (_gate)
        {
            var at = 0;
            while (at + 1 < to.Length)
            {
                if (_used >= _have && !More()) break;
                var left = _buffer[_used];
                var right = source.Channels > 1 ? _buffer[_used + 1] : left;
                _used += source.Channels;
                to[at++] = Short(left);
                to[at++] = Short(right);
            }
            to[at..].Clear();
        }
    }

    private short Short(float x) => (short)Math.Clamp(x * gain * 32767f, short.MinValue, short.MaxValue);

    /// <summary>Call inside the gate.</summary>
    private bool More()
    {
        if (_over) return false;
        try { if (Next()) return true; }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            App.Note($"console: music stopped, its file can't be read any more ({e.GetType().Name})"); // updated meanwhile
        }
        _over = true;
        return false;
    }

    private bool Next()
    {
        for (var turns = 0; turns < 2; turns++)
        {
            var end = source.LoopEnd > 0 ? source.LoopEnd : source.Frames;
            var want = _buffer.Length;
            if (end > 0) want = (int)Math.Min(want, (end - _frame) * source.Channels);
            _have = want <= 0 ? 0 : source.Read(_buffer.AsSpan(0, want));
            _used = 0;
            if (_have > 0)
            {
                _frame += _have / source.Channels;
                return true;
            }
            if (_frame == 0) return false; // nothing in it at all
            source.Rewind();
            _frame = 0;
            while (_frame < source.LoopStart)
            {
                var skip = source.Read(_buffer.AsSpan(0, (int)Math.Min(_buffer.Length, (source.LoopStart - _frame) * source.Channels)));
                if (skip <= 0) break;
                _frame += skip / source.Channels;
            }
        }
        return false;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_closed) return;
            _closed = _over = true;
            _have = _used = 0;
            source.Dispose();
        }
    }
}
