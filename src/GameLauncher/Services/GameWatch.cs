namespace GameLauncher.Services;

/// <summary>
/// Tells, from a check every couple of seconds, whether a game Turbo follows is still starting, playing, or over.
/// Many games start through a small program of their own that hands over to a store's launcher and quits: from
/// Steam, Red Dead Redemption 2 runs PlayRDR2.exe, which opens the Rockstar launcher and exits, and the launcher
/// starts the game itself a while later. So a game only counts as playing once something from its folder has kept
/// running for a minute. Until then a quiet folder means "still starting": Turbo waits up to five minutes after
/// the last sign of the game, or up to fifteen while a store launcher that opened for it is up (signing in or
/// updating). Once playing, a few quiet checks in a row mean the game closed.
/// </summary>
/// <param name="playing">The game was already playing when this watch took over (the launcher's guard).</param>
public sealed class GameWatch(DateTime start, int quietChecksToEnd, TimeSpan slack, bool playing = false)
{
    public static readonly TimeSpan Settles = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan WaitForGame = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan WaitForLauncher = TimeSpan.FromMinutes(15);

    public enum State { Starting, Playing, Over, NeverStarted }

    private DateTime? _runningSince;
    private DateTime _lastSign = start;
    private bool _seen;
    private bool _playing = playing;
    private int _quiet;

    public State Last { get; private set; } = State.Starting;

    /// <param name="gameRunning">Something from the game's folder is running.</param>
    /// <param name="launcherOpened">A store launcher that wasn't running when Turbo began is running now.</param>
    public State Check(DateTime now, bool gameRunning, bool launcherOpened) => Last = Next(now, gameRunning, launcherOpened);

    private State Next(DateTime now, bool gameRunning, bool launcherOpened)
    {
        if (gameRunning)
        {
            _seen = true;
            _quiet = 0;
            _lastSign = now;
            _runningSince ??= now;
            if (now - _runningSince >= Settles) _playing = true;
            return _playing ? State.Playing : State.Starting;
        }
        _runningSince = null;
        if (_playing) return ++_quiet >= quietChecksToEnd ? State.Over : State.Playing;

        var waited = now - _lastSign;
        if (waited <= WaitForGame + slack) return State.Starting;
        if (launcherOpened && waited <= WaitForLauncher + slack) return State.Starting;
        return _seen ? State.Over : State.NeverStarted;
    }
}
