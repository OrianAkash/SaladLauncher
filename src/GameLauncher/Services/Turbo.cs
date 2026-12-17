using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameLauncher.Models;

namespace GameLauncher.Services;

/// <summary>
/// Turbo: while a game started from the launcher runs, the PC makes room for it, and everything goes back
/// when the game closes.
/// - Power: the High performance plan (Ultimate Performance if the PC has it), then the user's own plan again.
/// - Windows services: a short fixed list of background services that are safe to pause (search indexing,
///   prefetch, telemetry, update sharing, printing). Pausing needs admin rights, so a small helper (this same
///   program, started with --turbo-services) asks Windows once, pauses them, and starts them again when the
///   game closes. Services are only stopped, never disabled, so restarting the PC brings them back too.
/// - Apps: only the ones the user picked, closed like clicking X (an app with unsaved work asks, and then
///   stays open), and opened again afterwards. Launchers, voice chat, security, drivers, anti cheat, Claude
///   and Windows itself can't be picked.
/// The game is followed by its install folder (see GameWatch: a game that hands over to a store launcher while it
/// starts isn't taken as closed): Turbo ends once nothing from that folder has run for a few seconds. What to put back is written down first (turbo-session.json), so if the launcher crashes it is
/// put right the next time the launcher starts.
/// </summary>
public static class Turbo
{
    private static readonly string DataDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameLauncher");
    private static readonly string SettingsFile = Path.Combine(DataDir, "turbo.json");
    private static readonly string SessionFile = Path.Combine(DataDir, "turbo-session.json");
    private static readonly string LogFile = Path.Combine(DataDir, "turbo.log");

    private const int QuietChecksToEnd = 3; // 2 s apart: a game that restarts itself isn't taken as closed

    /// <summary>Store launchers a game can hand over to while it starts, matched in the program's path.</summary>
    private static readonly string[] StoreLaunchers =
    [
        @"\Steam\steam.exe", @"\Rockstar Games\Launcher\", @"\EA Desktop\", @"\Ubisoft Game Launcher\",
        @"\Battle.net\", @"\Epic Games\Launcher\", @"\GOG Galaxy\",
    ];

    internal static bool IsStoreLauncher(string path) =>
        StoreLaunchers.Any(l => path.Contains(l, StringComparison.OrdinalIgnoreCase));

    // ---------- Settings ----------

    public sealed record PausableService(string Name, string Label, bool OnByDefault);

    /// <summary>The only services Turbo will ever pause. Nothing for sound, input, network, security or games.</summary>
    public static readonly PausableService[] Services =
    [
        new("WSearch", "Search indexing", true),
        new("SysMain", "App preloading", true),
        new("DiagTrack", "Telemetry uploads", true),
        new("DoSvc", "Update sharing", true),
        new("Spooler", "Printing", false),
    ];

    private static TurboSettings? _settings;

    public static TurboSettings Settings
    {
        get
        {
            if (_settings is not null) return _settings;
            try
            {
                if (File.Exists(SettingsFile))
                    _settings = JsonSerializer.Deserialize(File.ReadAllText(SettingsFile), TurboJsonContext.Default.TurboSettings);
            }
            catch (Exception e) when (e is IOException or JsonException) { }
            _settings ??= new TurboSettings { Services = Services.Where(s => s.OnByDefault).Select(s => s.Name).ToList() };
            return _settings;
        }
    }

    public static void SaveSettings() => Write(SettingsFile, JsonSerializer.Serialize(Settings, TurboJsonContext.Default.TurboSettings));

    // ---------- Apps that may be closed ----------

    /// <summary>Program names that are never closed: launchers and stores, voice chat, security, drivers and
    /// their control panels, anti cheat, recording overlays, Claude, Windows, and this launcher.</summary>
    private static readonly HashSet<string> NeverClose = new(StringComparer.OrdinalIgnoreCase)
    {
        "gamelauncher", "claude",
        "steam", "steamwebhelper", "steamservice", "epicgameslauncher", "epicwebhelper", "eadesktop", "eabackgroundservice",
        "origin", "galaxyclient", "galaxyclienthelper", "upc", "ubisoftconnect", "uplay", "battle.net", "agent",
        "riotclientservices", "riotclientux", "xboxpcapp", "gamingservices", "gamebar", "gamebarftserver", "playnite.desktopapp",
        "discord", "discordptb", "discordcanary", "ts3client_win64", "teamspeak", "mumble",
        "msmpeng", "securityhealthsystray", "mbam", "avastui", "avgui", "bdagent", "avp", "nortonui",
        "nvcontainer", "nvidia app", "nvidia share", "nvidia overlay", "amdrsserv", "radeonsoftware", "rtkaudioservice",
        "lghub", "razer synapse 3", "razersynapse", "icue", "steelseriesgg", "steelseriesengine",
        "easyanticheat", "easyanticheat_eos", "beservice", "vgtray", "faceit", "faceitclient",
        "explorer", "taskmgr", "applicationframehost", "systemsettings", "textinputhost", "shellexperiencehost",
        "startmenuexperiencehost", "searchhost", "lockapp", "widgets", "obs64", "obs32",
    };

    private static bool MayClose(string path)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return !NeverClose.Contains(Path.GetFileNameWithoutExtension(path))
               && !path.StartsWith(windows + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
               && !path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) // Store apps can't be reopened by file
               && !path.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
    }

    public sealed record OpenApp(string Path, string Name);

    /// <summary>Apps with a window open now that Turbo may close, by program file, with a readable name.</summary>
    public static List<OpenApp> OpenApps()
    {
        var paths = Native.AppWindows().Select(w => Native.ProcessPath(w.Pid)).OfType<string>()
                          .Where(MayClose).Distinct(StringComparer.OrdinalIgnoreCase);
        return paths.Select(p => new OpenApp(p, AppName(p))).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static string AppName(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            if (info.FileDescription?.Trim() is { Length: > 0 } description) return description;
            if (info.ProductName?.Trim() is { Length: > 0 } product) return product;
        }
        catch (Exception e) when (e is IOException or FileNotFoundException) { }
        return Path.GetFileNameWithoutExtension(path);
    }

    // ---------- A Turbo session ----------

    public static bool Active => File.Exists(SessionFile);

    /// <summary>The folder that tells the game's programs apart, or null when it would be too broad to.</summary>
    public static string? GameFolder(Game game)
    {
        var dir = game.InstallDir;
        if ((dir is null || !Directory.Exists(dir)) && Path.IsPathFullyQualified(game.LaunchTarget) && File.Exists(game.LaunchTarget))
            dir = Path.GetDirectoryName(game.LaunchTarget);
        if (dir is null || !Directory.Exists(dir)) return null;
        dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));

        // A drive, a top folder like C:\Games, or anything Windows or Program Files itself: too many programs.
        if (dir.Count(c => c == Path.DirectorySeparatorChar) < 2) return null;
        string[] broad =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        ];
        foreach (var b in broad.Where(b => b.Length > 0))
            if (dir.Equals(b, StringComparison.OrdinalIgnoreCase)
                || (b == broad[0] && dir.StartsWith(b + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                return null;
        return dir;
    }

    public sealed record Begun(bool PowerChanged, int ServicesPausing, bool ServicesDeclined);

    /// <summary>
    /// Before the game starts: notes what to put back, switches the power plan, and has the helper pause
    /// services (Windows asks for permission here, before the game takes the screen). A second game while
    /// Turbo is already on just joins in.
    /// </summary>
    /// <param name="pauseServices">False in console mode: pausing services needs Windows' permission prompt,
    /// which a controller can't answer. The power plan and the apps still go.</param>
    public static Begun Begin(Game game, string folder, bool pauseServices = true)
    {
        if (LoadSession() is { } running)
        {
            if (!running.Folders.Contains(folder, StringComparer.OrdinalIgnoreCase)) running.Folders.Add(folder);
            running.Game = game.Name;
            SaveSession(running);
            Log($"joined: {game.Name} ({folder})");
            return new Begun(false, 0, false);
        }

        var session = new TurboSession { Game = game.Name, Folders = [folder], Started = DateTime.Now };
        // Launchers already up don't count as opening for this game.
        session.LaunchersBefore = Native.ProcessPaths().Select(p => p.Path).Where(IsStoreLauncher)
                                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!Settings.KeepPowerPlan && Native.ActivePowerPlan() is { } before && FastestPlan() is { } fastest && before != fastest)
        {
            session.PowerBefore = before;
            session.PowerTurbo = fastest;
        }
        SaveSession(session); // first, so a crash from here on is put right on the next start
        if (session.PowerTurbo is { } plan && !Native.SetPowerPlan(plan)) session.PowerTurbo = null;

        // Only services that are running now; the helper starts again exactly the ones it stopped.
        var pause = pauseServices
            ? Settings.Services.Where(n => Services.Any(s => s.Name == n) && Native.IsServiceRunning(n)).ToList()
            : [];
        var declined = false;
        if (pause.Count > 0)
        {
            var dryRun = Environment.GetEnvironmentVariable("GAMELAUNCHER_TURBO_DRYRUN") == "1"; // tests: nothing is stopped
            var psi = new ProcessStartInfo(Environment.ProcessPath!, $"--turbo-services {string.Join(',', pause)}{(dryRun ? " --dry-run" : "")}")
            {
                UseShellExecute = true,
                Verb = dryRun ? "" : "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            try
            {
                Process.Start(psi)?.Dispose();
                session.ServicesHelper = true;
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223) { declined = true; } // "No" on the Windows prompt
        }
        SaveSession(session);
        Log($"begin: {game.Name} ({folder}) power {(session.PowerTurbo is null ? "unchanged" : "high")}, services {(declined ? "declined" : string.Join(',', pause))}");
        return new Begun(session.PowerTurbo is not null, declined ? 0 : pause.Count, declined);
    }

    private static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private static readonly Guid UltimatePerformance = new("e9a42b02-d5df-448d-aa00-03f14749eb61");

    private static Guid? FastestPlan()
    {
        var plans = Native.PowerPlans();
        return plans.Contains(UltimatePerformance) ? UltimatePerformance
             : plans.Contains(HighPerformance) ? HighPerformance
             : null;
    }

    /// <summary>For the settings window: the plan Turbo would switch to (null if the PC has none), and a short note.</summary>
    public static (string? Plan, string Note) PowerChoice()
    {
        var fastest = FastestPlan();
        if (fastest is null) return (null, "This PC has no performance plan");
        var name = fastest == UltimatePerformance ? "Ultimate Performance" : "High performance";
        return (name, Native.ActivePowerPlan() == fastest ? "This PC already uses it" : "Back to your own plan after you play");
    }

    /// <summary>
    /// Once the game is starting: closes the picked apps like clicking X, waits a few seconds for each, and
    /// notes the ones that closed so they come back. Returns how many closed.
    /// </summary>
    public static async Task<int> CloseAppsAsync()
    {
        var picked = new HashSet<string>(Settings.Apps.Where(MayClose), StringComparer.OrdinalIgnoreCase);
        if (picked.Count == 0) return 0;
        var targets = Native.AppWindows()
            .Select(w => (w.Window, w.Pid, Path: Native.ProcessPath(w.Pid)))
            .Where(w => w.Path is not null && picked.Contains(w.Path))
            .ToList();
        foreach (var w in targets) Native.AskToClose(w.Window);

        var apps = targets.Select(t => t.Path!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var stillOpen = apps;
        for (var i = 0; i < 32 && stillOpen.Count > 0; i++) // up to 8 s
        {
            await Task.Delay(250).ConfigureAwait(false);
            var open = Native.AppWindows().Select(w => Native.ProcessPath(w.Pid)).OfType<string>()
                             .ToHashSet(StringComparer.OrdinalIgnoreCase);
            stillOpen = apps.Where(open.Contains).ToList();
        }
        // An app still showing a window is asking about unsaved work, or refused: it stays, and isn't reopened.
        var closed = apps.Except(stillOpen, StringComparer.OrdinalIgnoreCase).ToList();
        if (LoadSession() is { } session)
        {
            foreach (var c in closed) if (!session.Closed.Contains(c, StringComparer.OrdinalIgnoreCase)) session.Closed.Add(c);
            SaveSession(session);
        }
        Log($"closed: {string.Join(", ", closed.Select(Path.GetFileName))}{(stillOpen.Count > 0 ? $"; stayed open: {string.Join(", ", stillOpen.Select(Path.GetFileName))}" : "")}");
        return closed.Count;
    }

    /// <summary>
    /// Follows the game by its folder. Returns true when it ran and closed, false when it never showed up or
    /// Turbo already ended elsewhere.
    /// </summary>
    public static async Task<bool> WaitForGameToCloseAsync(CancellationToken cancel)
    {
        var watch = new GameWatch(DateTime.UtcNow, QuietChecksToEnd, TimeSpan.Zero);
        while (true)
        {
            await Task.Delay(2000, cancel).ConfigureAwait(false);
            if (LoadSession() is not { } session) return false;
            var was = watch.Last;
            switch (Check(watch, session))
            {
                case GameWatch.State.Playing when was != GameWatch.State.Playing:
                    Log($"playing: {session.Game}");
                    break;
                case GameWatch.State.Over:
                    return true;
                case GameWatch.State.NeverStarted:
                    Log($"never started: {session.Game}");
                    return false;
            }
        }
    }

    private static GameWatch.State Check(GameWatch watch, TurboSession session)
    {
        var paths = OtherProcessPaths();
        var opened = paths.Any(p => IsStoreLauncher(p) && !session.LaunchersBefore.Contains(p, StringComparer.OrdinalIgnoreCase));
        return watch.Check(DateTime.UtcNow, GameRunning(paths, session.Folders), opened);
    }

    private static List<string> OtherProcessPaths()
    {
        var self = Environment.ProcessPath;
        return Native.ProcessPaths().Select(p => p.Path)
                     .Where(p => !p.Equals(self, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private static bool GameRunning(List<string> paths, List<string> folders)
    {
        var inside = folders.Select(f => f + Path.DirectorySeparatorChar).ToArray(); // once, not once per process
        foreach (var p in paths)
            foreach (var f in inside)
                if (p.StartsWith(f, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public sealed record Ended(bool PowerRestored, int AppsReopened);

    /// <summary>
    /// Puts everything back: the power plan (unless the user picked another one meanwhile), the closed apps,
    /// and, by removing the session, the services (the helper is watching for that).
    /// </summary>
    /// <param name="minimized">Console mode: apps come back minimized, so they don't cover the console screen.</param>
    public static Ended End(bool minimized = false)
    {
        if (LoadSession() is not { } session) return new Ended(false, 0);
        var power = false;
        if (session.PowerTurbo is { } turbo && session.PowerBefore is { } before && Native.ActivePowerPlan() == turbo)
            power = Native.SetPowerPlan(before);

        var reopened = 0;
        var open = Native.AppWindows().Select(w => Native.ProcessPath(w.Pid)).OfType<string>()
                         .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var app in session.Closed.Where(a => !open.Contains(a) && File.Exists(a)))
        {
            try
            {
                Process.Start(new ProcessStartInfo(app)
                {
                    UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(app),
                    WindowStyle = minimized ? ProcessWindowStyle.Minimized : ProcessWindowStyle.Normal,
                })?.Dispose();
                reopened++;
            }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
        }
        try { File.Delete(SessionFile); } catch (IOException) { }
        Log($"end: power {(power ? "restored" : "unchanged")}, reopened {reopened}");
        return new Ended(power, reopened);
    }

    /// <summary>On start: a session left by a crash. Returns true when its game is still running (keep following
    /// it); otherwise everything is put back now.</summary>
    public static bool Recover()
    {
        if (LoadSession() is not { } session) return false;
        if (GameRunning(OtherProcessPaths(), session.Folders)) return true;
        Log("recovering a session the launcher didn't finish");
        End();
        return false;
    }

    // ---------- The services helper (runs elevated, without a window) ----------

    /// <summary>
    /// GameLauncher.exe --turbo-services WSearch,SysMain [--dry-run]. Pauses the listed services (only ones from
    /// <see cref="Services"/>), then waits until Turbo ends: the launcher removed the session, or the game's
    /// folder has been quiet (if the launcher is gone), at most 12 hours. Then it starts again exactly the
    /// services it stopped.
    /// </summary>
    public static int RunServicesHelper(string list, bool dryRun)
    {
        var names = list.Split(',', StringSplitOptions.RemoveEmptyEntries)
                        .Where(n => Services.Any(s => s.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var stopped = new List<string>();
        foreach (var name in names)
            if (Native.IsServiceRunning(name) && (dryRun || Native.StopService(name))) stopped.Add(name);
        Log($"helper{(dryRun ? " (dry run)" : "")}: paused {string.Join(',', stopped)}");

        // Normally the launcher ends Turbo by removing the session. If the launcher is gone, the helper follows the
        // game itself, a little slower to give up than the launcher, so the launcher always gets to go first.
        var start = DateTime.UtcNow;
        var watch = new GameWatch(start, QuietChecksToEnd + 2, TimeSpan.FromMinutes(1));
        while (DateTime.UtcNow - start < TimeSpan.FromHours(12))
        {
            Thread.Sleep(2000);
            if (LoadSession() is not { } session) break; // the launcher put everything back
            if (Check(watch, session) is GameWatch.State.Over or GameWatch.State.NeverStarted) break;
        }

        var restarted = stopped.Where(n => dryRun || Native.StartServiceAgain(n)).ToList();
        Log($"helper{(dryRun ? " (dry run)" : "")}: started again {string.Join(',', restarted)}");
        return 0;
    }

    // ---------- Files ----------

    private static TurboSession? LoadSession()
    {
        try
        {
            return File.Exists(SessionFile)
                ? JsonSerializer.Deserialize(File.ReadAllText(SessionFile), TurboJsonContext.Default.TurboSession)
                : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private static void SaveSession(TurboSession session) =>
        Write(SessionFile, JsonSerializer.Serialize(session, TurboJsonContext.Default.TurboSession));

    private static void Write(string file, string text)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, text);
            File.Move(tmp, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static readonly Lock LogLock = new();

    /// <summary>A short record of what Turbo did, for when something didn't come back.</summary>
    public static void Log(string line)
    {
        lock (LogLock)
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                if (File.Exists(LogFile) && new FileInfo(LogFile).Length > 200_000) File.Delete(LogFile);
                File.AppendAllText(LogFile, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {line}\n");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}

public sealed class TurboSettings
{
    public bool On { get; set; }
    /// <summary>The user has saved the Turbo settings once, so turning Turbo on no longer opens them.</summary>
    public bool Chosen { get; set; }
    /// <summary>Leave the power plan alone (the default is to switch to the fastest one).</summary>
    public bool KeepPowerPlan { get; set; }
    public List<string> Services { get; set; } = [];
    /// <summary>Program files of the apps to close.</summary>
    public List<string> Apps { get; set; } = [];
}

/// <summary>What to put back when the game closes, written before anything is changed.</summary>
public sealed class TurboSession
{
    public string Game { get; set; } = "";
    public List<string> Folders { get; set; } = [];
    public DateTime Started { get; set; }
    public Guid? PowerBefore { get; set; }
    public Guid? PowerTurbo { get; set; }
    public List<string> Closed { get; set; } = [];
    /// <summary>Store launchers that were already running when Turbo began.</summary>
    public List<string> LaunchersBefore { get; set; } = [];
    public bool ServicesHelper { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(TurboSettings))]
[JsonSerializable(typeof(TurboSession))]
internal sealed partial class TurboJsonContext : JsonSerializerContext;
