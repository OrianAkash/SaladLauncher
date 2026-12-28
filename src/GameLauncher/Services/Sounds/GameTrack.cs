namespace GameLauncher.Services.Sounds;

/// <summary>
/// A game's own piece of music for console mode: a music file Windows plays by itself, or a sound inside one of
/// the game's files, which the launcher reads in place while it plays (nothing is copied out). Kept in music.json.
/// </summary>
public sealed class GameTrack
{
    /// <summary>The file on disk.</summary>
    public string File { get; set; } = "";

    /// <summary>How to read it: null for a file Windows plays, else one of the names below.</summary>
    public string? Kind { get; set; }

    /// <summary>For a Unity bundle: the name of the file inside it that holds the sound.</summary>
    public string? Inner { get; set; }

    /// <summary>Where the sound bank starts in the file (or in <see cref="Inner"/>).</summary>
    public long At { get; set; }

    /// <summary>Which sound of the bank.</summary>
    public int Index { get; set; }

    /// <summary>What the game's makers called it, for the log.</summary>
    public string? Title { get; set; }

    /// <summary>Brings pieces that are mixed quieter or louder to the same loudness. 0 for not measured.</summary>
    public float Gain { get; set; }

    /// <summary>The file's size and date when it was found: a game that was updated is looked through again.</summary>
    public long Size { get; set; }
    public DateTime Changed { get; set; }

    /// <summary>An FMOD sound bank ("FSB5") with Vorbis in it.</summary>
    public const string Bank = "bank";
    /// <summary>The same inside a Unity bundle.</summary>
    public const string Bundle = "bundle";
    /// <summary>An Ogg Vorbis file.</summary>
    public const string Ogg = "ogg";
    /// <summary>A PlayStation game's home screen sound (ATRAC9).</summary>
    public const string Tile = "at9";

    public string Key => $"{File}|{Inner}|{At}|{Index}";
    public string Name => Title ?? Path.GetFileName(File);

    /// <summary>Notes the file's size and date.</summary>
    public GameTrack Stamped()
    {
        var info = new FileInfo(File);
        (Size, Changed) = (info.Length, info.LastWriteTimeUtc);
        return this;
    }

    public bool StillThere()
    {
        var info = new FileInfo(File);
        return info.Exists && (Kind is null || (info.Length == Size && info.LastWriteTimeUtc == Changed));
    }
}
