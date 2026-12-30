using System.Text;
using GameLauncher.Models;
using Microsoft.Win32;

namespace GameLauncher.Services;

/// <summary>
/// The stores' own launchers, for Turbo: which ones run, which ones a game needs, how each is closed, and how it is
/// started again without its window. A game needs the store it came from, one its link asks for, and any whose files lie
/// in its folder (a Ubisoft game from Steam comes with Ubisoft's). One that a game opens by itself all the same is
/// remembered for that game (TurboSettings.NeededStores).
/// </summary>
/// <param name="Id">What the settings and the session call it.</param>
/// <param name="Name">The name games have as their Source.</param>
/// <param name="Program">How the path of its main program ends.</param>
/// <param name="Links">What links that start a game through it begin with.</param>
/// <param name="Signs">Files (or folders) a game that needs it comes with. * stands for anything.</param>
/// <param name="Quit">What its program is told to quit by itself, or null when it has no such command.</param>
/// <param name="Quiet">What starts it without its window.</param>
/// <param name="Starter">Another program next to it that starts it.</param>
internal sealed record Store(string Id, string Name, string Program, string[] Links, string[] Signs, string? Quit, string Quiet, string? Starter = null)
{
    public static readonly Store[] All =
    [
        new("steam", "Steam", @"\steam.exe", ["steam://"],
            ["steam_api.dll", "steam_api64.dll", "steamclient.dll", "steamclient64.dll", "steam_appid.txt"], "-shutdown", "-silent"),
        new("epic", "Epic", @"\EpicGamesLauncher.exe", ["com.epicgames.launcher://"], [".egstore"], null, "--autostart"),
        new("ea", "EA", @"\EADesktop.exe", ["origin://", "origin2://", "link2ea://"],
            ["Activation.dll", "Activation64.dll", "EAAntiCheat.GameServiceLauncher.exe", "EALink.exe", "installerdata.xml"], null, "-silent", "EALauncher.exe"),
        new("ubisoft", "Ubisoft", @"\upc.exe", ["uplay://", "ubisoftconnect://"],
            ["uplay_r1*.dll", "uplay_r2*.dll", "upc_r1*.dll", "upc_r2*.dll", "uplay_install.*", "UbisoftConnectInstaller.exe"], null, "-uplay_silent"),
        new("gog", "GOG", @"\GalaxyClient.exe", ["goggalaxy://"], ["goggame-*.info"], "/command=shutdown", "/launchViaAutoStart"),
        new("battlenet", "Battle.net", @"\Battle.net.exe", ["battlenet://", "blizzard://"], [".build.info", ".product.db"], "--exec=shutdown", "--autostarted"),
        new("rockstar", "Rockstar", @"\Rockstar Games\Launcher\Launcher.exe", ["rockstar://"],
            ["socialclub*.dll", "title.rgl", "PlayGTAV.exe", "PlayGTAIV.exe", "PlayRDR2.exe", "Rockstar-Games-Launcher.exe", "Social-Club-Setup.exe"], null, ""),
        new("riot", "Riot", @"\RiotClientServices.exe", ["riotclient://"], ["RiotClient*"], null, "--launch-background-mode"),
    ];

    /// <summary>A store's launcher that is open now: its main program, and all of its programs.</summary>
    public sealed record Running(Store Store, string Path, List<(int Pid, string Path)> Programs);

    /// <summary>The ones that are open. Games installed inside a launcher's own folder (Steam's, Ubisoft's) aren't part of it.</summary>
    public static List<Running> Open(IReadOnlyCollection<(int Pid, string Path)> programs)
    {
        var open = new List<Running>();
        foreach (var store in All)
        {
            if (programs.FirstOrDefault(p => store.IsMain(p.Path)).Path is not { } main) continue;
            open.Add(new Running(store, main, programs.Where(p => IsPartOf(main, p.Path)).ToList()));
        }
        return open;
    }

    public bool IsMain(string path) =>
        path.EndsWith(Program, StringComparison.OrdinalIgnoreCase) && !path.Contains(@"\steamapps\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a program belongs to the launcher with this main program.</summary>
    public static bool IsPartOf(string main, string path) =>
        path.StartsWith(Path.GetDirectoryName(main) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
        && !InGames(path[Path.GetDirectoryName(main)!.Length..]);

    private static bool InGames(string path) =>
        path.Contains(@"\steamapps\", StringComparison.OrdinalIgnoreCase) || path.Contains(@"\games\", StringComparison.OrdinalIgnoreCase);

    // ---------- What a game needs ----------

    /// <summary>The stores this game needs, as far as its store, its link and its files say.</summary>
    public static HashSet<Store> NeededBy(Game game, string folder)
    {
        var needed = new HashSet<Store>();
        var link = LinkOf(game.LaunchTarget);
        foreach (var store in All)
            if (store.Name.Equals(game.Source, StringComparison.OrdinalIgnoreCase) || store.IsMain(game.LaunchTarget)
                || store.Links.Any(l => link.Contains(l, StringComparison.OrdinalIgnoreCase))) needed.Add(store);
        if (folder.Contains(@"\steamapps\", StringComparison.OrdinalIgnoreCase)) needed.Add(All[0]);
        if (folder.Contains(@"\Riot Games\", StringComparison.OrdinalIgnoreCase)) needed.Add(All[^1]);

        // By name only, nearest folders first. Big games have tens of thousands of files, so not for longer than this.
        var until = Environment.TickCount64 + 500;
        var folders = new Queue<(string Path, int Depth)>();
        folders.Enqueue((folder, 0));
        while (folders.TryDequeue(out var at) && Environment.TickCount64 < until)
        {
            try
            {
                foreach (var entry in new DirectoryInfo(at.Path).EnumerateFileSystemInfos())
                {
                    foreach (var store in All)
                        if (!needed.Contains(store) && store.Signs.Any(s => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(s, entry.Name))) needed.Add(store);
                    if (entry is DirectoryInfo && at.Depth < 8 && (entry.Attributes & FileAttributes.ReparsePoint) == 0) folders.Enqueue((entry.FullName, at.Depth + 1));
                    if (Environment.TickCount64 >= until) break;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return needed;
    }

    /// <summary>The link itself, or what a shortcut file has in it: a game added by hand can be one.</summary>
    private static string LinkOf(string target)
    {
        if (!target.EndsWith(".url", StringComparison.OrdinalIgnoreCase) && !target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return target;
        try
        {
            if (new FileInfo(target).Length > 100_000) return target;
            return Encoding.Latin1.GetString(File.ReadAllBytes(target)).Replace("\0", ""); // .lnk files have two bytes for a letter
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return target; }
    }

    // ---------- What a store is busy with ----------

    /// <summary>Steam says itself which game it runs. A program that runs without Steam knowing (Wallpaper Engine as the
    /// PC starts) doesn't count.</summary>
    public static bool SteamRunsGame()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "RunningAppID", 0) is int and not 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }
}
