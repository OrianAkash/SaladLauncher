using System.Diagnostics;
using System.Runtime.InteropServices;
using GameLauncher.Models;

namespace GameLauncher.Services;

/// <summary>
/// Follows a game from Play in console mode until it is really on screen, so the loading screen (ConsoleView.Starting.cs)
/// can stay in front of everything in between, the way a console starts a game.
///
/// While it covers, the launcher's window is always on top, so a store's small windows and the game's own first empty
/// ones open behind it. Some games put themselves on top as well, so what lies above the launcher is looked at all the
/// time (every few ms, a handful of cheap calls), not only when Windows says something changed: that came too late in
/// tests. The front itself is never held on to: the game gets it as soon as it asks.
///
/// - The game is there once a program from its folder (or one that such a program started) has a window that fills the
///   screen and draws (FrameCounter; without access to that, once the window has been up a moment). Some games show one
///   empty frame and then load for seconds, so it waits for frames that keep coming. Then the screen goes black, the
///   black fades away over the running game, and the launcher ends up right behind it.
/// - It steps aside, still full screen but no longer on top, when another window keeps the front: a store asking
///   something, an error, the game's own launcher. If the game's window opens after that, it covers again until it draws.
/// - The game's own launcher often needs nobody either: it builds shaders and opens the game. A window of it that went by
///   itself once, without a click or a key, stays behind the loading screen from then on (StartWindows). When it takes
///   clearly longer than it did, or somebody presses a key in it, it gets the screen as before.
/// - Epic's launcher and the EA app show windows that ask nothing (EA's banner, the EA app itself once the game runs,
///   Epic updating itself): those stay behind it. What Epic is up to comes from its log (EpicLog); when an update made it
///   forget the game, it is asked once more.
/// - A game that takes the whole display for itself (exclusive full screen) gets it at once.
/// - It gives up when nothing of the game shows up, or it is gone again. Then, and when somebody left the loading screen,
///   it still looks about once a second whether the game opens after all, so that it can be gone to or closed.
/// - Once the game is on screen it only looks, ten times a second, whether the game is still there. The moment it closes
///   the launcher is on top again and takes the front, before the EA app, Epic, Ubisoft or Rockstar put themselves there
///   (they do when their game ends), and stays for a few seconds. Any other window that comes gets the screen.
/// Nothing here waits for anything before the game is started, and the game itself is never touched.
/// </summary>
internal sealed unsafe partial class GameStart
{
    /// <summary>How it ended. Playing: the game is in front and the launcher right behind it.</summary>
    public enum End { Playing, NeverStarted, Closed, TooSlow, Stopped }

    private const int KeepMs = 5, LookMs = 80, DrawingMs = 30, ProcessMs = 250, AsideMs = 100;
    private const int BlackMs = 200, FadeMs = 260; // the screen to black, then the black away from the game

    private const int Patience = 1500;        // a window that keeps the front this long wants something
    private const int SwitchPatience = 700;   // one that was open before: the user went to it
    private const int LaunchingPatience = 15_000; // Steam's "Launching" note, which closes by itself after about 3 s
    private const int WaitingPatience = 2500; // a store's or the game's window that is up without the front
    private const int StorePatience = 45_000; // Epic's or EA's window while it has nothing to ask
    private const int EpicPatience = 8000;    // Epic's window when its log doesn't say what it is for
    private const int DrawnAnyway = 45_000;   // a full screen window without any frame counted: show it all the same
    private const int SteadyMs = 500, SteadyFrames = 5; // the game really draws: this many frames in this time
    private const int FewFrames = 15_000;     // it drew something, but never that many
    private const int NothingAfter = 45_000, NothingFromLinkAfter = 60_000, NothingFromStoreAfter = 90_000; // the last: a store opened first
    private const int GoneAfter = 10_000, GoneToStoreAfter = 45_000;
    private const int CoverAtMost = 150_000, AsideAtMost = 180_000;
    private const int StillComingMs = 600_000, StillGoneMs = 60_000; // how long it is waited for quietly: never seen, or gone again

    private readonly nint _window;
    private readonly string _id, _name;
    private readonly string? _folder;
    private readonly Action _black;
    private readonly Action<bool> _aside;
    private readonly Action<End> _over;
    private readonly Action _again;
    private readonly EpicLog _epic = new();
    private readonly long _began = Environment.TickCount64;
    private readonly HashSet<nint> _windowsBefore;
    private readonly Action<bool> _behind;
    private readonly Action _readying, _going, _home, _done;
    private readonly Action<bool> _opened, _point;
    private readonly bool _viaStore;
    private volatile bool _stop, _replaced, _leaving, _back, _resume, _wantsHome;
    private volatile bool _leave, _gone, _started, _waits, _ours, _closeSeen;
    private volatile TaskCompletionSource<bool>? _close; // somebody waits for the game to be closed
    private long _closeSince;
    private bool _ended;
    private bool _covering, _counting, _overGame; // the last: the home screen had to be put over a game that is always on top

    // What runs: every program seen, the ones that were there before, and the game's.
    private readonly Dictionary<int, string> _paths = [];
    private readonly HashSet<int> _before = [], _game = [], _family = []; // the family: also the game's programs that are gone
    private bool _gameSeen, _storeSeen;

    // The game's full screen window, once there is one.
    private nint _big;
    private bool _filled; // it had a window that fills the screen: not only its own launcher
    private long _bigSince, _bigFrames, _firstFrame, _gaveFront;
    private readonly Queue<(long At, long Frames)> _drawing = [];

    // The other window in front, or waiting behind.
    private (int Pid, bool Launching) _odd;
    private long _oddSince;
    private readonly Dictionary<nint, long> _waiting = [];

    private readonly HashSet<nint> _above = []; // windows that stay above whatever we do (Windows' own)
    private int _raised, _burst;
    private long _burstSince;
    private long _coverSince, _asideSince, _quietSince;
    private bool _asideForEpic, _askedAgain;

    /// <param name="window">The launcher's window, full screen.</param>
    /// <param name="folder">The game's folder (Turbo.GameFolder), or null when it isn't known.</param>
    /// <param name="viaStore">A store is asked to start it, which takes longer.</param>
    /// <param name="readying">Its own launcher is up behind the loading screen, and is left to it.</param>
    /// <param name="black">The loading screen has to turn black now, in <see cref="BlackMs"/>.</param>
    /// <param name="aside">It is no longer on top (true), or on top again.</param>
    /// <param name="over">It ended.</param>
    /// <param name="again">The store forgot the game: ask it once more.</param>
    /// <param name="opened">It ended before the game had a window, and now it has one after all (true). False: that was only
    /// the game's own launcher, which is gone again, and the game is still to come.</param>
    /// <param name="behind">The game is in front, over all of the launcher (true), or the user went to another window.</param>
    /// <param name="leaving">The game's window went: it closed, or makes a new one.</param>
    /// <param name="home">The game closed: the launcher has to take the front.</param>
    /// <param name="point">Something can only be clicked, and the controller may do it (<see cref="PointAt"/>), or that is over.
    /// Also told after <paramref name="done"/>, for what a store or the game still says.</param>
    /// <param name="done">Nothing more happens on screen from here. All of them are called on this class' own thread.</param>
    public GameStart(nint window, string id, string name, string? folder, bool viaStore, Action black, Action<bool> aside, Action<End> over, Action again,
                     Action readying, Action<bool> opened, Action<bool> behind, Action leaving, Action home, Action<bool> point, Action done)
    {
        (_readying, _opened, _behind, _going, _home, _point, _done) = (readying, opened, behind, leaving, home, point, done);
        (_id, _viaStore) = (id, viaStore);
        (_window, _name, _black, _aside, _over, _again) = (window, name, black, aside, over, again);
        _folder = folder is null ? null : folder + Path.DirectorySeparatorChar;
        _windowsBefore = OpenWindows().Select(w => w.Handle).ToHashSet();
    }

    /// <summary>On top at once, then watched on a thread of its own.</summary>
    public void Begin()
    {
        Cover();
        new Thread(Run) { IsBackground = true, Name = "Game start", Priority = ThreadPriority.AboveNormal }.Start();
    }

    /// <summary>The end of it: the game could not be started, or console mode closes.</summary>
    /// <param name="replaced">Another game is starting, and the window is that one's to move now.</param>
    public void Stop(bool replaced = false)
    {
        _replaced = replaced;
        _stop = true;
    }

    /// <summary>The loading screen was left. The game may still come: it is waited for quietly.</summary>
    public void Leave() => _leave = true;

    /// <summary>Somebody else saw it close, or never saw it start (Turbo).</summary>
    public void GiveUp() => _gone = true;

    /// <summary>Another game starts instead of this one, which has nothing on screen yet: what runs of it is ended, and so is
    /// what still comes up in the next moment.</summary>
    public void CloseWhenSeen()
    {
        _replaced = _closeSeen = true; // the window is the other one's now
    }

    /// <summary>One of its programs runs.</summary>
    public bool Started => _started;

    /// <summary>It ended without the game being there, and still looks whether it comes (to be asked once it is over).</summary>
    public bool WaitsOn => _waits;

    /// <summary>Waited for, and likely to open: it runs, or it was started only a moment ago.</summary>
    public bool MayStillOpen => _waits && (_started || Environment.TickCount64 - _began < 15_000);

    /// <summary>The loading screen was up until the end, with nothing over it that somebody has to see (to be asked once it is
    /// over): the home screen comes next.</summary>
    public bool ScreenIsOurs => _ours;

    /// <summary>The game's window is gone, but the game may only be making a new one: nothing to show yet.</summary>
    public bool Leaving => _leaving;

    /// <summary>The game closed and the launcher has just come back: a store's window that takes the front loses it again.</summary>
    public bool Back => _back;

    /// <summary>It got as far as a window (to be asked once it is over).</summary>
    public bool HasWindow => _big != 0;

    /// <summary>Follows a game that is open already, instead of <see cref="Begin"/>.</summary>
    public void Attach(nint window)
    {
        _big = window;
        _filled = true;
        new Thread(() => { FindPrograms(); Say("already open"); FollowToTheEnd(); }) { IsBackground = true, Name = "Game" }.Start();
    }

    /// <summary>From the home screen back to the game: the launcher, black by now, fades off it.</summary>
    public void Resume() => _resume = true;

    /// <summary>The launcher took the front because somebody wants the home screen: it comes over the game, also over one that
    /// keeps itself on top, and the front isn't the game's until that is over.</summary>
    public void GoHome() => _wantsHome = true;

    /// <summary>Closes the game: its windows are asked to, like clicking their X, and what still runs a few seconds later is
    /// ended. False when Windows doesn't allow that (a game with more rights than the launcher).</summary>
    public Task<bool> CloseAsync()
    {
        var close = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _close = close;
        return close.Task;
    }

    private void Run()
    {
        var end = End.TooSlow;
        try
        {
            FindPrograms();
            _known = StartWindows.Of(_id);
            Touched(); // what was pressed until now isn't about any window of the game
            _counting = FrameRate.CanCount && FrameCounter.Use() == 0;
            Say(_counting ? "loading screen up" : "loading screen up, frames not counted");
            end = Watch();
        }
        catch (Exception e) { Say($"stopped by an error: {e.Message}"); }
        try
        {
            // Left with a window behind it that nobody saw, it isn't that window's turn now.
            _ours = _covering && !_stop && (end is End.Stopped or End.NeverStarted or End.Closed || (end == End.TooSlow && OtherInFront() == 0));
            if (_covering) Uncover(_ours ? 0 : OtherInFront());
        }
        finally
        {
            FrameRate.Covered = false;
            _waits = !_stop && end != End.Playing && _big == 0;
            Say($"{end switch
            {
                End.Playing => "on screen", End.NeverStarted => "never showed up", End.Closed => "closed again",
                End.Stopped => "left", _ => "took too long",
            }}, put back on top {_raised} times");
            Point(0);
            _over(end);
            if (_counting) FrameCounter.Done();
        }
        Learn(end);
        FollowToTheEnd();
    }

    private void FollowToTheEnd()
    {
        try
        {
            while (!_stop)
            {
                if (_big == 0)
                {
                    if (!WaitQuietly()) break;
                    _waits = false;
                    _opened(true);
                }
                Follow();
                if (_stop || _filled || _close is not null) break;
                // Only its own launcher so far, and that is gone.
                (_big, _waits) = (0, true);
                _opened(false);
            }
        }
        catch (Exception e) { Say($"no longer followed, an error: {e.Message}"); }
        finally
        {
            if (!_replaced)
            {
                if (_covering || _overGame) Uncover(OtherInFront());
                FrameRate.Covered = false;
            }
            _leaving = _back = _waits = false;
            _close?.TrySetResult(!Programs().Any());
            _done();
        }
        try { PointAtMessage(); }
        catch (Exception e) { Say($"no longer pointed, an error: {e.Message}"); }
        finally { Point(0); }
    }

    // ---------- What can only be clicked ----------

    private nint _pointAt;
    private bool _message; // the game closed, and something else took the screen
    private volatile bool _noMore;

    /// <summary>Another game starts, or console mode closes: whatever this one's store still says isn't pointed at any more.
    /// Everything else it does goes on.</summary>
    public void PointNoMore() => _noMore = true;

    /// <summary>The window in front the controller may be a mouse in (PadMouse), 0 for none. Never one of a game's that fills
    /// the screen, and never the launcher's own.</summary>
    public nint PointAt => Volatile.Read(ref _pointAt);

    private void Point(nint window)
    {
        if (window == _pointAt) return;
        var was = _pointAt;
        Volatile.Write(ref _pointAt, window);
        if (window != 0 && was == 0) Say($"the controller points in {Path.GetFileName(StorePath(PidOf(window)))}");
        if ((window == 0) != (was == 0)) _point(window != 0);
    }

    /// <summary>This one, if a click in it can work: nothing full screen that could be a game, and nothing that runs as
    /// administrator.</summary>
    private nint Clickable(nint window)
    {
        if (window == 0) return 0;
        var pid = PidOf(window);
        if (pid == Environment.ProcessId || IsQuiet(window) || HasDisplay()) return 0;
        GetWindowRect(window, out var area);
        var style = GetWindowLongPtrW(window, -16 /* GWL_STYLE */);
        if (FillsScreen(new Open(window, pid, area, 0, true)) && (style & 0xC00000 /* WS_CAPTION */) != 0xC00000 && !IsStore(pid)) return 0;
        return window != _pointAt && HasMoreRights(pid) ? 0 : window;
    }

    /// <summary>Whose window it is after the game closed: a store's, the game's own, or a program's that came up meanwhile
    /// (a report about a crash). Anything else is where the user went.</summary>
    private bool IsMessage(int pid) =>
        IsStore(pid) || IsGame(pid) || IsNewProgram(pid) || Path.GetFileName(StorePath(pid)).Equals("WerFault.exe", StringComparison.OrdinalIgnoreCase);

    private const int MoreToAskMs = 4000;

    /// <summary>The game is closed, and a message has the screen instead of the launcher: a store's question about the saved
    /// game, a report about a crash. The controller can answer it, until the launcher is back in front.</summary>
    private void PointAtMessage()
    {
        if (!_message) return;
        long now, mine = 0;
        for (var until = Environment.TickCount64 + AsideAtMost; !_stop && !_noMore && (now = Environment.TickCount64) < until; Thread.Sleep(AsideMs))
        {
            var front = Native.InFront();
            var pid = front == 0 ? 0 : PidOf(front);
            if (pid == Environment.ProcessId)
            {
                // Answered. The next question can be a moment later.
                Point(0);
                if (mine == 0) mine = now;
                if (now - mine > MoreToAskMs) return;
                continue;
            }
            mine = 0;
            if (front == 0 || IsQuiet(front)) { Point(0); continue; }
            if (!IsMessage(pid)) return;
            Point(Clickable(front));
        }
    }

    /// <summary>Nothing on screen: a look about once a second whether the game has a window after all. False when it isn't
    /// coming.</summary>
    private bool WaitQuietly()
    {
        Thread.CurrentThread.Priority = ThreadPriority.Normal;
        nint small = 0;
        long smallSince = 0;
        for (var ran = Environment.TickCount64; !_stop; Thread.Sleep(_started ? 500 : 1000))
        {
            FindPrograms();
            if (_closeSeen) { CloseIt(); return false; }
            var now = Environment.TickCount64;
            KeepClosing(now);
            if (_close is { Task.IsCompleted: true }) return false;
            if (_game.Count > 0) ran = now;
            else if (now - ran > (_gameSeen ? StillGoneMs : StillComingMs)) { Say("no longer waited for"); return false; }

            var front = Native.InFront();
            nint found = 0;
            foreach (var w in OpenWindows())
            {
                var game = IsGame(w.Pid);
                // Where its folder isn't known, a new program that has the whole screen. Not for long: it could be anything later on.
                if (game ? FillsScreen(w) : w.Handle == front && now - _began < 180_000 && IsNewProgram(w.Pid) && CoversMine(front))
                {
                    (_big, _filled) = (w.Handle, true);
                    break;
                }
                if (game && found == 0 && w.Titled && !IsQuiet(w.Handle) && (w.Style & (WsExNoActivate | WsExToolWindow)) == 0) found = w.Handle;
            }
            if (_big == 0)
            {
                if (found != small) (small, smallSince) = (found, now);
                if (small != 0 && now - smallSince >= 3000) _big = small; // its own launcher, or a game in a window
            }
            if (_big == 0) continue;
            Say($"opened after all ({KindOf(_big)}, {Path.GetFileName(PathOf(PidOf(_big)))})");
            return true;
        }
        return false;
    }

    private void CloseIt()
    {
        for (var until = Environment.TickCount64 + 20_000; !_stop && (Environment.TickCount64 < until || _close is not null); Thread.Sleep(250))
        {
            FindPrograms();
            if (_close is { Task.IsCompleted: true }) (_close, _closeSince) = (null, 0);
            if (_close is null && Programs().Any()) _close = new TaskCompletionSource<bool>();
            KeepClosing(Environment.TickCount64);
        }
        Say("made way for another game");
    }

    private End Watch()
    {
        using var pause = new Pause();
        long nextLook = 0, nextPrograms = 0;
        _quietSince = _began;
        while (!_stop && !_leave)
        {
            if (_gone) return _gameSeen ? End.Closed : End.NeverStarted;
            if (_covering && !KeepOnTop()) return End.Playing;
            var now = Environment.TickCount64;
            if (now >= nextPrograms)
            {
                FindPrograms();
                AskEpic(now);
                nextPrograms = now + ProcessMs;
            }
            if (now >= nextLook)
            {
                if (Look(now, pause) is { } end) return end;
                nextLook = now + (!_covering ? AsideMs : _big != 0 ? DrawingMs : LookMs); // its first frames show without delay
            }
            pause.For(_covering ? KeepMs : AsideMs / 2);
        }
        return End.Stopped;
    }

    // ---------- What is on screen ----------

    /// <summary>One look at the windows: is the game there, does something else need the screen, is it over?</summary>
    private End? Look(long now, Pause pause)
    {
        var windows = OpenWindows();
        var front = Native.InFront();
        var frontPid = front == 0 ? 0 : PidOf(front);
        var mine = front == 0 || frontPid == Environment.ProcessId;
        WatchOwn(windows, front, now);

        // The game's window: one that fills its screen, the one in front first.
        nint big = 0;
        foreach (var w in windows)
        {
            if (!(IsGame(w.Pid) || (w.Handle == front && IsNewProgram(w.Pid))) || !FillsScreen(w)) continue;
            if (big == 0 || w.Handle == front) big = w.Handle;
        }
        if (big != _big)
        {
            (_big, _bigSince) = (big, now);
            _filled |= big != 0;
            _bigFrames = big == 0 ? 0 : Frames(PidOf(big), windows);
            (_firstFrame, _gaveFront) = (0, 0);
            _drawing.Clear();
            if (big != 0) Say($"game window ({KindOf(big)}, {Path.GetFileName(PathOf(PidOf(big)))}), in front: {(mine ? "the launcher" : Path.GetFileName(PathOf(frontPid)))}");
        }
        var storeDone = _game.Count > 0 && (IsEpicOrEa(frontPid) || IsKept(front)); // it still has the front, with nothing left to do

        if (big != 0)
        {
            var pid = PidOf(big);
            var inFront = frontPid == pid || IsGame(frontPid);
            if (inFront && HasDisplay())
            {
                Say("took the whole display");
                if (_covering) Uncover(big);
                return End.Playing;
            }
            var up = now - _bigSince;
            if (_counting) FrameCounter.Flush();
            var frames = Frames(pid, windows) - _bigFrames;
            var drawn = _counting ? Draws(frames, now) || up >= DrawnAnyway : up >= 900;
            if (_covering && !drawn && !inFront && (frontPid == Environment.ProcessId || storeDone) && up >= 300 && now - _gaveFront > 2000)
            {
                // Some games wait for the front before they draw anything.
                _gaveFront = now;
                GiveFront(big);
            }
            if (_covering && drawn && (inFront || mine || storeDone))
            {
                Say(_counting ? $"drew {frames} frames{(_firstFrame == 0 ? "" : $", the first {(now - _firstFrame) / 1000.0:0.0} s ago")}" : "window has been up a moment");
                Reveal(big, pause);
                return End.Playing;
            }
            if (!_covering && (inFront || front == 0))
            {
                // Its launcher is done and the game opens: covered again until it draws, unless it already does.
                if (drawn || DrewLately(pid)) return End.Playing;
                Cover();
                _aside(false);
                Say("covered again");
            }
        }

        // Anything else that keeps the front, or waits behind the loading screen.
        var other = !mine && !(big != 0 && (frontPid == PidOf(big) || IsGame(frontPid))) && !IsQuiet(front) ? front : 0;
        if (!_covering) Point(Clickable(other));
        var launching = other != 0 && IsLaunchingNote(other, frontPid);
        if (!_covering && _asideForEpic && big == 0 && _epic is { Going: true, Asks: false })
        {
            // Epic has its answer. Its window stays open, but there is nothing more to do in it.
            _asideForEpic = false;
            Cover();
            _aside(false);
            _odd = default;
            Say("Epic has its answer, covered again");
        }
        if (other == 0)
        {
            _odd = default;
            if (!_covering && front == _window && now - _asideSince > 400)
            {
                // The question was answered, or its launcher closed: the game is still to come.
                Cover();
                _aside(false);
                Say("covered again");
            }
        }
        else
        {
            if (_odd != (frontPid, launching)) (_odd, _oddSince) = ((frontPid, launching), now);
            _quietSince = now;
            var patience = launching ? LaunchingPatience
                         : IsEpicOrEa(frontPid) ? PatienceWithStore(other, frontPid, Patience)
                         : _windowsBefore.Contains(other) && !Turbo.IsStoreLauncher(PathOf(frontPid)) && !IsSteam(frontPid) ? SwitchPatience
                         : Patience;
            if (_covering && now - _oddSince >= patience && !Keep(other, now)) StepAside(other);
        }
        if (_covering && big == 0 && WaitingWindow(windows, front, now) is var waiting and not 0) StepAside(waiting);

        // Over?
        if (_game.Count > 0) _quietSince = now;
        var patient = _gameSeen ? _storeSeen ? GoneToStoreAfter : GoneAfter // it can start itself again through its store
                    : _storeSeen || _epic.Known ? NothingFromStoreAfter : _viaStore ? NothingFromLinkAfter : NothingAfter;
        if (now - _quietSince > patient) return _gameSeen ? End.Closed : End.NeverStarted;
        if (_covering ? now - _coverSince > CoverAtMost && !_keeping : now - _asideSince > AsideAtMost) return End.TooSlow;
        return null;
    }

    // ---------- Its own launcher ----------

    /// <summary>A window of the game's own launcher, as long as it is up.</summary>
    private sealed class Own(StartWindow what, long since, bool elevated)
    {
        public readonly StartWindow What = what;
        public readonly long Since = since;
        /// <summary>It runs with more rights than the launcher, so Windows doesn't tell what is pressed in it.</summary>
        public readonly bool Elevated = elevated;
        public long Gone;             // or it became the game itself
        public bool Front, Touched, Kept, Late;
    }

    private readonly Dictionary<nint, Own> _own = [];
    private List<StartWindow> _known = [];
    private bool _keeping; // one is up behind the loading screen, and all is well

    /// <summary>Which of its windows are up, for how long, and whether somebody uses them.</summary>
    private void WatchOwn(List<Open> windows, nint front, long now)
    {
        _keeping = false;
        foreach (var w in windows)
        {
            var filled = FillsScreen(w);
            if (!_own.TryGetValue(w.Handle, out var own))
            {
                if (filled || !IsOwnLauncher(w)) continue;
                var what = new StartWindow { Program = Path.GetFileName(PathOf(w.Pid)), Kind = StartWindows.Plain(KindOf(w.Handle)) };
                _own[w.Handle] = own = new Own(what, now, HasMoreRights(w.Pid));
            }
            if (filled) { if (own.Gone == 0) own.Gone = now; continue; }
            own.Gone = 0;
            own.Front |= w.Handle == front;
            (own.What.Width, own.What.Height) = (w.Area.Right - w.Area.Left, w.Area.Bottom - w.Area.Top);
            if (StartWindows.Words(TitleOf(w.Handle)) is var title && !own.What.Titles.Contains(title) && own.What.Titles.Count < 6) own.What.Titles.Add(title);
        }
        foreach (var (window, own) in _own)
            if (own.Gone == 0 && !windows.Exists(w => w.Handle == window)) own.Gone = now;

        // Clicks on the loading screen aren't for what is behind it, keys are.
        var (clicked, typed) = Touched();
        if ((clicked || typed) && !_covering) _asideSince = Math.Max(_asideSince, now - 1000); // somebody is at it, for example signing in
        if (typed || (clicked && !_covering))
        {
            Use(front);
            if (_frontBefore != front) Use(_frontBefore); // the click may be what closed it
        }
        _frontBefore = front;

        void Use(nint window)
        {
            if (!_own.TryGetValue(window, out var own) || own.Touched || now - own.Since <= 400) return;
            own.Touched = true;
            Say($"somebody uses {own.What.Program}");
        }
    }

    private nint _frontBefore;

    /// <summary>A window the game's own launcher opened since Play: from the game's folder, or Rockstar's and Ubisoft's launchers,
    /// which start games from other stores too. Never a message box, and never the store the game was asked of: those ask.</summary>
    private bool IsOwnLauncher(Open w)
    {
        if (_windowsBefore.Contains(w.Handle) || PathOf(w.Pid) is not { Length: > 0 } path || IsSteam(w.Pid) || IsEpicOrEa(w.Pid)) return false;
        if (!(_folder is not null && path.StartsWith(_folder, StringComparison.OrdinalIgnoreCase))
            && !path.Contains(@"\Rockstar Games\", StringComparison.OrdinalIgnoreCase)
            && !path.Contains(@"\Ubisoft Game Launcher\", StringComparison.OrdinalIgnoreCase)) return false;
        return KindOf(w.Handle) != "#32770" && !IsQuiet(w.Handle);
    }

    /// <summary>Stays behind the loading screen: it went by itself before, and doesn't take clearly longer now.</summary>
    private bool Keep(nint window, long now)
    {
        if (!_own.TryGetValue(window, out var own) || own.Touched || _known.Find(own.What.Is) is not { } known) return false;
        var allowed = StartWindows.Allowed(known);
        if (now - own.Since > allowed)
        {
            if (!own.Late) Say($"{own.What.Program} takes longer than the {known.Took.Max() / 1000.0:0.0} s it took");
            own.Late = true;
            return false;
        }
        if (!own.Kept)
        {
            own.Kept = true;
            Say($"{own.What.Program} ({own.What.Kind}) stays behind the loading screen, it went by itself after {known.Took[^1] / 1000.0:0.0} s last time");
            _readying();
        }
        return _keeping = true;
    }

    private bool IsKept(nint window) => _own.TryGetValue(window, out var own) && own is { Kept: true, Touched: false };

    /// <summary>What this start showed about them. Only one that ended with the game on screen says that they need nobody.</summary>
    private void Learn(End end)
    {
        if (_own.Count == 0) return;
        try
        {
            var now = Environment.TickCount64;
            List<StartWindow> went = [], asked = [];
            foreach (var own in _own.Values)
            {
                // One that was hidden in a start that failed may have been what it failed for.
                if (own.Touched || (own.Kept && end is End.NeverStarted or End.Closed or End.TooSlow)) { asked.Add(own.What); continue; }
                if (end != End.Playing || !own.Front) continue;
                if (own.Elevated && LastInput() > own.Since) continue; // it may have been for it
                var took = (int)((own.Gone != 0 ? own.Gone : now) - own.Since);
                if (took < 1000) continue; // gone before it could be in the way
                if (went.Find(own.What.Is) is { } same) { same.Took[0] = Math.Max(same.Took[0], took); continue; }
                own.What.Took = [took];
                went.Add(own.What);
            }
            foreach (var window in went) Say($"{window.Program} ({window.Kind}) went by itself after {window.Took[0] / 1000.0:0.0} s");
            foreach (var window in asked.Where(a => _known.Any(a.Is))) Say($"{window.Program} ({window.Kind}) shows at once from now on");
            if (went.Count > 0 || asked.Count > 0) _ = Task.Run(() => StartWindows.Learn(_id, went, asked));
        }
        catch (Exception e) { Say($"its launcher's windows not remembered: {e.Message}"); }
    }

    private volatile bool _clicked;

    /// <summary>A click made with the controller (PadMouse).</summary>
    public void Clicked() => _clicked = true;

    /// <summary>The mouse buttons, and the few keys such a window is answered with. Nothing else of the keyboard is looked at.</summary>
    private static readonly int[] Buttons = [0x01, 0x02, 0x04], AnswerKeys = [0x0D /* Enter */, 0x20 /* Space */, 0x1B /* Escape */, 0x09 /* Tab */, 0x25, 0x26, 0x27, 0x28 /* arrows */];
    private static readonly string? TestTouch = Environment.GetEnvironmentVariable("GAMELAUNCHER_TESTTOUCH");
    private string _lastTouch = "";

    /// <summary>What was pressed since the last look. Moving the mouse is nothing.</summary>
    private (bool Clicked, bool Typed) Touched()
    {
        var clicked = _clicked;
        _clicked = false;
        if (TestTouch is not null)
        {
            string says;
            try { says = File.ReadAllText(TestTouch); } catch (IOException) { return (clicked, false); }
            if (says == _lastTouch) return (clicked, false);
            _lastTouch = says;
            return (clicked || says.StartsWith("click", StringComparison.Ordinal), says.StartsWith("key", StringComparison.Ordinal));
        }
        var typed = false;
        // The lowest bit: it was pressed since the last time this was asked.
        foreach (var button in Buttons) clicked |= (GetAsyncKeyState(button) & 0x8001) != 0;
        foreach (var key in AnswerKeys) typed |= (GetAsyncKeyState(key) & 0x8001) != 0;
        return (clicked, typed);
    }

    /// <summary>When anything at all was last touched on this PC, by the same clock as Environment.TickCount64.</summary>
    private static long LastInput()
    {
        var info = new LastInputInfo { Size = (uint)sizeof(LastInputInfo) };
        return GetLastInputInfo(ref info) ? Environment.TickCount64 - (uint)(Environment.TickCount - (int)info.Time) : long.MaxValue;
    }

    private static bool HasMoreRights(int pid)
    {
        if (Environment.IsPrivilegedProcess) return false;
        var program = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (program == 0) return true;
        try
        {
            if (!OpenProcessToken(program, 8 /* TOKEN_QUERY */, out var token)) return true;
            var ok = GetTokenInformation(token, 20 /* TokenElevation */, out var elevated, 4, out _);
            CloseHandle(token);
            return !ok || elevated != 0;
        }
        finally { CloseHandle(program); }
    }

    /// <summary>A store's window, or a small one of the game's, that opened since and is up without having the front: it
    /// would wait behind the loading screen for an answer nobody can give.</summary>
    private nint WaitingWindow(List<Open> windows, nint front, long now)
    {
        foreach (var gone in _waiting.Keys.Where(k => !windows.Exists(w => w.Handle == k)).ToList()) _waiting.Remove(gone);
        foreach (var w in windows)
        {
            if (_epic is { Asks: true, Updating: false } && IsEpic(w.Pid) && w.Titled && w.Handle != front) return w.Handle;
            if (w.Handle == front || _windowsBefore.Contains(w.Handle) || !w.Titled) continue;
            if ((w.Style & (WsExTopmost | WsExNoActivate | WsExToolWindow)) != 0) continue; // notes that go by themselves
            if (!IsGame(w.Pid) && !Turbo.IsStoreLauncher(PathOf(w.Pid)) && !IsSteam(w.Pid)) continue;
            if (IsQuiet(w.Handle) || IsLaunchingNote(w.Handle, w.Pid)) continue;
            if (!_waiting.TryGetValue(w.Handle, out var since)) _waiting[w.Handle] = now;
            else if (now - since >= (IsEpicOrEa(w.Pid) ? PatienceWithStore(w.Handle, w.Pid, WaitingPatience) : WaitingPatience) && !Keep(w.Handle, now)) return w.Handle;
        }
        return 0;
    }

    /// <summary>How long a window of Epic's launcher or the EA app may stay before it gets the screen: at once when it is
    /// known to ask something, long when it is known not to.</summary>
    private int PatienceWithStore(nint window, int pid, int usual)
    {
        if (_game.Count > 0) return StorePatience; // the game runs: the EA app opens its own window then
        if ((GetWindowLongPtrW(window, GwlExStyle) & WsExToolWindow) != 0) return StorePatience; // EA's banner
        if (!IsEpic(pid) || !_epic.Known) return usual;
        return _epic.Updating || _epic.Going ? StorePatience : _epic.Asks ? 0 : EpicPatience;
    }

    /// <summary>What Epic is up to, and once more the game when an update made it forget.</summary>
    private void AskEpic(long now)
    {
        if (!_paths.Keys.Any(IsEpic)) return;
        _epic.Read(now);
        if (_askedAgain || _game.Count > 0 || !_epic.Forgot(now)) return;
        _askedAgain = true;
        Say("Epic updated itself and forgot the game, asked again");
        _again();
    }

    /// <summary>The game draws: once frames keep coming, since some show one and then load for seconds more (Death Stranding
    /// 2: 3 s, God of War: 6 s, Phantom Blade Zero: 10 s). Games that draw right away lose nothing by it.</summary>
    private bool Draws(long frames, long now)
    {
        if (frames > 0 && _firstFrame == 0) _firstFrame = now;
        _drawing.Enqueue((now, frames));
        while (now - _drawing.Peek().At > SteadyMs) _drawing.Dequeue();
        return frames - _drawing.Peek().Frames >= SteadyFrames || (_firstFrame != 0 && now - _firstFrame >= FewFrames);
    }

    /// <summary>Frames the window's program has shown, and the game's programs without a window of their own (some games
    /// draw in a second program).</summary>
    private long Frames(int pid, List<Open> windows)
    {
        if (!_counting) return 0;
        long frames = 0;
        foreach (var p in _game.Append(pid).Distinct())
            if (p == pid || !windows.Exists(w => w.Pid == p)) frames += FrameCounter.For(p)?.Count.Frames ?? 0;
        return frames;
    }

    private bool DrewLately(int pid) =>
        _counting && FrameCounter.For(pid) is { } c && Stopwatch.GetTimestamp() - c.Count.At < Stopwatch.Frequency
        && c.Count.Frames >= SteadyFrames * 2;

    /// <summary>One of the game's programs: not a store's launcher it started (Rockstar's, say), which is a window to
    /// step aside for.</summary>
    private bool IsGame(int pid) => _game.Contains(pid) && !Turbo.IsStoreLauncher(PathOf(pid));

    /// <summary>A program that started after Play, outside the game's folder: the game itself where the folder isn't known
    /// or isn't where it runs (Xbox games).</summary>
    private bool IsNewProgram(int pid) =>
        !_before.Contains(pid) && PathOf(pid) is { Length: > 0 } path && !Turbo.IsStoreLauncher(path) && !IsSteam(pid) && !IsEpic(pid)
        && !path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\", StringComparison.OrdinalIgnoreCase);

    private bool IsSteam(int pid) =>
        Path.GetFileName(PathOf(pid)) is var file
        && (file.Equals("steam.exe", StringComparison.OrdinalIgnoreCase) || file.Equals("steamwebhelper.exe", StringComparison.OrdinalIgnoreCase));

    /// <summary>Epic's launcher, and the small programs it updates itself with.</summary>
    private bool IsEpic(int pid) =>
        PathOf(pid) is { Length: > 0 } path && (path.Contains(@"\Epic Games\Launcher\", StringComparison.OrdinalIgnoreCase)
                                                || Path.GetFileName(path).StartsWith("EpicGamesLauncher", StringComparison.OrdinalIgnoreCase));

    private bool IsEpicOrEa(int pid) => IsEpic(pid) || PathOf(pid).Contains(@"\EA Desktop\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Steam's note that it is launching the game: by its name, or in another language by its shape (600 by 286).</summary>
    private bool IsLaunchingNote(nint window, int pid)
    {
        if (!IsSteam(pid)) return false;
        if (TitleOf(window).StartsWith("Launching", StringComparison.OrdinalIgnoreCase)) return true;
        GetWindowRect(window, out var r);
        double width = r.Right - r.Left, height = r.Bottom - r.Top;
        return height is > 200 and < 900 && Math.Abs(width / height - 600 / 286.0) < 0.03;
    }

    /// <summary>Windows that never need the screen: the desktop, the taskbar, and a game engine's splash picture.</summary>
    private static bool IsQuiet(nint window) =>
        KindOf(window) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "SplashScreenClass";

    private static bool FillsScreen(Open w)
    {
        var monitor = new MonitorInfo { Size = (uint)sizeof(MonitorInfo) };
        if (!GetMonitorInfoW(MonitorFromWindow(w.Handle, 2 /* nearest */), ref monitor)) return false;
        var m = monitor.Area;
        long width = Math.Min(w.Area.Right, m.Right) - Math.Max(w.Area.Left, m.Left),
             height = Math.Min(w.Area.Bottom, m.Bottom) - Math.Max(w.Area.Top, m.Top);
        return width >= (m.Right - m.Left) * 0.85 && height >= (m.Bottom - m.Top) * 0.85;
    }

    /// <summary>A program has the display for itself (Direct3D exclusive full screen).</summary>
    private static bool HasDisplay() => SHQueryUserNotificationState(out var state) == 0 && state == 3;

    // ---------- Back when the game closes ----------

    private const int FollowMs = 100;
    private const int LeftMs = 1500;          // its window is gone and its program isn't: some change screen modes that way
    private const int BackMs = 6000, BackAtMost = 60_000; // how long a store's window is kept from the front
    private const int TakeBackMs = 150, TakeBackTimes = 6;

    /// <summary>The game is running. Waits for its window to go, and brings the launcher back.</summary>
    private void Follow()
    {
        Thread.CurrentThread.Priority = ThreadPriority.Normal;
        using var pause = new Pause();
        var shown = _big;
        var pid = shown == 0 ? 0 : PidOf(shown);
        if (pid != 0) _family.Add(pid); // outside its folder: what it starts is the game's as well
        var program = pid == 0 ? 0 : OpenProcess(Synchronize, false, pid);
        long nextPrograms = 0, gone = 0, back = 0, ran = 0, took = 0;
        var (elsewhere, behind, had, times) = (false, false, false, 0);
        var home = false; // the home screen is in front of the game
        var (first, report) = (PathOf(pid), false); // a report about a crash took over from the game
        long unseenSince = 0, handed = 0;
        var hands = 0; // how often the front was given to the game that is on screen without it
        try
        {
            while (!_stop)
            {
                var now = Environment.TickCount64;
                if (now >= nextPrograms)
                {
                    FindPrograms();
                    nextPrograms = now + (gone == 0 && _close is null ? 2000 : ProcessMs);
                    KeepClosing(now);
                }
                else if (_close is not null && _closeSince == 0) nextPrograms = 0;
                var front = Native.InFront();
                var frontPid = front == 0 ? 0 : PidOf(front);
                var mine = frontPid == Environment.ProcessId;
                var games = front == 0 || frontPid == pid || IsGame(frontPid);

                if (shown == 0 || !IsWindowVisible(shown) || PidOf(shown) != pid)
                {
                    // Gone. Another of its windows takes over: a new one after a change of the screen mode, its own
                    // launcher, a report about a crash.
                    var next = GameWindow();
                    if (next != 0)
                    {
                        (shown, pid) = (_big = next, PidOf(next));
                        report = _filled && (KindOf(next) == "#32770" || !PathOf(pid).Equals(first, StringComparison.OrdinalIgnoreCase));
                        _filled |= CoversMine(next);
                        if (program != 0) CloseHandle(program);
                        program = OpenProcess(Synchronize, false, pid);
                        if (gone != 0)
                        {
                            Say($"another window of the game ({KindOf(next)}, {Path.GetFileName(PathOf(pid))})");
                            if (mine && !home) Native.GiveFront(next);
                            Uncover(home ? 0 : next);
                        }
                        _leaving = _back = false;
                        (gone, back, had, behind, times) = (0, 0, false, false, 0);
                        continue;
                    }
                    if (shown == 0)
                    {
                        // It runs, and never had a window to go by.
                        if (_game.Count == 0) return;
                        Thread.Sleep(FollowMs * 3);
                        continue;
                    }
                }
                else
                {
                    // Still there: remember whether the user was in the game, for when it goes.
                    elsewhere = !games && !mine && !IsStore(frontPid) && !IsQuiet(front);
                    if (front != 0 && !mine) _wantsHome = false;
                    if (_overGame && front != 0 && front != _window) Uncover(front);
                    var unseen = front == _window && IsBehind(shown);
                    if (!unseen) (unseenSince, hands) = (0, now - handed > 10_000 ? 0 : hands);
                    else if (_wantsHome && !_resume)
                    {
                        unseen = false;
                        if (!_overGame) SetWindowPos(_window, Topmost, 0, 0, 0, 0, InPlace);
                        _overGame = true;
                    }
                    else if (unseenSince == 0) unseenSince = now;
                    else if (now - unseenSince >= UnseenMs && now - handed >= HandMs && hands < HandTimes && !_resume && _close is null)
                    {
                        // Everybody sees the game, and the controller and the keyboard go to the launcher.
                        handed = now;
                        if (++hands == 1) Say("on screen without the front, given to it");
                        else if (hands == HandTimes) Say("it doesn't take the front");
                        Native.BringToFront(shown);
                    }
                    home = mine && !unseen;
                    if (_resume)
                    {
                        _resume = _wantsHome = false;
                        if (mine && _close is null) BackToGame(shown, pause);
                        continue;
                    }
                    Point(report && games && front != 0 ? Clickable(front) : 0);
                    if (games && !behind && CoversMine(shown)) _behind(behind = true);
                    else if (behind && (home || elsewhere)) _behind(behind = false);
                    var wait = home ? HomeMs : FollowMs;
                    if (program == 0 || WaitForSingleObject(program, (uint)wait) != 0) { if (program == 0) Thread.Sleep(wait); }
                    else pause.For(KeepMs); // it ended: its window goes with it
                    continue;
                }

                if (gone == 0)
                {
                    Point(0);
                    if (elsewhere) { _message = _filled; return; } // the user is doing something else: no hurry (MainWindow.ConsoleGameClosed)
                    gone = ran = now;
                    nextPrograms = 0;
                    _leaving = !home; // the home screen is up already, and stays usable
                    Cover();
                    _going();
                }
                var ended = program == 0 ? !_game.Contains(pid) : WaitForSingleObject(program, 0) == 0;
                if (!ended) ran = now;
                if (back == 0)
                {
                    if (ended || now - gone >= LeftMs)
                    {
                        back = took = now;
                        (_back, _leaving) = (true, false);
                        Say($"closed{(ended ? "" : " its window")}, back after {now - gone} ms");
                        _home();
                    }
                }
                else
                {
                    if (mine) had = true;
                    else if (front != 0 && !IsQuiet(front) && had && !IsStore(frontPid)) { Uncover(front); _message = true; return; } // the user, or a message
                    else if (front != 0 && now - took >= TakeBackMs)
                    {
                        if (times == TakeBackTimes) { Say($"{Path.GetFileName(StorePath(frontPid))} wants the front"); Uncover(front); _message = true; return; }
                        if (times++ == 0) Say($"front taken back from {Path.GetFileName(StorePath(frontPid))}");
                        took = now;
                        _home();
                    }
                    if (now - Math.Max(back, ran) >= BackMs || now - back >= BackAtMost) return;
                }
                if (!KeepOnTop()) return;
                pause.For(KeepMs * 2);
            }
        }
        finally { if (program != 0) CloseHandle(program); }
    }

    private const int UnseenMs = 150, HandMs = 500, HandTimes = 10;
    private const int HomeMs = 30;   // quicker while the home screen waits for Resume
    private const int CloseMs = 5000; // for the game to close itself

    /// <summary>The front to the game, and the launcher (black by now) fades off it. One that was minimized as it lost the
    /// screen just comes back up.</summary>
    private void BackToGame(nint game, Pause pause)
    {
        Say("resumed");
        if (IsIconic(game))
        {
            ShowWindowAsync(game, 9 /* SW_RESTORE */);
            Native.GiveFront(game);
            return;
        }
        Cover();
        Reveal(game, pause, turnBlack: false);
    }

    /// <summary>The game's own programs that run: in its folder, or next to the one with the window. Not everything it
    /// started, which can be the web browser.</summary>
    private IEnumerable<int> Programs()
    {
        var beside = Path.GetDirectoryName(PathOf(PidOf(_big)));
        return _game.Where(p => IsGame(p) && PathOf(p) is { Length: > 0 } path
            && ((_folder is not null && path.StartsWith(_folder, StringComparison.OrdinalIgnoreCase))
                || (beside is { Length: > 0 } && string.Equals(Path.GetDirectoryName(path), beside, StringComparison.OrdinalIgnoreCase))));
    }

    private void KeepClosing(long now)
    {
        if (_close is not { } close || close.Task.IsCompleted) return;
        var running = Programs().ToList();
        if (running.Count == 0) { close.TrySetResult(true); return; }
        if (_closeSince == 0)
        {
            (_closeSince, _ended) = (now, false);
            var windows = Native.AppWindows().Where(w => running.Contains(w.Pid)).ToList();
            foreach (var (window, _) in windows) Native.AskToClose(window);
            if (windows.Count == 0) _closeSince = now - CloseMs; // nothing to ask
            Say($"asked to close ({windows.Count} windows)");
        }
        else if (!_ended && now - _closeSince >= CloseMs)
        {
            _ended = true;
            var refused = running.Count(p => !End(p));
            Say($"still open, {running.Count - refused} programs ended{(refused > 0 ? $", {refused} refused" : "")}");
        }
        else if (now - _closeSince >= CloseMs + 3000)
        {
            _closeSince = 0;
            _close = null;
            close.TrySetResult(false);
        }

        static bool End(int pid)
        {
            var program = OpenProcess(1 /* PROCESS_TERMINATE */, false, pid);
            if (program == 0) return false;
            var ended = TerminateProcess(program, 1);
            CloseHandle(program);
            return ended;
        }
    }

    /// <summary>A game of the library that is open already: the one whose window is <paramref name="front"/>, or else one that
    /// fills the screen.</summary>
    public static (Game Game, nint Window)? FindOpenGame(IReadOnlyList<Game> games, nint front)
    {
        // The one that was in front goes first, and as it is: many games minimize themselves the moment they lose the screen.
        var windows = OpenWindows().Where(w => w.Handle != front && FillsScreen(w)).Select(w => w.Handle).ToList();
        if (front != 0) windows.Insert(0, front);
        List<(Game Game, string Folder)>? folders = null;
        foreach (var window in windows)
        {
            if (Native.ProcessPath(PidOf(window)) is not { } path || Turbo.IsStoreLauncher(path) || IsQuiet(window)) continue;
            folders ??= [.. from g in games let folder = Turbo.GameFolder(g) where folder is not null select (g, folder + Path.DirectorySeparatorChar)];
            foreach (var (game, folder) in folders)
                if (path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) return (game, window);
        }
        return null;
    }

    /// <summary>A window of the game's that is open now, one that fills the screen first.</summary>
    private nint GameWindow()
    {
        nint found = 0;
        foreach (var w in OpenWindows())
        {
            if (!IsGame(w.Pid) || !(w.Titled || FillsScreen(w)) || IsQuiet(w.Handle)) continue;
            if (FillsScreen(w)) return w.Handle;
            if (found == 0 && (w.Style & (WsExNoActivate | WsExToolWindow)) == 0) found = w.Handle;
        }
        return found;
    }

    private bool IsStore(int pid)
    {
        var path = StorePath(pid);
        return Turbo.IsStoreLauncher(path) || path.EndsWith(@"\steamwebhelper.exe", StringComparison.OrdinalIgnoreCase)
            || path.Contains(@"\Epic Games\Launcher\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The program's file, also when it only just started.</summary>
    private string StorePath(int pid) => PathOf(pid) is { Length: > 0 } known ? known : Native.ProcessPath(pid) ?? "";

    /// <summary>Nothing of the launcher's window can be seen behind this one.</summary>
    private bool CoversMine(nint window)
    {
        GetWindowRect(window, out var r);
        GetWindowRect(_window, out var mine);
        return !IsIconic(window) && r.Left <= mine.Left && r.Top <= mine.Top && r.Right >= mine.Right && r.Bottom >= mine.Bottom;
    }

    /// <summary>This window is above the launcher's and covers all of it.</summary>
    private bool IsBehind(nint window)
    {
        if (!CoversMine(window)) return false;
        for (var w = GetWindow(_window, 3 /* the one above */); w != 0; w = GetWindow(w, 3))
            if (w == window) return true;
        return false;
    }

    // ---------- Programs ----------

    /// <summary>Which programs run, and which of them are the game's: in its folder, or started by one that is.</summary>
    private void FindPrograms()
    {
        var first = _paths.Count == 0;
        var ids = Native.ProcessIds();
        var running = ids.ToHashSet();
        foreach (var gone in _paths.Keys.Where(p => !running.Contains(p)).ToList())
        {
            _paths.Remove(gone);
            _before.Remove(gone);
        }
        var fresh = ids.Where(p => !_paths.ContainsKey(p)).ToList();
        foreach (var pid in fresh)
        {
            var path = _paths[pid] = Native.ProcessPath(pid) ?? "";
            if (first) _before.Add(pid);
            else if (Turbo.IsStoreLauncher(path) && !path.EndsWith(@"\steamwebhelper.exe", StringComparison.OrdinalIgnoreCase)) _storeSeen = true;
            if (_folder is not null && pid != Environment.ProcessId && path.StartsWith(_folder, StringComparison.OrdinalIgnoreCase)) _family.Add(pid);
        }
        if (!first && fresh.Count > 0 && _family.Count > 0)
        {
            var parents = OtherApps.Parents();
            // Until no more are found: a program and the one that started it can both be new. One that handed over and
            // closed still counts for what it started.
            while (fresh.RemoveAll(p => parents.TryGetValue(p, out var parent) && _family.Contains(parent) && _family.Add(p)) > 0) { }
        }
        _game.Clear();
        _game.UnionWith(_family.Where(running.Contains));
        _started = _game.Count > 0;
        if (_game.Count > 0 && !_gameSeen)
        {
            _gameSeen = true;
            Say($"game program ({Path.GetFileName(PathOf(_game.First()))})");
        }
    }

    private string PathOf(int pid) => _paths.TryGetValue(pid, out var path) ? path : "";

    // ---------- On top, aside, and away ----------

    private void Cover()
    {
        Point(0);
        _covering = FrameRate.Covered = true;
        _overGame = false;
        _coverSince = Environment.TickCount64;
        SetWindowPos(_window, Topmost, 0, 0, 0, 0, InPlace);
    }

    /// <summary>
    /// Puts the loading screen back over anything that got above it: the game's windows, the taskbar, and any other big
    /// one, and EA's banner. Other small ones stay (the volume, a message's note). False when something keeps coming back over it, which
    /// would only flicker: that one gets the screen.
    /// </summary>
    private bool KeepOnTop()
    {
        var over = Over();
        if (over == 0) return true;
        var now = Environment.TickCount64;
        if (now - _burstSince > 2000) (_burstSince, _burst) = (now, 0);
        if (++_burst > 60)
        {
            Say($"something kept coming back over it ({KindOf(over)})");
            Uncover(_big);
            return false;
        }
        SetWindowPos(_window, Topmost, 0, 0, 0, 0, InPlace);
        _raised++;
        if (Over() == over) _above.Add(over); // Windows' own layers can't be covered
        return true;
    }

    private nint Over()
    {
        GetWindowRect(_window, out var mine);
        for (var w = GetWindow(_window, 3 /* the one above */); w != 0; w = GetWindow(w, 3))
        {
            if (!IsWindowVisible(w) || _above.Contains(w)) continue;
            GetWindowRect(w, out var r);
            long width = Math.Min(r.Right, mine.Right) - Math.Max(r.Left, mine.Left), height = Math.Min(r.Bottom, mine.Bottom) - Math.Max(r.Top, mine.Top);
            if (width <= 0 || height <= 0) continue;
            var pid = PidOf(w);
            if (pid == Environment.ProcessId) continue; // the FPS counter
            var big = width * height * 10 >= (long)(mine.Right - mine.Left) * (mine.Bottom - mine.Top);
            if (!big && !_game.Contains(pid) && !IsEpicOrEa(pid) && KindOf(w) is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd")) continue;
            if (DwmGetWindowAttribute(w, 14 /* DWMWA_CLOAKED */, out var cloaked, 4) == 0 && cloaked != 0) continue;
            return w;
        }
        return 0;
    }

    /// <summary>Behind a window that needs the screen, still full screen: its question or launcher shows over the art.</summary>
    private void StepAside(nint window)
    {
        Say($"stepped aside for {Path.GetFileName(PathOf(PidOf(window)))} ({KindOf(window)})");
        _aside(true);
        if (PidOf(Native.InFront()) == Environment.ProcessId) Native.GiveFront(window);
        Uncover(window);
        _asideSince = Environment.TickCount64;
        _asideForEpic = IsEpic(PidOf(window));
        Point(Native.InFront() == window ? Clickable(window) : 0); // one without the front gets it in a moment
        _waiting.Clear();
    }

    /// <summary>Not on top any more: right behind <paramref name="window"/>, or just an ordinary window (0).</summary>
    private void Uncover(nint window)
    {
        _covering = FrameRate.Covered = _overGame = false;
        if (window != 0) SetWindowPos(_window, window, 0, 0, 0, 0, InPlace); // behind an ordinary window it stops being on top
        if (window == 0 || (GetWindowLongPtrW(_window, GwlExStyle) & WsExTopmost) != 0)
            SetWindowPos(_window, NotTopmost, 0, 0, 0, 0, InPlace);
    }

    /// <summary>The window in front when it isn't the launcher's, so that giving up never puts the launcher over it.</summary>
    private static nint OtherInFront() =>
        Native.InFront() is var front and not 0 && PidOf(front) != Environment.ProcessId && !IsQuiet(front) ? front : 0;

    /// <summary>The game is running behind the loading screen: to black, and then the black fades off the game.</summary>
    private void Reveal(nint game, Pause pause, bool turnBlack = true)
    {
        GiveFront(game);
        if (turnBlack) _black();
        var (gave, again) = (Environment.TickCount64, 0);
        // Also when it is black already, the game needs a moment to draw again once it has the front.
        for (var until = gave + (turnBlack ? BlackMs + 30 : 120); Environment.TickCount64 < until; pause.For(KeepMs))
        {
            KeepOnTop();
            SeeThatItHasIt();
        }

        var style = GetWindowLongPtrW(_window, GwlExStyle);
        SetWindowLongPtrW(_window, GwlExStyle, style | WsExLayered | WsExTransparent); // clicks already go to the game
        SetLayeredWindowAttributes(_window, 0, 255, 2 /* LWA_ALPHA */);
        var clock = Stopwatch.StartNew();
        for (double t; (t = clock.Elapsed.TotalMilliseconds / FadeMs) < 1 && !_stop;)
        {
            SetLayeredWindowAttributes(_window, 0, (byte)(255 * (1 - t * t * (3 - 2 * t))), 2);
            DwmFlush(); // once for each picture the screen shows
            pause.For(2);
            SeeThatItHasIt();
        }
        SetLayeredWindowAttributes(_window, 0, 0, 2);
        Uncover(game);
        SetWindowLongPtrW(_window, GwlExStyle, GetWindowLongPtrW(_window, GwlExStyle) & ~(nint)(WsExLayered | WsExTransparent));
        if (again > 0) Say($"the front was given to it {again + 1} times, {(Native.IsInFront(_window) ? "and the launcher still has it" : "now it is there")}");

        // The launcher can get it back by itself meanwhile, or the game wasn't ready to take it.
        void SeeThatItHasIt()
        {
            if (Environment.TickCount64 - gave < 60 || !Native.IsInFront(_window)) return;
            gave = Environment.TickCount64;
            again++;
            Native.BringToFront(game);
        }
    }

    /// <summary>The front to the game, when the launcher or a store that is done still has it.</summary>
    private void GiveFront(nint game)
    {
        var pid = PidOf(Native.InFront());
        if (pid == Environment.ProcessId) Native.GiveFront(game);
        else if (IsEpicOrEa(pid) || IsKept(Native.InFront())) Native.BringToFront(game);
    }

    private void Say(string what) =>
        App.Note($"start: {_name}, {(Environment.TickCount64 - _began) / 1000.0:0.0} s: {what}");

    // ---------- Windows ----------

    /// <summary>A visible window of another program, front to back.</summary>
    private readonly record struct Open(nint Handle, int Pid, Rect Area, nint Style, bool Titled);

    [ThreadStatic] private static List<Open>? _found;

    private static List<Open> OpenWindows()
    {
        _found = [];
        EnumWindows(&OnWindow, 0);
        var found = _found;
        _found = null;
        return found;
    }

    [UnmanagedCallersOnly]
    private static int OnWindow(nint window, nint param)
    {
        if (!IsWindowVisible(window) || IsIconic(window)) return 1;
        var pid = PidOf(window);
        if (pid == Environment.ProcessId) return 1;
        if (!GetWindowRect(window, out var area) || area.Right - area.Left < 40 || area.Bottom - area.Top < 40) return 1;
        if (DwmGetWindowAttribute(window, 14 /* DWMWA_CLOAKED */, out var cloaked, 4) == 0 && cloaked != 0) return 1;
        _found?.Add(new Open(window, pid, area, GetWindowLongPtrW(window, GwlExStyle), GetWindowTextLengthW(window) > 0));
        return 1;
    }

    private static int PidOf(nint window)
    {
        GetWindowThreadProcessId(window, out var pid);
        return pid;
    }

    private static string KindOf(nint window)
    {
        var name = stackalloc char[128];
        return new string(name, 0, Math.Max(0, GetClassNameW(window, name, 128)));
    }

    private static string TitleOf(nint window)
    {
        var title = stackalloc char[128];
        return new string(title, 0, Math.Max(0, GetWindowTextW(window, title, 128)));
    }

    /// <summary>Short waits that really are short (Thread.Sleep can take 16 ms), without speeding up Windows' clock for
    /// the whole PC.</summary>
    private sealed class Pause : IDisposable
    {
        private readonly nint _timer = CreateWaitableTimerExW(0, 0, 2 /* high resolution */, 0x1F0003);

        public void For(int ms)
        {
            var due = -10_000L * ms;
            if (_timer != 0 && SetWaitableTimer(_timer, &due, 0, 0, 0, 0)) WaitForSingleObject(_timer, 1000);
            else Thread.Sleep(ms);
        }

        public void Dispose()
        {
            if (_timer != 0) CloseHandle(_timer);
        }
    }

    private const nint Topmost = -1, NotTopmost = -2;
    private const uint InPlace = 0x13; // SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE
    private const int GwlExStyle = -20;
    private const nint WsExTopmost = 0x8, WsExTransparent = 0x20, WsExToolWindow = 0x80, WsExLayered = 0x80000, WsExNoActivate = 0x8000000;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint Size;
        public Rect Area, Work;
        public uint Flags;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumWindows(delegate* unmanaged<nint, nint, int> callback, nint param);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindow(nint window, uint command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint window, out Rect rect);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out int pid);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowTextLengthW(nint window);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowTextW(nint window, char* title, int max);

    [LibraryImport("user32.dll")]
    private static partial int GetClassNameW(nint window, char* name, int max);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindowLongPtrW(nint window, int index);

    [LibraryImport("user32.dll")]
    private static partial nint SetWindowLongPtrW(nint window, int index, nint value);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetLayeredWindowAttributes(nint window, uint key, byte alpha, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint window, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint window, uint attribute, out int value, uint size);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmFlush();

    [LibraryImport("shell32.dll")]
    private static partial int SHQueryUserNotificationState(out int state);

    [LibraryImport("kernel32.dll")]
    private static partial nint CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWaitableTimer(nint timer, long* due, int period, nint routine, nint argument, int resume);

    [LibraryImport("kernel32.dll")]
    private static partial uint WaitForSingleObject(nint handle, uint ms);

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo { public uint Size, Time; }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLastInputInfo(ref LastInputInfo info);

    [LibraryImport("user32.dll")]
    private static partial short GetAsyncKeyState(int key);

    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(nint process, uint access, out nint token);

    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTokenInformation(nint token, int kind, out int value, int size, out int written);

    private const uint Synchronize = 0x100000;

    [LibraryImport("kernel32.dll")]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(nint process, uint code);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindowAsync(nint window, int how);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
