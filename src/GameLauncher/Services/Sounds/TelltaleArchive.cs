using System.Text;

namespace GameLauncher.Services.Sounds;

/// <summary>A Telltale game's archive (".ttarch2"): the names in it and where they are. Packed or locked ones are
/// left alone; the ones with music ("_ms") are neither.</summary>
internal static class TelltaleArchive
{
    public static List<(string Name, long At, long Size)> Files(Stream file)
    {
        var files = new List<(string, long, long)>();
        var head = SoundBank.Bytes(file, 0, 24);
        if (head.Length < 24 || !head.AsSpan(0, 4).SequenceEqual("NCTT"u8) || !head.AsSpan(12, 4).SequenceEqual("4ATT"u8)) return files;
        uint names = SoundBank.U32(head, 16), count = SoundBank.U32(head, 20);
        if (count is 0 or > 100_000 || names > 16_000_000) return files;
        var table = SoundBank.Bytes(file, 24, (int)count * 28);
        var namesAt = 24 + count * 28L;
        var text = SoundBank.Bytes(file, namesAt, (int)names);
        for (var i = 0; i + 28 <= table.Length; i += 28) // a hash, where, how long, 0, and which name
        {
            var at = BitConverter.ToInt64(table, i + 8);
            var name = BitConverter.ToUInt16(table, i + 24) * 65536 + BitConverter.ToUInt16(table, i + 26);
            if (name >= text.Length) continue;
            var rest = text.AsSpan(name);
            var stop = rest.IndexOf((byte)0);
            files.Add((Encoding.ASCII.GetString(stop < 0 ? rest : rest[..stop]), namesAt + names + at, SoundBank.U32(table, i + 16)));
        }
        return files;
    }
}
