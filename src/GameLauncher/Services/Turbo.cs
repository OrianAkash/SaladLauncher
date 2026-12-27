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
/// - The other open apps: slowed down so the game goes first (see OtherApps).
/// The game is followed by its install folder (see GameWatch: a game that hands over to a store launcher while it
/// starts isn't taken as closed): Turbo ends once nothing from that folder has run for a few seconds.
/// Putting everything back never depends on the launcher alone. What to put back is written down before it is
/// changed (turbo-session.json), and a second small copy of this program (--turbo-guard, no window) stands by: if
/// the launcher is closed, updated, ended or crashes while the game runs, the guard follows the game to its end and
/// puts everything back. Both helpers also put things back when the user shuts down or signs out mid game: Windows'
/// Fast Startup keeps stopped services stopped and the power plan switched over a normal shut down.
/// </summary>
public static class Turbo
{
    private static readonly string SettingsFile = Path.Combine(App.DataDir, "turbo.json");
    private static readonly string SessionFile = Path.Combine(App.DataDir, "turbo-session.json");
    private static readonly string LogFile = Path.Combine(App.DataDir, "turbo.log");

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
        "riotclientservices", "riotclientux", "xboxpcapp", "xboxpcappft", "gamingservices", "gamebar", "gamebarftserver", "playnite.desktopapp",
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
        return !NeverClose.Contains(Path.GetFileNameWithoutExtension(path))
               && !path.StartsWith(WindowsFolder, StringComparison.OrdinalIgnoreCase)
               && !path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) // Store apps can't be reopened by file
               && !path.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>More that never gets slowed: things whose work has to be on time while a game runs.</summary>
    private static readonly HashSet<string> KeepSpeed = new(StringComparer.OrdinalIgnoreCase)
    {
        // music
        "spotify", "applemusic", "itunes", "tidal", "amazon music", "vlc", "foobar2000", "musicbee", "aimp",
        // controllers, keys and macros
        "ds4windows", "rewasd", "rewasdengine", "betterjoy", "betterjoyforcemu", "joytokey", "x360ce", "autohotkey", "autohotkey64",
        "logioptionsplus", "logioptionsplus_agent",
        // VR
        "vrserver", "vrcompositor", "vrmonitor", "ovrserver_x64", "oculusclient", "virtualdesktop.streamer",
        // streaming, recording and frame pacing
        "streamlabs obs", "streamlabs desktop", "sunshine", "parsecd", "rtss", "rtsshooksloader64", "msiafterburner", "losslessscaling",
        "capframex", "specialk", "skif", "medal", "nvidia broadcast",
        // cooling
        "fancontrol", "argusmonitor", "hwinfo64",
        // voice
        "zoom", "ms-teams", "whatsapp", "telegram", "slack",
    };

    private static readonly string[] KeepSpeedPlaces =
    [
        @"\Steam\", @"\Rockstar Games\", @"\Riot Vanguard\", "EasyAntiCheat", "BattlEye",
        @"\NVIDIA Corporation\", @"\AMD\", @"\LGHUB\", @"\Razer\", @"\Corsair\", @"\SteelSeries\",
    ];

    /// <summary>Whether a program is never slowed: Windows, this launcher, launchers and stores, voice chat, music,
    /// input, VR, streaming, cooling, drivers, security and anti cheat.</summary>
    internal static bool KeepsItsSpeed(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return (NeverClose.Contains(name) && !name.Equals("claude", StringComparison.OrdinalIgnoreCase))
               || KeepSpeed.Contains(name)
               || name.StartsWith("SaladLauncher", StringComparison.OrdinalIgnoreCase)
               || path.StartsWith(WindowsFolder, StringComparison.OrdinalIgnoreCase)
               || IsStoreLauncher(path)
               || KeepSpeedPlaces.Any(p => path.Contains(p, StringComparison.OrdinalIgnoreCase));
    }

    private static readonly string WindowsFolder =
        Environment.GetFolderPath(Environment.SpecialFolder.Windows) + Path.DirectorySeparatorChar;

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

    /// <param name="NoFolder">It isn't on for this game: nothing tells when that one closes.</param>
    public sealed record Begun(bool PowerChanged, int ServicesPausing, bool ServicesDeclined, bool NoFolder = false);

    /// <summary>
    /// Before the game starts: notes what to put back, switches the power plan, and has the helper pause
    /// services (Windows asks for permission here, before the game takes the screen). A second game while
    /// Turbo is already on just joins in.
    /// </summary>
    /// <param name="pauseServices">False in console mode: pausing services needs Windows' permission prompt,
    /// which a controller can't answer. The power plan and the apps still go.</param>
    public static Begun Begin(Game game, string folder, bool pauseServices = true)
    {
        var joined = Change(running =>
        {
            if (!running.Folders.Contains(folder, StringComparer.OrdinalIgnoreCase)) running.Folders.Add(folder);
            running.Game = game.Name;
            running.Playing = false; // the new one is still starting
            // Something of this game that was open before Turbo began isn't one of the other apps any more.
            var own = running.Slowed.Where(a => a.Path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList();
            OtherApps.RestoreAll(own);
            running.Slowed.RemoveAll(own.Contains);
        });
        if (joined)
        {
            Log($"joined: {game.Name} ({folder})");
            return new Begun(false, 0, false);
        }

        var session = new TurboSession { Game = game.Name, Folders = [folder], Started = DateTime.Now, Owner = Environment.ProcessId };
        // Launchers already up don't count as opening for this game.
        session.LaunchersBefore = Native.ProcessPaths().Select(p => p.Path).Where(IsStoreLauncher)
                                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!Settings.KeepPowerPlan && Native.ActivePowerPlan() is { } before && FastestPlan() is { } fastest && before != fastest)
        {
            session.PowerBefore = before;
            session.PowerTurbo = fastest;
        }
        SaveSession(session); // first, so whatever happens from here on is put right
        StartGuard();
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
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223) { declined = true; } // "No" on the Windows prompt
        }
        Change(s => s.PowerTurbo = session.PowerTurbo); // unless it was switched off while Windows was asking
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

    /// <summary>Once the game is starting: closes the picked apps, then slows down the ones that stay.</summary>
    public static async Task MakeRoomAsync()
    {
        await CloseAppsAsync().ConfigureAwait(false);
        if (!Settings.KeepAppSpeed) SlowOtherApps();
    }

    /// <summary>Slows the other open apps (OtherApps). Written down before any is changed.</summary>
    internal static void SlowOtherApps(Func<string, bool>? only = null)
    {
        var slowed = new List<SlowedApp>();
        var on = Change(session =>
        {
            if (session.Slowed.Count > 0) return; // a second game joined in: done already
            session.Slowed = slowed = OtherApps.Find(session.Started, session.Folders, only);
            SaveSession(session);
            foreach (var app in slowed) OtherApps.Slow(app);
        });
        if (on && slowed.Count > 0)
            Log($"slowed {slowed.Count} programs: {string.Join(", ", slowed.Select(a => Path.GetFileNameWithoutExtension(a.Path)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))}");
    }

    /// <summary>Closes the picked apps like clicking X, waits a few seconds for each, and notes the ones that closed
    /// so they come back.</summary>
    private static async Task CloseAppsAsync()
    {
        var picked = new HashSet<string>(Settings.Apps.Where(MayClose), StringComparer.OrdinalIgnoreCase);
        if (picked.Count == 0) return;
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
        Change(session =>
        {
            foreach (var c in closed) if (!session.Closed.Contains(c, StringComparer.OrdinalIgnoreCase)) session.Closed.Add(c);
        });
        Log($"closed: {string.Join(", ", closed.Select(Path.GetFileName))}{(stillOpen.Count > 0 ? $"; stayed open: {string.Join(", ", stillOpen.Select(Path.GetFileName))}" : "")}");
    }

    /// <summary>
    /// Follows the game by its folder. Returns true when it ran and closed, false when it never showed up or
    /// Turbo already ended elsewhere.
    /// </summary>
    public static async Task<bool> WaitForGameToCloseAsync(CancellationToken cancel)
    {
        var watch = new GameWatch(DateTime.UtcNow, QuietChecksToEnd, TimeSpan.Zero, LoadSession()?.Playing ?? false);
        while (true)
        {
            await Task.Delay(2000, cancel).ConfigureAwait(false);
            if (LoadSession() is not { } session) return false;
            var was = watch.Last;
            switch (Check(watch, session))
            {
                case GameWatch.State.Playing when was != GameWatch.State.Playing:
                    Change(s => s.Playing = true);
                    Log($"playing: {session.Game}");
                    break;
                case GameWatch.State.Over:
                    return true;
                case GameWatch.State.NeverStarted:
                    Log($"never started: {session.Game}");
                    return false;
            }
            FollowFront();
        }
    }

    /// <summary>Turbo is on for this game right now.</summary>
    public static bool IsOnFor(Game game) =>
        LoadSession() is { } session && GameFolder(game) is { } folder && session.Folders.Contains(folder, StringComparer.OrdinalIgnoreCase);

    /// <summary>Follows a game Turbo stays out of, the same way but without a session: nothing on the PC changes. True
    /// when it ran and closed, false when it never showed up.</summary>
    public static async Task<bool> WaitForFolderToCloseAsync(string folder, CancellationToken cancel)
    {
        var session = new TurboSession { Folders = [folder], LaunchersBefore = OtherProcessPaths().Where(IsStoreLauncher).ToList() };
        var watch = new GameWatch(DateTime.UtcNow, QuietChecksToEnd, TimeSpan.Zero);
        while (true)
        {
            await Task.Delay(2000, cancel).ConfigureAwait(false);
            if (Check(watch, session) is var state and (GameWatch.State.Over or GameWatch.State.NeverStarted))
                return state == GameWatch.State.Over;
        }
    }

    /// <summary>The app in front runs at its own speed (OtherApps), as long as Turbo is on.</summary>
    private static void FollowFront() => Exclusive(() =>
    {
        if (LoadSession() is { } session) OtherApps.FollowFront(session.Slowed);
    });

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
    /// <param name="reopen">False when Windows is shutting down: closed apps stay closed.</param>
    public static Ended End(bool minimized = false, bool reopen = true)
    {
        var ended = new Ended(false, 0);
        Exclusive(() => ended = PutBack(minimized, reopen)); // the launcher and its guard never both do it
        return ended;
    }

    private static Ended PutBack(bool minimized, bool reopen)
    {
        if (LoadSession() is not { } session) return new Ended(false, 0);
        var sped = OtherApps.RestoreAll(session.Slowed);
        var power = false;
        if (session.PowerTurbo is { } turbo && session.PowerBefore is { } before && Native.ActivePowerPlan() == turbo)
            power = Native.SetPowerPlan(before);

        var reopened = 0;
        var open = Native.AppWindows().Select(w => Native.ProcessPath(w.Pid)).OfType<string>()
                         .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var app in session.Closed.Where(a => reopen && !open.Contains(a) && File.Exists(a)))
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
        try { File.Delete(SessionFile); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Log($"end: power {(power ? "restored" : "unchanged")}, reopened {reopened}{(session.Slowed.Count > 0 ? $", {sped} programs back to their own speed ({session.Slowed.Count - sped} had closed)" : "")}");
        return new Ended(power, reopened);
    }

    /// <summary>On start: a session from before (the launcher was closed or crashed mid game). Returns true when its
    /// game is still running (follow it from here); otherwise everything is put back now.</summary>
    public static bool Recover()
    {
        if (LoadSession() is not { } session || LauncherRunning(session.Owner)) return false; // another launcher has it
        if (GameRunning(OtherProcessPaths(), session.Folders))
        {
            if (!Change(s => s.Owner = Environment.ProcessId)) return false; // the guard just finished it
            StartGuard();
            return true;
        }
        Log("recovering a session the launcher didn't finish");
        End();
        return false;
    }

    private static bool LauncherRunning(int pid) =>
        pid != Environment.ProcessId && string.Equals(Native.ProcessPath(pid), Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);

    // ---------- The guard (runs without a window, no admin rights) ----------

    /// <summary>Starts the guard for this launcher's session.</summary>
    private static void StartGuard()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--turbo-guard {Environment.ProcessId}") { UseShellExecute = false })?.Dispose();
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { Log($"guard did not start: {e.Message}"); }
    }

    /// <summary>
    /// SaladLauncher.exe --turbo-guard &lt;the launcher's process id&gt;. Does nothing while the launcher runs, and leaves
    /// once Turbo ended. If the launcher goes first, it follows the game to its end and puts everything back; a
    /// launcher started again meanwhile takes over.
    /// </summary>
    public static int RunGuard(int launcher)
    {
        GameWatch? watch = null;
        HelperLoop.Run(2000, () =>
        {
            if (LoadSession() is not { } session || session.Owner != launcher) return false; // over, or another launcher has it
            if (LauncherRunning(launcher)) return true;
            if (watch is null)
            {
                Log("guard: the launcher is gone, following the game from here");
                watch = new GameWatch(DateTime.UtcNow, QuietChecksToEnd, TimeSpan.Zero, session.Playing);
            }
            if (Check(watch, session) is GameWatch.State.Over or GameWatch.State.NeverStarted)
            {
                End();
                return false;
            }
            FollowFront();
            return true;
        },
        shuttingDown: () =>
        {
            Log("guard: Windows is shutting down");
            End(reopen: false);
        });
        return 0;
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
        // Noted as soon as Windows takes the request: a service that needs longer to stop still has to be started again.
        var stopped = new List<string>();
        foreach (var name in names)
            if (Native.IsServiceRunning(name) && (dryRun || Native.StopService(name))) stopped.Add(name);
        Log($"helper{(dryRun ? " (dry run)" : "")}: paused {string.Join(',', stopped)}");

        // Normally the launcher ends Turbo by removing the session. If the launcher is gone, the helper follows the
        // game itself, a little slower to give up than the launcher, so the launcher always gets to go first.
        var start = DateTime.UtcNow;
        var watch = new GameWatch(start, QuietChecksToEnd + 2, TimeSpan.FromMinutes(1));
        HelperLoop.Run(2000, () =>
            DateTime.UtcNow - start < TimeSpan.FromHours(12)
            && LoadSession() is { } session // gone: the launcher put everything back
            && Check(watch, session) is not (GameWatch.State.Over or GameWatch.State.NeverStarted),
            shuttingDown: StartAgain);
        StartAgain();
        return 0;

        void StartAgain()
        {
            if (stopped.Count == 0) return;
            // All asked first, then waited for: shutting down leaves only a few seconds.
            if (!dryRun) foreach (var name in stopped) Native.StartServiceAgain(name, wait: false);
            var restarted = stopped.Where(n => dryRun || Native.StartServiceAgain(n)).ToList();
            var missing = stopped.Except(restarted).ToList();
            Log($"helper{(dryRun ? " (dry run)" : "")}: started again {string.Join(',', restarted)}{(missing.Count > 0 ? $"; NOT started: {string.Join(',', missing)}" : "")}");
            stopped.Clear();
        }
    }

    // ---------- Files ----------

    /// <summary>One at a time, across this program's threads and between the launcher and its guard.</summary>
    private static void Exclusive(Action action)
    {
        using var gate = new Mutex(false, @"Local\Salad Launcher Turbo");
        var mine = false;
        try
        {
            try { mine = gate.WaitOne(10_000); }
            catch (AbandonedMutexException) { mine = true; } // the other one ended while it had it
            action();
        }
        finally { if (mine) gate.ReleaseMutex(); }
    }

    /// <summary>Changes the session in one step. False if Turbo isn't on (any more): it is never brought back.</summary>
    private static bool Change(Action<TurboSession> change)
    {
        var on = false;
        Exclusive(() =>
        {
            if (LoadSession() is not { } session) return;
            on = true;
            change(session);
            SaveSession(session);
        });
        return on;
    }

    private static TurboSession? LoadSession()
    {
        try
        {
            if (!File.Exists(SessionFile)) return null;
            // Shared fully, so a check by the guard or the helper never keeps the launcher from writing or removing it.
            using var file = new FileStream(SessionFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize(file, TurboJsonContext.Default.TurboSession);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private static void SaveSession(TurboSession session) =>
        Write(SessionFile, JsonSerializer.Serialize(session, TurboJsonContext.Default.TurboSession));

    private static void Write(string file, string text)
    {
        try
        {
            Directory.CreateDirectory(App.DataDir);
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
                Directory.CreateDirectory(App.DataDir);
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
    /// <summary>Leave other open apps at full speed (the default is to slow them down while a game runs).</summary>
    public bool KeepAppSpeed { get; set; }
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
    /// <summary>The launcher (its process id) that follows the game; the guard steps in once it's gone.</summary>
    public int Owner { get; set; }
    /// <summary>The game has run long enough to count as playing (GameWatch).</summary>
    public bool Playing { get; set; }
    public Guid? PowerBefore { get; set; }
    public Guid? PowerTurbo { get; set; }
    public List<string> Closed { get; set; } = [];
    /// <summary>Store launchers that were already running when Turbo began.</summary>
    public List<string> LaunchersBefore { get; set; } = [];
    /// <summary>The programs Turbo slowed down, with their own values.</summary>
    public List<SlowedApp> Slowed { get; set; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(TurboSettings))]
[JsonSerializable(typeof(TurboSession))]
internal sealed partial class TurboJsonContext : JsonSerializerContext;
