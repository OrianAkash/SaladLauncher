using System.ComponentModel;
using System.Diagnostics;
using GameLauncher.Models;

namespace GameLauncher.Services;

/// <summary>
/// The part of Turbo that closes programs while a game runs, and starts them again after it.
/// - Launchers the game doesn't need (Store.NeededBy): before the game starts, so that a game never talks to one that is
///   just closing. Each quits the way it does by itself where it has a command for that. One that is downloading or
///   updating, or that runs a game, stays open.
/// - The apps the user picked, once the game is starting. A window is closed like clicking X, and an app that asks about
///   unsaved work stays open. An app that is only next to the clock, or goes there when its window closes, is asked to save
///   and quit like when the PC shuts down, and ended if it is still there a few seconds later, which is what Windows does
///   then as well.
/// - What was next to the clock comes back there: with the command Windows starts it with at sign in, or the arguments it
///   was running with. A window it opens all the same goes to the taskbar and is then closed like clicking X, which is how
///   those apps go to the tray. In console mode the screen stays on top of all of it.
/// </summary>
public static partial class Turbo
{
    // ---------- What may be closed ----------

    /// <summary>Tests (GAMELAUNCHER_TURBO_DRYRUN=1) only ever close or slow programs in the folder GAMELAUNCHER_PLAYONLY names, and
    /// without that nothing at all: the launchers and apps the user has open are none of a test's business.</summary>
    private static readonly string? OnlyIn = Environment.GetEnvironmentVariable("GAMELAUNCHER_TURBO_DRYRUN") != "1" ? null
        : Environment.GetEnvironmentVariable("GAMELAUNCHER_PLAYONLY") is { Length: > 3 } own && Path.IsPathFullyQualified(own)
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(own)) + Path.DirectorySeparatorChar
            : "|"; // no path has this in it

    private static bool OffLimits(string path) => OnlyIn is not null && !path.StartsWith(OnlyIn, StringComparison.OrdinalIgnoreCase);

    private static List<(int Pid, string Path)> Programs() => Native.ProcessPaths().Where(p => !OffLimits(p.Path)).ToList();

    /// <summary>Programs that run somebody else's: ending every one of them would take more than the app that was picked.</summary>
    private static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "python", "pythonw", "java", "javaw", "node", "electron", "dotnet", "powershell", "pwsh", "cmd", "conhost", "windowsterminal",
        "wscript", "mshta", "msedgewebview2", "autohotkey", "autohotkey64",
    };

    /// <summary>Browsers stay around without a window by their own choice, and count as closed once their windows are.</summary>
    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "opera_gx", "vivaldi", "zen", "arc",
    };

    /// <summary>Whether an app can be closed all the way, from next to the clock too.</summary>
    private static bool MayQuit(string path, HashSet<string> tray)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return tray.Contains(path) && MayClose(path) && !Hosts.Contains(name) && !Browsers.Contains(name);
    }

    // ---------- Launchers ----------

    private const int StoresTakeAtMost = 3500; // ms the game waits for them. Mostly they are gone within one or two seconds
    private const int EndStoreAfter = 1200;    // one without a command of its own, that didn't quit when asked
    private const int LookBusy = 600;          // how long they are watched for a download
    private const ulong Busy = 100_000;        // bytes in that time. Idle ones move next to nothing

    /// <summary>Whether a launcher is open that this game may not need, so getting ready can take a moment.</summary>
    public static bool ClosesLaunchers(Game game) =>
        !Settings.KeepLaunchers && !Active && Store.Open(Programs()).Any(o => !o.Store.Name.Equals(game.Source, StringComparison.OrdinalIgnoreCase));

    /// <summary>Closes the launchers this game doesn't need, and returns when they are gone, or after a few seconds.</summary>
    /// <param name="library">The user's games, to tell when a launcher runs one of its own.</param>
    private static void CloseLaunchers(Game game, string folder, IReadOnlyCollection<Game> library)
    {
        if (Settings.KeepLaunchers) return;
        var programs = Programs();
        var open = Store.Open(programs);
        if (open.Count == 0) return;

        var clock = Stopwatch.StartNew();
        var before = open.ToDictionary(o => o.Store, Moved);
        var needed = Store.NeededBy(game, folder);
        var learned = Settings.NeededStores.TryGetValue(game.Id, out var ids) ? ids : [];
        var stay = new List<string>();
        var close = new List<Store.Running>();
        foreach (var o in open)
        {
            var why = needed.Contains(o.Store) ? "needed"
                    : learned.Contains(o.Store.Id) ? "needed last time"
                    : RunsGame(o.Store, programs, library) ? "runs a game"
                    : !o.Programs.Any(p => o.Store.IsMain(p.Path) && Native.MayEnd(p.Pid)) ? "runs as administrator"
                    : null;
            if (why is null) close.Add(o);
            else stay.Add($"{o.Store.Name} ({why})");
        }
        if (close.Count > 0)
        {
            Thread.Sleep((int)Math.Max(0, LookBusy - clock.ElapsedMilliseconds));
            foreach (var o in close.Where(o => Moved(o) - before[o.Store] > Busy * (double)clock.ElapsedMilliseconds / LookBusy).ToList())
            {
                close.Remove(o);
                stay.Add($"{o.Store.Name} (downloading)");
            }
        }
        var gone = close.Count == 0 ? [] : Quit(close, clock);
        Log($"launchers closed: {(gone.Count == 0 ? "none" : string.Join(", ", gone))}{(stay.Count > 0 ? $"; stay open: {string.Join(", ", stay)}" : "")}, {clock.ElapsedMilliseconds} ms");
    }

    private static double Moved(Store.Running open) => open.Programs.Sum(p => (double)(Native.Moved(p.Pid) ?? 0));

    private static bool RunsGame(Store store, List<(int Pid, string Path)> programs, IReadOnlyCollection<Game> library)
    {
        if (store.Id == "steam") return OnlyIn is null && Store.SteamRunsGame();
        var folders = library.Where(g => g.Source.Equals(store.Name, StringComparison.OrdinalIgnoreCase)).Select(GameFolder).OfType<string>().ToList();
        return folders.Count > 0 && GameRunning(programs.Select(p => p.Path).ToList(), folders);
    }

    /// <summary>Asks them all at once. The names of the ones that are gone in time. Steam, GOG and Battle.net quit by
    /// themselves and are never ended: what they still have to do goes on while the game starts.</summary>
    private static List<string> Quit(List<Store.Running> close, Stopwatch clock)
    {
        var back = close.ToDictionary(o => o, o => WayBack(o.Path, o.Programs.Where(p => o.Store.IsMain(p.Path)).Select(p => p.Pid).ToList(), o.Store));
        // First, so whatever happens from here on they come back. And from now on one that shows up opened for the game.
        if (!Change(s =>
            {
                AddTo(s, back.Values);
                s.LaunchersBefore.RemoveAll(p => close.Any(o => Store.IsPartOf(o.Path, p)));
            })) return [];

        var asked = clock.ElapsedMilliseconds;
        foreach (var o in close.Where(o => o.Store.Quit is not null)) Start(o.Path, o.Store.Quit!, hidden: true);
        Native.AskToQuit(close.Where(o => o.Store.Quit is null).SelectMany(o => o.Programs).Select(p => p.Pid).ToHashSet());

        var left = close.ToList();
        while (true)
        {
            left.RemoveAll(o => !o.Programs.Any(Runs));
            var waited = clock.ElapsedMilliseconds - asked;
            if (left.Count == 0 || waited > StoresTakeAtMost) break;
            if (waited > EndStoreAfter)
                foreach (var o in left.Where(o => o.Store.Quit is null))
                    foreach (var p in o.Programs) Native.EndProgram(p.Pid, p.Path);
            Thread.Sleep(50);
        }
        if (left.Count > 0) _ = Task.Run(() => StillClosing(left, back));
        return close.Except(left).Select(o => o.Store.Name).ToList();
    }

    private static async Task StillClosing(List<Store.Running> left, Dictionary<Store.Running, ClosedApp> back)
    {
        for (var i = 0; i < 60 && left.Exists(o => o.Programs.Any(p => o.Store.IsMain(p.Path) && Runs(p))); i++)
            await Task.Delay(500).ConfigureAwait(false);
        foreach (var o in left)
        {
            var open = o.Programs.Any(p => o.Store.IsMain(p.Path) && Runs(p));
            if (open) Change(s => s.Quit.RemoveAll(c => c.Path == back[o].Path));
            Log(open ? $"{o.Store.Name} stayed open" : $"{o.Store.Name} closed a little later");
        }
    }

    private static bool Runs((int Pid, string Path) program) =>
        string.Equals(Native.ProcessPath(program.Pid), program.Path, StringComparison.OrdinalIgnoreCase);

    /// <summary>While the game starts: a launcher Turbo closed that is open again was opened by the game. It is left open for
    /// that game from the next time on.</summary>
    private static void NoteNeeded(TurboSession session)
    {
        if (session.GameId.Length == 0 || !session.Quit.Any(c => c.Store.Length > 0)) return;
        var programs = Programs();
        foreach (var closed in session.Quit.Where(c => c.Store.Length > 0))
        {
            if (!programs.Any(p => p.Path.Equals(closed.Path, StringComparison.OrdinalIgnoreCase) && !closed.Pids.Contains(p.Pid))) continue;
            if (!Settings.NeededStores.TryGetValue(session.GameId, out var needed)) Settings.NeededStores[session.GameId] = needed = [];
            if (needed.Contains(closed.Store)) continue;
            needed.Add(closed.Store);
            SaveSettings();
            Log($"{session.Game} opened {closed.Store} again: it stays open for it from now on");
        }
    }

    // ---------- Picked apps ----------

    private const int AppsTakeAtMost = 10_000;
    private const int GoesByItself = 2000; // after its window closed, before it is asked to leave the tray too
    private const int EndAppAfter = 5000;  // Windows' own patience with programs without a window as it shuts down

    private sealed class Closing(string path, bool window, bool tray)
    {
        public readonly string Path = path;
        public readonly bool Window = window, Tray = tray;
        public long Shut, Asked; // when its last window went, and when it was asked to quit
        public bool Open = true;
    }

    /// <summary>Closes the picked apps, and notes the ones that closed so they come back.</summary>
    private static async Task CloseAppsAsync()
    {
        var picked = new HashSet<string>(Settings.Apps.Where(a => !StoreApps.IsId(a) && MayClose(a)), StringComparer.OrdinalIgnoreCase);
        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // of the ones from the Store, by the file they run from now
        if (Settings.Apps.Exists(StoreApps.IsId))
            foreach (var (pid, path) in Programs().Where(p => StoreApps.IsStoreApp(p.Path) && MayClose(p.Path)))
                if (StoreApps.IdOf(pid, path) is { } id && Settings.Apps.Contains(id, StringComparer.OrdinalIgnoreCase))
                {
                    picked.Add(path);
                    ids[path] = id;
                }
        if (picked.Count == 0) return;
        var tray = TrayApps.Known();
        var programs = Programs().Where(p => picked.Contains(p.Path)).ToList();
        var windows = WindowsOf(picked);
        var apps = programs.Select(p => p.Path).Distinct(StringComparer.OrdinalIgnoreCase)
                           .Select(p => new Closing(p, windows.Any(w => w.Path.Equals(p, StringComparison.OrdinalIgnoreCase)), MayQuit(p, tray)))
                           .Where(a => a.Window || a.Tray).ToList();
        if (apps.Count == 0) { Log("closed: none of the picked apps is open"); return; }

        // The ones that are only in the tray are written down first. The others are once they closed: they may ask to stay.
        var back = apps.Where(a => !a.Window).Select(a => WayBack(a.Path, PidsOf(a.Path, programs), id: ids.GetValueOrDefault(a.Path))).ToList();
        if (!Change(s => AddTo(s, back))) return;
        foreach (var w in windows) Native.AskToClose(w.Window);

        for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < AppsTakeAtMost && apps.Exists(a => a.Open);)
        {
            programs = Programs().Where(p => picked.Contains(p.Path)).ToList();
            var shown = WindowsOf(picked).Select(w => w.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var now = clock.ElapsedMilliseconds + 1;
            foreach (var app in apps.Where(a => a.Open))
            {
                var pids = PidsOf(app.Path, programs);
                if (pids.Count == 0) { app.Open = false; continue; }
                if (shown.Contains(app.Path)) { app.Shut = 0; continue; } // it asks about something, or refuses
                if (app.Shut == 0) app.Shut = now;
                if (!app.Tray) { app.Open = false; continue; } // without a window it counts as closed
                if (app.Asked == 0)
                {
                    if (app.Window && now - app.Shut < GoesByItself) continue;
                    app.Asked = now;
                    Native.AskToQuit(pids);
                }
                else if (now - app.Asked >= EndAppAfter)
                    foreach (var pid in pids) Native.EndProgram(pid, app.Path);
            }
            await Task.Delay(250).ConfigureAwait(false);
        }

        var open = WindowsOf(picked).Select(w => w.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var closed = apps.Where(a => a.Window && !open.Contains(a.Path)).Select(a => a.Path).ToList();
        var stayed = apps.Where(a => a.Open && (!a.Window || open.Contains(a.Path))).Select(a => a.Path).ToList();
        Change(session =>
        {
            foreach (var c in closed)
            {
                if (!session.Closed.Contains(c, StringComparer.OrdinalIgnoreCase)) session.Closed.Add(c);
                if (ids.TryGetValue(c, out var id)) session.StoreIds[c] = id;
            }
            session.Quit.RemoveAll(c => c.Store.Length == 0 && stayed.Contains(c.Path, StringComparer.OrdinalIgnoreCase));
        });
        var left = apps.Where(a => !a.Window && !a.Open).Select(a => a.Path).ToList();
        Log($"closed: {Names(closed)}{(left.Count > 0 ? $"; from the tray: {Names(left)}" : "")}{(stayed.Count > 0 ? $"; stayed open: {Names(stayed)}" : "")}");

        static string Names(IEnumerable<string> paths) => string.Join(", ", paths.Select(Path.GetFileName));
        static List<int> PidsOf(string path, List<(int Pid, string Path)> programs) =>
            programs.Where(p => p.Path.Equals(path, StringComparison.OrdinalIgnoreCase)).Select(p => p.Pid).ToList();
        static List<(nint Window, string Path)> WindowsOf(HashSet<string> of) =>
            Native.AppWindows().Select(w => (w.Window, Path: Native.ProcessPath(w.Pid)!)).Where(w => w.Path is not null && of.Contains(w.Path) && !OffLimits(w.Path)).ToList();
    }

    // ---------- Starting them again ----------

    /// <summary>Each program once: one that was still closing for the game before is there already.</summary>
    private static void AddTo(TurboSession session, IReadOnlyCollection<ClosedApp> closed)
    {
        session.Quit.RemoveAll(q => closed.Any(c => SameProgram.Is(c.Path, q.Path)));
        session.Quit.AddRange(closed);
    }

    /// <summary>What starts a program again without its window.</summary>
    /// <param name="id">For an app from the Store: its id (StoreApps).</param>
    private static ClosedApp WayBack(string path, List<int> pids, Store? store = null, string? id = null)
    {
        var app = new ClosedApp { Path = path, File = id ?? path, Pids = pids, Store = store?.Id ?? "" };
        if (id is not null) app.Arguments = StoreApps.SignInArguments(id) ?? OwnArguments();
        else if (TrayApps.StartCommand(path, store?.Starter) is { } command) (app.File, app.Arguments) = command;
        else if (store is not null)
        {
            app.Arguments = store.Id == "epic" && path.Contains(@"\Portal\", StringComparison.OrdinalIgnoreCase) ? "-silent" : store.Quiet; // Epic's older launcher
            if (store.Starter is { } starter && Path.Combine(Path.GetDirectoryName(path)!, starter) is var file && File.Exists(file)) app.File = file;
        }
        else app.Arguments = OwnArguments();
        return app;

        string OwnArguments() => pids.Select(TrayApps.QuietArguments).FirstOrDefault(a => a is not null) ?? "";
    }

    /// <summary>Whether there is still something to start. For an app from the Store, Windows says so when it is started.</summary>
    private static bool CanStart(string file) => StoreApps.IsId(file) || File.Exists(file);

    private static bool Start(string file, string arguments, bool hidden)
    {
        if (StoreApps.IsId(file))
        {
            var result = StoreApps.Start(file, arguments);
            if (result < 0) Log($"{file} did not start: {result:x8}");
            return result >= 0;
        }
        try
        {
            Process.Start(new ProcessStartInfo(file, arguments)
            {
                UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(file),
                WindowStyle = hidden ? ProcessWindowStyle.Minimized : ProcessWindowStyle.Normal,
            })?.Dispose();
            return true;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { Log($"{Path.GetFileName(file)} did not start: {e.Message}"); return false; }
    }

    /// <summary>Console mode's screen, for <see cref="End"/>: it stays above the apps that come back.</summary>
    /// <param name="Window">The launcher's window.</param>
    /// <param name="Up">Console mode is on.</param>
    /// <param name="Taken">Another game is starting, and the window is that one's to move (GameStart).</param>
    internal sealed record ConsoleScreen(nint Window, Func<bool> Up, Func<bool> Taken);

    private const int WatchMs = 45_000;    // how long a program that comes back is looked after
    private const int StillGoingMs = 30_000; // for one that is still closing as the game ends
    private const int RestsMs = 3000;      // a window that has been in the taskbar this long goes to the tray
    private const int AwayTries = 6;

    private static CancellationTokenSource? _settling;

    /// <summary>Programs that still have to be started, since they were closing as the game ended.</summary>
    private static readonly List<ClosedApp> Unstarted = [];

    /// <summary>Another game begins: what isn't back yet comes back after that one.</summary>
    private static List<ClosedApp> TakeUnstarted()
    {
        _settling?.Cancel();
        lock (Unstarted)
        {
            var left = Unstarted.ToList();
            Unstarted.Clear();
            return left;
        }
    }

    /// <summary>The programs that are on their way back to the tray (the guard waits for it before it leaves).</summary>
    internal static Task Settled { get; private set; } = Task.CompletedTask;

    private sealed class Returning(ClosedApp app)
    {
        public readonly ClosedApp App = app;
        public readonly Dictionary<nint, (long Since, int Tries, long Closed)> Windows = [];
        public bool Started, HandsOff, StaysInTaskbar;
        public long Quit;

        public bool Has(string path) => App.Store.Length > 0 ? Store.IsPartOf(App.Path, path) : SameProgram.Is(path, App.Path);
    }

    /// <param name="quiet">These go to the tray.</param>
    /// <param name="waiting">These were still closing as the game ended, and are started once they are gone.</param>
    /// <param name="shown">Programs that come back with a window: only kept behind the console screen.</param>
    private static void Settle(List<ClosedApp> quiet, List<ClosedApp> waiting, List<string> shown, ConsoleScreen? screen)
    {
        _settling?.Cancel();
        lock (Unstarted) { Unstarted.Clear(); Unstarted.AddRange(waiting); }
        if (quiet.Count + waiting.Count == 0 && (screen is null || shown.Count == 0)) return;
        var cancel = (_settling = new CancellationTokenSource()).Token;
        Settled = Task.Factory.StartNew(() =>
        {
            try { SettleNow(quiet, waiting, shown, screen, cancel); }
            catch (Exception e) { Log($"coming back: {e.Message}"); }
        }, TaskCreationOptions.LongRunning);
    }

    private static void SettleNow(List<ClosedApp> quiet, List<ClosedApp> waiting, List<string> shown, ConsoleScreen? screen, CancellationToken cancel)
    {
        var apps = quiet.Select(a => new Returning(a) { Started = true }).Concat(waiting.Select(a => new Returning(a))).ToList();
        bool Ours(string? path) => path is not null && (shown.Contains(path, SameProgram.Comparer) || apps.Exists(a => a.Has(path)));

        var began = Environment.TickCount64;
        var covers = screen is not null;
        while (!cancel.IsCancellationRequested && Environment.TickCount64 - began is var time && time < WatchMs && (covers || apps.Exists(a => !a.HandsOff)))
        {
            foreach (var app in apps.Where(a => !a.Started && !a.HandsOff))
            {
                if (app.App.Pids.Exists(pid => Runs((pid, app.App.Path))))
                {
                    if (time > StillGoingMs) app.HandsOff = true; // it stayed after all
                    continue;
                }
                bool ours;
                lock (Unstarted) ours = Unstarted.Remove(app.App); // if not, another game began: it's up to that one's end now
                app.Started = ours && Start(app.App.File, app.App.Arguments, hidden: true);
                app.HandsOff = !app.Started;
            }

            var windows = Native.AppWindows().Select(w => (w.Window, Path: Native.ProcessPath(w.Pid))).Where(w => w.Path is not null).ToList();
            foreach (var app in apps.Where(a => a.Started && !a.HandsOff))
            {
                foreach (var (window, path) in windows)
                    if (app.Has(path!)) PutInTray(app, window);
                if (app.Quit != 0) StartAgain(app);
            }

            if (covers) covers = KeepAbove(screen!, Ours, time);
            cancel.WaitHandle.WaitOne(screen is null ? 150 : 60);
        }
        if (covers && !screen!.Taken()) Native.OnTop(screen.Window, false);
    }

    /// <summary>A window that a program opened as it came back: to the taskbar at once, and to the tray a moment later. The
    /// user wins: a window they bring up stays, and that program is left alone from then on.</summary>
    private static void PutInTray(Returning app, nint window)
    {
        var now = Environment.TickCount64;
        if (!app.Windows.TryGetValue(window, out var w)) w = (now, 0, 0);
        if (w.Closed != 0) return; // asked already: it stays in the taskbar if it wants to
        if (!Native.IsPutAway(window))
        {
            var user = w.Tries > 0 && Native.IsInFront(window) && PcAwake.Untouched < 1000;
            if (user || w.Tries >= AwayTries) { app.HandsOff = user; app.Windows[window] = w; return; }
            Native.PutAway(window);
            w = (now, w.Tries + 1, 0);
        }
        else if (w.Tries == 0) w = (now, 1, 0); // opened in the taskbar by itself
        else if (!app.StaysInTaskbar && now - w.Since >= RestsMs)
        {
            Native.AskToClose(window);
            w.Closed = app.Quit = now;
        }
        app.Windows[window] = w;
    }

    /// <summary>One that quits when its window is closed isn't one that goes to the tray: started once more, it stays in
    /// the taskbar.</summary>
    private static void StartAgain(Returning app)
    {
        if (Environment.TickCount64 - app.Quit < 2000) return;
        app.Quit = 0;
        if (Native.ProcessPaths().Exists(p => SameProgram.Is(p.Path, app.App.Path))) return;
        app.StaysInTaskbar = true;
        app.HandsOff = !Start(app.App.File, app.App.Arguments, hidden: true);
        Log($"{Path.GetFileName(app.App.Path)} quit with its window, started again in the taskbar");
    }

    /// <summary>The console screen above what comes back, until the user goes elsewhere. False once that is over.</summary>
    private static bool KeepAbove(ConsoleScreen screen, Func<string?, bool> ours, long time)
    {
        if (screen.Taken()) return false;
        var pid = Native.InFront() is var front && (front == 0 || front == screen.Window) ? Environment.ProcessId : Native.FrontProcess();
        var other = pid != Environment.ProcessId;
        if (screen.Up() && other && !ours(Native.ProcessPath(pid)) && time < 3000) return true; // the game only just closed: the screen is on its way
        if (!screen.Up() || (other && !ours(Native.ProcessPath(pid))))
        {
            Native.GiveWay(screen.Window);
            return false;
        }
        Native.OnTop(screen.Window, true);
        if (other) Native.BringToFront(screen.Window);
        return true;
    }
}

/// <summary>A program Turbo closed that comes back without its window.</summary>
public sealed class ClosedApp
{
    public string Path { get; set; } = "";
    /// <summary>What starts it, which can be another program than the one that runs.</summary>
    public string File { get; set; } = "";
    public string Arguments { get; set; } = "";
    /// <summary>The store (Store.Id) when it is a launcher, or nothing.</summary>
    public string Store { get; set; } = "";
    /// <summary>Its process ids as it was closed: one with another id was opened by somebody else since.</summary>
    public List<int> Pids { get; set; } = [];
}
