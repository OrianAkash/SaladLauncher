using System.Buffers.Binary;
using System.IO.Compression;
using NVorbis;
using NVorbis.Contracts;
using IPacketProvider = NVorbis.Contracts.IPacketProvider;

namespace GameLauncher.Services.Sounds;

/// <summary>An Ogg Vorbis file. Windows itself only plays those with an extra from its store, so the launcher does.</summary>
internal sealed class OggSound : PcmSource
{
    private readonly VorbisReader _reader;

    public OggSound(Stream file)
    {
        _reader = new VorbisReader(new Ending(file), closeOnDispose: true) { ClipSamples = false };
        (Rate, Channels, Frames) = (_reader.SampleRate, _reader.Channels, _reader.TotalSamples);
    }

    /// <summary>Whether it is Vorbis: ".ogg" can hold other kinds, which are left to Windows.</summary>
    public static bool Is(string file)
    {
        try
        {
            using var stream = Files.Open(file);
            var head = SoundBank.Bytes(stream, 0, 64);
            return head.AsSpan().StartsWith("OggS"u8) && head.AsSpan().IndexOf("\u0001vorbis"u8) > 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public override int Read(Span<float> to) => _reader.ReadSamples(to);
    public override void Rewind() => _reader.SeekTo(0);
    public override void Dispose() => _reader.Dispose();

    /// <summary>NVorbis asks for more forever at the end of some damaged files. This says no after a while.</summary>
    private sealed class Ending(Stream inner) : Stream
    {
        private int _nothing;

        private int Count(int read, int wanted)
        {
            _nothing = read == 0 && wanted > 0 ? _nothing + 1 : 0;
            return _nothing > 1000 ? throw new InvalidDataException("damaged Ogg file") : read;
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count), count);
        public override int Read(Span<byte> buffer) => Count(inner.Read(buffer), buffer.Length);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}

/// <summary>
/// A Vorbis sound in an FMOD bank. FMOD leaves out what every Vorbis file starts with and only notes which of its
/// own setups the sound was made with, so those come with the launcher (Assets\vorbis-setups.br, 161 of them, from
/// Fmod5Sharp), and the rest is put in front here. The data is packets, each with its size before it.
/// </summary>
internal sealed class BankVorbis : PcmSource
{
    private readonly Stream _file;
    private readonly BankSound _sound;
    private readonly byte[][] _start;
    private StreamDecoder _decoder;

    /// <param name="file">Closed with this.</param>
    public BankVorbis(Stream file, BankSound sound)
    {
        (_file, _sound) = (file, sound);
        (Rate, Channels, Frames, LoopStart, LoopEnd) = (sound.Rate, sound.Channels, sound.Frames, sound.LoopStart, sound.LoopEnd);
        var setup = Setup(sound.Setup) ?? throw new InvalidDataException($"unknown Vorbis setup {sound.Setup:x8}");
        _start = [First(sound), Comment, setup];
        _decoder = New();
    }

    private StreamDecoder New() => new(new Packets(_file, _sound, _start)) { ClipSamples = false };

    public override int Read(Span<float> to)
    {
        var count = to.Length / Channels * Channels;
        return count == 0 ? 0 : _decoder.Read(to, 0, count);
    }

    public override void Rewind()
    {
        _decoder.Dispose();
        _decoder = New();
    }

    public override void Dispose()
    {
        _decoder.Dispose();
        _file.Dispose();
    }

    private static byte[] First(BankSound sound)
    {
        var bytes = new byte[30];
        bytes[0] = 1;
        "vorbis"u8.CopyTo(bytes.AsSpan(1));
        bytes[11] = (byte)sound.Channels;
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), sound.Rate);
        bytes[28] = 0xB8; // blocks of 256 and 2048, as FMOD always makes them
        bytes[29] = 1;
        return bytes;
    }

    private static readonly byte[] Comment = [3, .. "vorbis"u8, 0, 0, 0, 0, 0, 0, 0, 0, 1];

    // ---------- The setups ----------

    private static readonly Lazy<Dictionary<uint, byte[]>> Setups = new(() =>
    {
        var all = new Dictionary<uint, byte[]>();
        using var packed = typeof(BankVorbis).Assembly.GetManifestResourceStream("vorbis-setups.br")!;
        using var bytes = new MemoryStream();
        using (var unpack = new BrotliStream(packed, CompressionMode.Decompress)) unpack.CopyTo(bytes);
        var data = bytes.ToArray().AsSpan();
        while (data.Length >= 6) // its number, its length, itself
        {
            var length = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
            all[BinaryPrimitives.ReadUInt32LittleEndian(data)] = data.Slice(6, length).ToArray();
            data = data[(6 + length)..];
        }
        return all;
    });

    private static byte[]? Setup(uint number) => Setups.Value.GetValueOrDefault(number);

    public static bool Knows(uint setup) => Setups.Value.ContainsKey(setup);

    // ---------- The packets, as NVorbis asks for them ----------

    private sealed class Packets(Stream file, BankSound sound, byte[][] start) : IPacketProvider
    {
        private int _given;
        private long _at = sound.At;
        private Packet? _next;

        public bool CanSeek => false;
        public int StreamSerial => 0;
        public long GetGranuleCount() => sound.Frames;
        public long SeekTo(long granulePos, int preRoll, GetPacketGranuleCount getPacketGranuleCount) => throw new NotSupportedException();

        public IPacket PeekNextPacket() => (_next ??= Take())!;

        public IPacket GetNextPacket()
        {
            var packet = _next ?? Take();
            _next = null;
            return packet!; // null is how the end is told
        }

        private Packet? Take()
        {
            if (_given < start.Length) return new Packet(start[_given++]);
            var end = sound.At + sound.Size;
            if (_at + 2 > end) return null;
            Span<byte> size = stackalloc byte[2];
            file.Position = _at;
            file.ReadExactly(size);
            var length = BinaryPrimitives.ReadUInt16LittleEndian(size);
            if (length == 0 || _at + 2 + length > end) return null;
            var bytes = new byte[length];
            file.ReadExactly(bytes);
            _at += 2 + length;
            return new Packet(bytes);
        }
    }

    private sealed class Packet(byte[] bytes) : DataPacket
    {
        private int _at;
        protected override int TotalBits => bytes.Length * 8;
        protected override int ReadNextByte() => _at < bytes.Length ? bytes[_at++] : -1;
        public override void Reset()
        {
            _at = 0;
            base.Reset();
        }
    }
}
