namespace GameLauncher.Services.Sounds;

/// <summary>Opening a game's files so that nothing notices: read only, and the game or its store can still change,
/// replace or delete them meanwhile.</summary>
internal static class Files
{
    public static FileStream Open(string file) =>
        new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
}
