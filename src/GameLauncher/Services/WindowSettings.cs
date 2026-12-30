using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameLauncher.Services;

/// <summary>Where the window was when it wasn't maximized, in pixels, and whether it was.</summary>
public sealed record WindowPlace(int Left, int Top, int Width, int Height, bool Maximized);

/// <summary>What belongs to the window itself (window.json).</summary>
public sealed class WindowSettings
{
    /// <summary>The window goes out of the way when a game is started from it.</summary>
    public bool MinimizeAfterLaunch { get; set; } = true;
    /// <summary>Null until it was moved, sized or closed for the first time.</summary>
    public WindowPlace? Place { get; set; }

    private static readonly string SettingsFile = Path.Combine(App.DataDir, "window.json");
    private static WindowSettings? _current;

    public static WindowSettings Current
    {
        get
        {
            if (_current is not null) return _current;
            try
            {
                if (File.Exists(SettingsFile))
                    _current = JsonSerializer.Deserialize(File.ReadAllText(SettingsFile), WindowJsonContext.Default.WindowSettings);
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
            return _current ??= new WindowSettings();
        }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(App.DataDir);
            var tmp = SettingsFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, WindowJsonContext.Default.WindowSettings));
            File.Move(tmp, SettingsFile, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(WindowSettings))]
internal sealed partial class WindowJsonContext : JsonSerializerContext;
