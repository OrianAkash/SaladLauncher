namespace GameLauncher.Services.Sounds;

/// <summary>Opens the piece a <see cref="GameTrack"/> names, and measures how loud it is.</summary>
internal static class SoundOf
{
    /// <summary>The decoder for a track. Off the UI thread. Throws when the file has changed
    /// or isn't what it was.</summary>
    public static PcmSource Open(GameTrack track)
    {
        if (track.Kind is null) return new WindowsSound(track.File);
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

    /// <summary>How loud a piece is as a whole, in LUFS, from its first three minutes (well under a second of work).</summary>
    public static double Loud(PcmSource source)
    {
        var ear = new Loudness(source.Rate);
        var tenths = new List<double>();
        var buffer = new float[source.Rate / 10 * source.Channels];
        var stereo = new float[source.Rate / 10 * 2];
        while (tenths.Count < 1800)
        {
            int have = 0, read;
            while (have < buffer.Length && (read = source.Read(buffer.AsSpan(have))) > 0) have += read;
            if (have < buffer.Length) break;
            for (var i = 0; i < stereo.Length / 2; i++)
                (stereo[i * 2], stereo[i * 2 + 1]) = (buffer[i * source.Channels], buffer[i * source.Channels + (source.Channels > 1 ? 1 : 0)]);
            tenths.Add(ear.Energy(stereo));
        }
        var loud = Loudness.Whole(tenths);
        return double.IsFinite(loud) ? loud : throw new InvalidDataException("nothing to hear in it");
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
