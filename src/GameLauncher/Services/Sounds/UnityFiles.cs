using System.Buffers.Binary;
using System.Text;

namespace GameLauncher.Services.Sounds;

/// <summary>One sound of a Unity game: its name, and where its sound bank is (a file name and a place in it).</summary>
internal sealed record UnityClip(string Name, double Seconds, int Channels, string Source, long At, long Size);

/// <summary>
/// A Unity bundle ("UnityFS"): a few files packed into one, in blocks. Files in it are read where they are, only
/// the blocks that are asked for. Bundles packed with LZMA, which can only be read from the start, are left alone.
/// </summary>
internal sealed class UnityBundle : IDisposable
{
    private readonly Stream _file;
    private readonly (long At, long PackedAt, int Size, int Packed, int How)[] _blocks;
    private readonly long _length;

    public IReadOnlyList<(string Name, long At, long Size)> Files { get; }

    private UnityBundle(Stream file, (long, long, int, int, int)[] blocks, long length, List<(string, long, long)> files) =>
        (_file, _blocks, _length, Files) = (file, blocks, length, files);

    /// <summary>The bundle, or null when it isn't one that can be read. <paramref name="file"/> is closed with it.</summary>
    public static UnityBundle? Open(Stream file)
    {
        try
        {
            if (Read(file) is { } bundle) return bundle;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or IndexOutOfRangeException) { }
        file.Dispose();
        return null;
    }

    private static UnityBundle? Read(Stream file)
    {
        var head = SoundBank.Bytes(file, 0, 256);
        if (!head.AsSpan().StartsWith("UnityFS\0"u8)) return null;
        var p = 8;
        var format = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(p));
        p += 4;
        for (var i = 0; i < 2; i++) p += head.AsSpan(p).IndexOf((byte)0) + 1; // two version texts
        p += 8; // the whole size
        int packed = BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(p)), size = BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(p + 4));
        var flags = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(p + 8));
        p += 12;
        if (packed is <= 0 or > 64_000_000 || size is <= 0 or > 64_000_000) return null;
        long at = format >= 7 ? (p + 15) & ~15 : p;
        byte[] table;
        if ((flags & 0x80) != 0) table = SoundBank.Bytes(file, file.Length - packed, packed); // at the end
        else
        {
            table = SoundBank.Bytes(file, at, packed);
            at += packed;
        }
        if (Unpack(table, size, (int)(flags & 0x3F)) is not { } info) return null;
        if ((flags & 0x200) != 0) at = (at + 15) & ~15L;

        var q = 16; // a hash first
        int Int() { var v = BinaryPrimitives.ReadInt32BigEndian(info.AsSpan(q)); q += 4; return v; }
        long Long() { var v = BinaryPrimitives.ReadInt64BigEndian(info.AsSpan(q)); q += 8; return v; }
        var count = Int();
        if (count is <= 0 or > 1_000_000) return null;
        var blocks = new (long, long, int, int, int)[count];
        long to = 0;
        for (var i = 0; i < count; i++)
        {
            int full = Int(), small = Int();
            var how = BinaryPrimitives.ReadUInt16BigEndian(info.AsSpan(q)) & 0x3F;
            q += 2;
            if (how is not (0 or 2 or 3) || full < 0 || small < 0 || full > 64_000_000) return null;
            blocks[i] = (to, at, full, small, how);
            to += full;
            at += small;
        }
        var files = new List<(string, long, long)>();
        for (var n = Int(); n > 0; n--)
        {
            long start = Long(), length = Long();
            Int(); // flags
            var stop = info.AsSpan(q).IndexOf((byte)0);
            files.Add((Encoding.UTF8.GetString(info, q, stop), start, length));
            q += stop + 1;
        }
        return new UnityBundle(file, blocks, to, files);
    }

    /// <summary>One of the files in it, by name. Closing it leaves the bundle open.</summary>
    public Stream? OpenFile(string name)
    {
        foreach (var f in Files)
            if (f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return new Part(this, f.At, f.Size);
        return null;
    }

    private static byte[]? Unpack(byte[] packed, int size, int how) => how switch
    {
        0 => packed,
        2 or 3 => Lz4(packed, size),
        _ => null,
    };

    /// <summary>LZ4 blocks: runs of plain bytes, each followed by a copy of earlier ones.</summary>
    private static byte[] Lz4(byte[] from, int size)
    {
        var to = new byte[size];
        int p = 0, q = 0;
        while (p < from.Length)
        {
            var token = from[p++];
            var plain = token >> 4;
            if (plain == 15) { byte b; do plain += b = from[p++]; while (b == 255); }
            from.AsSpan(p, plain).CopyTo(to.AsSpan(q));
            p += plain;
            q += plain;
            if (p >= from.Length) break;
            var back = from[p] | from[p + 1] << 8;
            p += 2;
            var copy = (token & 15) + 4;
            if (copy == 19) { byte b; do copy += b = from[p++]; while (b == 255); }
            if (back == 0 || back > q || q + copy > size) throw new InvalidDataException("broken LZ4 block");
            for (; copy > 0; copy--, q++) to[q] = to[q - back]; // may run into what it is writing
        }
        return to;
    }

    private int _lastBlock = -1;
    private byte[] _last = [];

    private int ReadAt(long at, Span<byte> to)
    {
        if (at >= _length) return 0;
        if (_lastBlock < 0 || at < _blocks[_lastBlock].At || at >= _blocks[_lastBlock].At + _blocks[_lastBlock].Size)
        {
            int low = 0, high = _blocks.Length - 1;
            while (low < high)
            {
                var middle = (low + high + 1) / 2;
                if (_blocks[middle].At <= at) low = middle; else high = middle - 1;
            }
            var b = _blocks[low];
            _last = Unpack(SoundBank.Bytes(_file, b.PackedAt, b.Packed), b.Size, b.How)!;
            _lastBlock = low;
        }
        var from = (int)(at - _blocks[_lastBlock].At);
        var count = Math.Min(to.Length, _last.Length - from);
        if (count <= 0) return 0;
        _last.AsSpan(from, count).CopyTo(to);
        return count;
    }

    public void Dispose() => _file.Dispose();

    private sealed class Part(UnityBundle bundle, long start, long length) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get; set; }

        public override int Read(Span<byte> to)
        {
            var count = (int)Math.Min(to.Length, length - Position);
            if (count <= 0) return 0;
            var read = bundle.ReadAt(start + Position, to[..count]);
            Position += read;
            return read;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override long Seek(long offset, SeekOrigin origin) =>
            Position = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => Position + offset, _ => length + offset };
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>A Unity assets file: finds the sounds listed in it (their names and where they are), nothing else.</summary>
internal static class UnityAssets
{
    private const int AudioClip = 83;

    public static List<UnityClip> Clips(Stream file)
    {
        var clips = new List<UnityClip>();
        var head = SoundBank.Bytes(file, 0, 48);
        if (head.Length < 48) return clips;
        var version = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(8));
        if (version is < 17 or > 30 || head[16] != 0) return clips; // Unity 5.5 and later, as PCs write it
        long metaSize, dataAt;
        int at;
        if (version >= 22)
        {
            metaSize = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(20));
            dataAt = BinaryPrimitives.ReadInt64BigEndian(head.AsSpan(32));
            at = 48;
        }
        else
        {
            metaSize = BinaryPrimitives.ReadUInt32BigEndian(head);
            dataAt = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(12));
            at = 20;
        }
        if (metaSize is 0 or > 200_000_000) return clips;
        var meta = SoundBank.Bytes(file, 0, (int)Math.Min(at + metaSize, int.MaxValue));
        var p = at;
        int Int() { var v = BinaryPrimitives.ReadInt32LittleEndian(meta.AsSpan(p)); p += 4; return v; }

        p += meta.AsSpan(p).IndexOf((byte)0) + 1; // Unity's version
        p += 4; // platform
        var trees = meta[p++] != 0;
        var kinds = Int();
        if (kinds is < 0 or > 100_000) return clips;
        var types = new int[kinds];
        for (var i = 0; i < types.Length; i++)
        {
            types[i] = Int();
            p += 3; // stripped, script number
            p += types[i] == 114 ? 32 : 16; // hashes
            if (!trees) continue;
            int nodes = Int(), text = Int();
            p += nodes * (version >= 19 ? 32 : 24) + text;
            if (version < 21) continue;
            var others = Int();
            p += others * 4;
        }
        var objects = Int();
        for (var i = 0; i < objects; i++)
        {
            p = (p + 3) & ~3;
            p += 8; // its number
            long start;
            if (version >= 22)
            {
                start = BinaryPrimitives.ReadInt64LittleEndian(meta.AsSpan(p));
                p += 8;
            }
            else start = (uint)Int();
            var size = Int();
            var type = Int();
            if (type < 0 || type >= types.Length || types[type] != AudioClip || size is < 40 or > 65536) continue;
            if (Clip(SoundBank.Bytes(file, dataAt + start, size)) is { } clip) clips.Add(clip);
        }
        return clips;
    }

    private static UnityClip? Clip(byte[] bytes)
    {
        var p = 0;
        int Int() { var v = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(p)); p += 4; return v; }
        string Text()
        {
            var length = Int();
            var text = Encoding.UTF8.GetString(bytes, p, length);
            p = (p + length + 3) & ~3;
            return text;
        }
        try
        {
            var name = Text();
            p += 4; // how it loads
            var channels = Int();
            p += 8; // rate, bits
            var seconds = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(p));
            p += 4 + 4; // and two yes or no
            p += 4; // which sound of the bank: always the only one
            p += 4; // three yes or no
            var source = Text();
            long at = BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(p)), size = BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(p + 8));
            return source.Length == 0 || at < 0 || size <= 0 ? null : new UnityClip(name, seconds, channels, source, at, size);
        }
        catch (ArgumentException) { return null; } // laid out another way: not one we know
    }
}
