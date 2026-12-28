namespace GameLauncher.Services.Sounds;

/// <summary>Opens the piece a <see cref="GameTrack"/> names, and measures how loud it is.</summary>
internal static class SoundOf
{
    /// <summary>The decoder for a track the launcher plays itself. Off the UI thread. Throws when the file has changed
    /// or isn't what it was.</summary>
    public static PcmSource Open(GameTrack track)
    {
        var file = Files.Open(track.File);
        try
        {
            switch (track.Kind)
            {
                case GameTrack.Ogg: return new OggSound(file);
                case GameTrack.Tile: return new TileSound(file);
                case GameTrack.Bank: return Bank(file, track);
                case GameTrack.Bundle:
                    var bundle = UnityBundle.Open(file) ?? throw new InvalidDataException("not a bundle");
                    return Bank(new Owned(bundle.OpenFile(track.Inner!) ?? throw new InvalidDataException("not in the bundle"), bundle), track);
                default: throw new InvalidDataException($"unknown kind {track.Kind}");
            }
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private static BankVorbis Bank(Stream file, GameTrack track)
    {
        var sounds = SoundBank.Read(file, track.At);
        if (track.Index >= sounds.Count) throw new InvalidDataException("no such sound");
        return new BankVorbis(file, sounds[track.Index]);
    }

    /// <summary>How loud soundtracks are on average, about 17 dB under full scale: the level console mode's music
    /// volume is made for.</summary>
    private const double Usual = 0.141;

    /// <summary>Under this (34 dB under full scale) it is the sound of a room behind a menu, whatever it is called.</summary>
    private const double Room = 0.02;

    /// <summary>What to multiply a piece with to make it as loud as a soundtrack usually is. Menu music is often mixed
    /// much quieter than an album. From its first three minutes (well under a second of work), without the silence in it.</summary>
    public static float GainFor(PcmSource source)
    {
        var buffer = new float[source.Rate / 10 * source.Channels];
        double sum = 0, peak = 0;
        long counted = 0;
        for (var i = 0; i < 1800; i++)
        {
            int have = 0, read;
            while (have < buffer.Length && (read = source.Read(buffer.AsSpan(have))) > 0) have += read;
            if (have == 0) break;
            double part = 0;
            foreach (var x in buffer.AsSpan(0, have))
            {
                part += x * x;
                peak = Math.Max(peak, Math.Abs(x));
            }
            if (part / have < 1e-6) continue; // under 60 dB: silence
            sum += part;
            counted += have;
        }
        if (counted == 0) throw new InvalidDataException("nothing to hear in it");
        var level = Math.Sqrt(sum / counted);
        if (level < Room) throw new InvalidDataException("too quiet to be music");
        var gain = Math.Clamp(Usual / level, 0.25, 4);
        return (float)Math.Min(gain, Math.Max(0.25, 0.98 / peak)); // never louder than what fits
    }

    /// <summary>A file in a bundle that closes the bundle with it.</summary>
    private sealed class Owned(Stream inner, IDisposable owner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => inner.Read(buffer);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) owner.Dispose();
            base.Dispose(disposing);
        }
    }
}
