using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameLauncher.Services;

/// <summary>
/// Quick launch's settings (quick.json): the shortcut that opens the search box from anywhere (QuickWindow), and
/// whether closing the window keeps the launcher in the tray, where the shortcut still works.
/// </summary>
internal static class QuickLaunch
{
    private static readonly string SettingsFile = Path.Combine(App.DataDir, "quick.json");
    private static QuickSettings? _settings;

    public static QuickSettings Settings
    {
        get
        {
            if (_settings is not null) return _settings;
            try
            {
                if (File.Exists(SettingsFile))
                    _settings = JsonSerializer.Deserialize(File.ReadAllText(SettingsFile), QuickJsonContext.Default.QuickSettings);
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
            _settings ??= new QuickSettings();
            if (!_settings.Shortcut.IsUsable) _settings.Shortcut = Shortcut.Default;
            return _settings;
        }
    }

    public static void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(App.DataDir);
            var tmp = SettingsFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Settings, QuickJsonContext.Default.QuickSettings));
            File.Move(tmp, SettingsFile, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

public sealed class QuickSettings
{
    /// <summary>The shortcut opens the search box from anywhere.</summary>
    public bool On { get; set; } = true;
    public Shortcut Shortcut { get; set; } = Shortcut.Default;
    /// <summary>Closing the window keeps the launcher in the tray. Off: it closes for real.</summary>
    public bool StayInTray { get; set; } = true;
    /// <summary>The first time the window closes to the tray, Windows says where it went. Once is enough.</summary>
    public bool ToldAboutTray { get; set; }
}

/// <summary>A key with Ctrl, Alt or Shift, numbered the way RegisterHotKey takes them.</summary>
public readonly partial record struct Shortcut(uint Modifiers, uint Key)
{
    public const uint Alt = 1, Ctrl = 2, Shift = 4;

    /// <summary>Ctrl + Alt + G, G for games. Three keys on purpose: Ctrl or Alt with Space or a letter are things
    /// people press while playing (crouch and jump), and the shortcut works over games too.</summary>
    public static Shortcut Default => new(Ctrl | Alt, 'G');

    /// <summary>Needs Ctrl or Alt: a key on its own, or with Shift, is typing.</summary>
    [JsonIgnore]
    public bool IsUsable => (Modifiers & (Ctrl | Alt)) != 0 && (Modifiers & ~(Ctrl | Alt | Shift)) == 0 && Key is > 0 and < 255 && !IsModifier(Key);

    /// <summary>Shift, Ctrl, Alt, the Windows keys and Caps Lock: held with another key, never the key itself.</summary>
    public static bool IsModifier(uint key) => key is 0x10 or 0x11 or 0x12 or 0x14 or 0x5B or 0x5C or (>= 0xA0 and <= 0xA5);

    /// <summary>"Ctrl + Alt + G"</summary>
    public override string ToString()
    {
        var parts = new List<string>(4);
        if ((Modifiers & Ctrl) != 0) parts.Add("Ctrl");
        if ((Modifiers & Alt) != 0) parts.Add("Alt");
        if ((Modifiers & Shift) != 0) parts.Add("Shift");
        parts.Add(KeyName(Key));
        return string.Join(" + ", parts);
    }

    /// <summary>What Windows calls the key on this keyboard.</summary>
    private static unsafe string KeyName(uint key)
    {
        if (key is (>= '0' and <= '9') or (>= 'A' and <= 'Z')) return ((char)key).ToString();
        var scan = MapVirtualKeyW(key, 4 /* MAPVK_VK_TO_VSC_EX: arrows and the like say they are extended keys */);
        var name = stackalloc char[64];
        var length = GetKeyNameTextW((int)((scan & 0xFF) << 16 | ((scan & 0xFF00) != 0 ? 1u << 24 : 0)), name, 64);
        return length > 0 ? new string(name, 0, length) : $"Key {key}";
    }

    [LibraryImport("user32.dll")]
    private static partial uint MapVirtualKeyW(uint code, uint type);

    [LibraryImport("user32.dll")]
    private static unsafe partial int GetKeyNameTextW(int scan, char* name, int size);
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(QuickSettings))]
internal sealed partial class QuickJsonContext : JsonSerializerContext;
