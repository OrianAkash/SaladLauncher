using System.Text;
using GameLauncher.Models;

namespace GameLauncher.Scanners;

/// <summary>
/// Games added to Steam with "Add a Non-Steam Game" (emulators, ports, DRM-free installs).
/// Steam keeps them in userdata\&lt;account&gt;\config\shortcuts.vdf (binary VDF) and any custom
/// art in the grid folder next to it. They are started through Steam, so the user's Steam Input,
/// overlay and launch options (e.g. an emulator's game id) keep working.
/// </summary>
public sealed class SteamShortcutScanner : IGameScanner
{
    public string Source => "Steam";

    public IEnumerable<Game> Scan()
    {
        if (SteamScanner.FindSteamPath() is not { } steamPath) yield break;
        var userData = Path.Combine(steamPath, "userdata");
        if (!Directory.Exists(userData)) yield break;

        // One folder per Steam account that has signed in on this PC.
        foreach (var account in Directory.EnumerateDirectories(userData))
        {
            var config = Path.Combine(account, "config");
            var file = Path.Combine(config, "shortcuts.vdf");
            if (!File.Exists(file)) continue;

            Dictionary<string, object> root;
            try { root = BinaryVdf.Parse(File.ReadAllBytes(file)); }
            catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or IndexOutOfRangeException)
            {
                continue; // a half-written or unknown file must not break the whole scan
            }
            if (root.GetValueOrDefault("shortcuts") is not Dictionary<string, object> shortcuts) continue;

            var grid = Path.Combine(config, "grid");
            foreach (var entry in shortcuts.Values.OfType<Dictionary<string, object>>())
                if (ToGame(entry, grid) is { } game) yield return game;
        }
    }

    private Game? ToGame(Dictionary<string, object> s, string grid)
    {
        var name = Str(s, "AppName");
        var exe = Str(s, "Exe")?.Trim('"');
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(exe)) return null;
        if (Int(s, "IsHidden") != 0) return null; // hidden in Steam: hidden here too

        // Newer Steam stores the shortcut's id; older files need it derived from exe + name.
        var appId = s.GetValueOrDefault("appid") is int id ? unchecked((uint)id) : LegacyAppId(Str(s, "Exe") ?? "", name);
        // Steam's 64-bit game id for a shortcut, which steam://rungameid understands.
        var gameId = ((ulong)appId << 32) | 0x02000000;

        var startDir = Str(s, "StartDir")?.Trim('"');
        var lastPlayed = Int(s, "LastPlayTime");

        return new Game
        {
            Id = "steam-shortcut:" + appId,
            Name = name.Trim(),
            Source = Source,
            LaunchTarget = "steam://rungameid/" + gameId,
            InstallDir = !string.IsNullOrEmpty(startDir) ? startDir : Path.GetDirectoryName(exe),
            CoverPath = Art(grid, appId + "p"),
            HeroPath = Art(grid, appId + "_hero"),
            LogoPath = Art(grid, appId + "_logo"),
            LastPlayed = lastPlayed > 0 ? DateTimeOffset.FromUnixTimeSeconds(lastPlayed).LocalDateTime : null,
        };
    }

    private static readonly string[] ArtExtensions = [".png", ".jpg", ".jpeg", ".webp"];

    private static string? Art(string grid, string baseName)
    {
        foreach (var ext in ArtExtensions)
        {
            var f = Path.Combine(grid, baseName + ext);
            if (File.Exists(f)) return f;
        }
        return null;
    }

    /// <summary>How Steam derived a shortcut's id before it stored one: CRC32 of exe + name, top bit set.</summary>
    private static uint LegacyAppId(string exe, string name) =>
        Crc32(Encoding.UTF8.GetBytes(exe + name)) | 0x80000000;

    private static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc >> 1) ^ (0xEDB88320u & (uint)-(int)(crc & 1));
        }
        return ~crc;
    }

    private static string? Str(Dictionary<string, object> s, string key) => s.GetValueOrDefault(key) as string;
    private static int Int(Dictionary<string, object> s, string key) => s.GetValueOrDefault(key) is int i ? i : 0;
}

/// <summary>Reader for Valve's binary KeyValues format (shortcuts.vdf, appinfo-style files).</summary>
internal static class BinaryVdf
{
    // 0x05 (UTF-16 string) never appears in shortcuts.vdf; it falls to the "unknown type" error.
    private const byte Map = 0x00, String = 0x01, Int32 = 0x02, Float32 = 0x03, Pointer = 0x04,
                       Color = 0x06, UInt64 = 0x07, MapEnd = 0x08, Int64 = 0x0A;

    /// <summary>Maps become dictionaries (keys case-insensitive), strings stay strings, int32s become ints.</summary>
    public static Dictionary<string, object> Parse(byte[] data)
    {
        var pos = 0;
        return ReadMap(data, ref pos);
    }

    private static Dictionary<string, object> ReadMap(byte[] d, ref int pos)
    {
        var map = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        while (pos < d.Length)
        {
            var type = d[pos++];
            if (type == MapEnd) break;
            var key = ReadString(d, ref pos);
            switch (type)
            {
                case Map: map[key] = ReadMap(d, ref pos); break;
                case String: map[key] = ReadString(d, ref pos); break;
                case Int32: map[key] = BitConverter.ToInt32(d, pos); pos += 4; break;
                case Float32 or Pointer or Color: pos += 4; break;
                case UInt64 or Int64: pos += 8; break;
                default: throw new InvalidDataException($"Unknown binary VDF value type 0x{type:X2} at {pos - 1}");
            }
        }
        return map;
    }

    private static string ReadString(byte[] d, ref int pos)
    {
        var end = Array.IndexOf(d, (byte)0, pos);
        if (end < 0) throw new InvalidDataException("Unterminated string in binary VDF");
        var s = Encoding.UTF8.GetString(d, pos, end - pos);
        pos = end + 1;
        return s;
    }
}
