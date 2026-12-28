using System.Buffers.Binary;
using System.Text;

namespace GameLauncher.Services.Sounds;

/// <summary>One sound of a <see cref="SoundBank"/>: what it is called, how long it is, and where its data is.</summary>
internal sealed record BankSound(string Name, int Rate, int Channels, long Frames, long At, long Size, uint Setup, long LoopStart, long LoopEnd)
{
    public double Seconds => Frames / (double)Rate;
}

/// <summary>
/// Reads the table of an FMOD sound bank ("FSB5"), the way most games made with FMOD or Unity keep their sounds:
/// a list of sounds with their names, then the sounds themselves. Only the table is read, never the sounds. A bank
/// that is locked doesn't start with "FSB5" and is left alone, and so is one that doesn't hold Vorbis.
/// </summary>
internal static class SoundBank
{
    private static readonly int[] Rates = [4000, 8000, 11000, 11025, 16000, 22050, 24000, 32000, 44100, 48000, 96000];
    private const uint Vorbis = 15;

    /// <summary>The sounds of the bank at <paramref name="at"/>, or none when it isn't one we can play.</summary>
    public static List<BankSound> Read(Stream file, long at)
    {
        var sounds = new List<BankSound>();
        var head = Bytes(file, at, 64);
        if (head.Length < 60 || !head.AsSpan(0, 4).SequenceEqual("FSB5"u8)) return sounds;
        uint version = U32(head, 4), count = U32(head, 8), headers = U32(head, 12), names = U32(head, 16), data = U32(head, 20), codec = U32(head, 24);
        if (codec != Vorbis || count is 0 or > 50_000 || headers > 32_000_000 || names > 16_000_000) return sounds;
        var headAt = at + (version == 0 ? 64 : 60);
        var table = Bytes(file, headAt, (int)headers);
        var text = Bytes(file, headAt + headers, (int)names);
        var dataAt = headAt + headers + names;

        var p = 0;
        for (var i = 0; i < count && p + 8 <= table.Length; i++)
        {
            var bits = BinaryPrimitives.ReadUInt64LittleEndian(table.AsSpan(p));
            p += 8;
            var more = (bits & 1) != 0;
            var rate = (int)((bits >> 1) & 15) is var r && r < Rates.Length ? Rates[r] : 48000;
            var channels = ((bits >> 5) & 3) switch { 0 => 1, 1 => 2, 2 => 6, _ => 8 };
            var offset = (long)((bits >> 7) & 0x7FFFFFF) * 32;
            var frames = (long)(bits >> 34);
            uint setup = 0;
            long loopStart = 0, loopEnd = 0;
            while (more && p + 4 <= table.Length)
            {
                var chunk = U32(table, p);
                p += 4;
                more = (chunk & 1) != 0;
                var size = (int)((chunk >> 1) & 0xFFFFFF);
                if (p + size > table.Length) return sounds;
                switch (chunk >> 25)
                {
                    case 1 when size >= 1: channels = table[p]; break;
                    case 2 when size >= 4: rate = (int)U32(table, p); break;
                    case 3 when size >= 8: (loopStart, loopEnd) = (U32(table, p), U32(table, p + 4) + 1L); break;
                    case 11 when size >= 4: setup = U32(table, p); break;
                }
                p += size;
            }
            var name = "";
            if (i * 4 + 4 <= text.Length && U32(text, i * 4) is var n && n < text.Length)
            {
                var rest = text.AsSpan((int)n);
                var stop = rest.IndexOf((byte)0);
                name = Encoding.UTF8.GetString(stop < 0 ? rest : rest[..stop]);
            }
            if (rate <= 0) rate = 48000;
            if (loopEnd > frames || loopEnd - loopStart < rate) (loopStart, loopEnd) = (0, 0); // no loop, or a click of one
            sounds.Add(new BankSound(name, rate, channels, frames, dataAt + offset, 0, setup, loopStart, loopEnd));
        }
        // A sound ends where the next one starts.
        var order = sounds.Select(s => s.At).Append(dataAt + data).Distinct().Order().ToList();
        for (var i = 0; i < sounds.Count; i++)
        {
            var next = order.BinarySearch(sounds[i].At) + 1;
            sounds[i] = sounds[i] with { Size = next < order.Count ? order[next] - sounds[i].At : 0 };
        }
        return sounds;
    }

    /// <summary>Where the sound banks start in an FMOD Studio ".bank" file, which wraps them (RIFF, "SND " parts).</summary>
    public static List<long> Inside(Stream file, long at, long length)
    {
        var found = new List<long>();
        var head = Bytes(file, at, 12);
        if (head.Length < 12) return found;
        if (head.AsSpan(0, 4).SequenceEqual("FSB5"u8)) return [at];
        if (!head.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !head.AsSpan(8, 4).SequenceEqual("FEV "u8)) return found;
        var end = Math.Min(at + length, at + 8 + U32(head, 4));
        for (var p = at + 12; p + 8 <= end;)
        {
            var part = Bytes(file, p, 8);
            if (part.Length < 8) break;
            var size = U32(part, 4);
            if (part.AsSpan(0, 4).SequenceEqual("SND "u8))
            {
                var start = Bytes(file, p + 8, (int)Math.Min(size, 128)); // padded, so the bank starts on a round number
                var bank = start.AsSpan().IndexOf("FSB5"u8);
                if (bank >= 0) found.Add(p + 8 + bank);
            }
            p += 8 + size + (size & 1);
        }
        return found;
    }

    internal static byte[] Bytes(Stream file, long at, int count)
    {
        if (at < 0 || at >= file.Length || count <= 0) return [];
        var bytes = new byte[Math.Min(count, file.Length - at)];
        file.Position = at;
        file.ReadExactly(bytes);
        return bytes;
    }

    internal static uint U32(byte[] bytes, int at) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at));
}
