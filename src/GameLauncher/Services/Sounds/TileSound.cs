using System.Buffers.Binary;
using LibAtrac9;

namespace GameLauncher.Services.Sounds;

/// <summary>
/// The sound a PlayStation game brings for its place on the console's home screen (sce_sys\snd0.at9): just what
/// console mode wants. It is ATRAC9 in a RIFF file, about two megabytes, read into memory whole.
/// </summary>
internal sealed class TileSound : PcmSource
{
    private readonly byte[] _data;
    private readonly byte[] _config;
    private readonly int _delay;
    private Atrac9Decoder _decoder;
    private readonly short[][] _block;
    private readonly byte[] _packet;
    private int _next, _have, _used, _skip;
    private long _left;

    public TileSound(Stream file)
    {
        byte[] all;
        using (file)
        {
            if (file.Length > 64_000_000) throw new InvalidDataException("too large for a home screen sound");
            all = SoundBank.Bytes(file, 0, (int)file.Length);
        }
        var bytes = all.AsSpan();
        if (all.Length < 12 || !bytes.StartsWith("RIFF"u8)) throw new InvalidDataException("not RIFF");
        byte[]? config = null, data = null;
        long frames = 0, loopStart = 0, loopEnd = 0;
        for (var p = 12; p + 8 <= all.Length;)
        {
            var id = bytes.Slice(p, 4);
            var part = bytes.Slice(p + 8, (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(bytes[(p + 4)..]), (uint)(all.Length - p - 8)));
            if (id.SequenceEqual("fmt "u8) && part.Length >= 48 && part.Slice(24, 4).SequenceEqual((ReadOnlySpan<byte>)[0xD2, 0x42, 0xE1, 0x47]))
                config = part.Slice(44, 4).ToArray();
            else if (id.SequenceEqual("fact"u8) && part.Length >= 4)
            {
                frames = BinaryPrimitives.ReadUInt32LittleEndian(part);
                if (part.Length >= 12) _delay = (int)BinaryPrimitives.ReadUInt32LittleEndian(part[8..]);
            }
            else if (id.SequenceEqual("smpl"u8) && part.Length >= 52 && BinaryPrimitives.ReadUInt32LittleEndian(part[28..]) > 0)
                (loopStart, loopEnd) = (BinaryPrimitives.ReadUInt32LittleEndian(part[44..]), BinaryPrimitives.ReadUInt32LittleEndian(part[48..]) + 1L);
            else if (id.SequenceEqual("data"u8)) data = part.ToArray();
            p += 8 + part.Length + (part.Length & 1);
        }
        _config = config ?? throw new InvalidDataException("not ATRAC9");
        _data = data ?? throw new InvalidDataException("no sound in it");
        _decoder = New();
        var made = _decoder.Config;
        (Rate, Channels) = (made.SampleRate, made.ChannelCount);
        _packet = new byte[made.SuperframeBytes];
        _block = new short[Channels][];
        for (var i = 0; i < Channels; i++) _block[i] = new short[made.SuperframeSamples];
        if (frames <= 0) frames = (long)(_data.Length / made.SuperframeBytes) * made.SuperframeSamples - _delay;
        Frames = frames;
        // The loop counts the delay in; one that isn't all inside is left out.
        (loopStart, loopEnd) = (Math.Max(0, loopStart - _delay), loopEnd - _delay);
        if (loopEnd > loopStart + Rate && loopEnd <= frames) (LoopStart, LoopEnd) = (loopStart, loopEnd);
        Rewind();
    }

    private Atrac9Decoder New()
    {
        var decoder = new Atrac9Decoder();
        decoder.Initialize(_config);
        return decoder;
    }

    public override int Read(Span<float> to)
    {
        var at = 0;
        while (at + Channels <= to.Length && _left > 0)
        {
            if (_used >= _have)
            {
                if (_next + _packet.Length > _data.Length) break;
                _data.AsSpan(_next, _packet.Length).CopyTo(_packet);
                _next += _packet.Length;
                _decoder.Decode(_packet, _block);
                (_used, _have) = (0, _block[0].Length);
                var skip = Math.Min(_skip, _have);
                (_used, _skip) = (skip, _skip - skip);
                continue;
            }
            for (var c = 0; c < Channels; c++) to[at++] = _block[c][_used] / 32768f;
            _used++;
            _left--;
        }
        return at;
    }

    public override void Rewind()
    {
        _decoder = New();
        (_next, _have, _used, _skip, _left) = (0, 0, 0, _delay, Frames);
    }

    public override void Dispose() { }
}
