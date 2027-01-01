using GameLauncher.Models;
using GameLauncher.Services;
using Microsoft.UI.Xaml;

namespace GameLauncher;

/// <summary>
/// A game that is running, seen from the home screen. The Xbox or PlayStation button goes home while the game stays open:
/// the launcher is right behind it, black, so its home screen fades up out of that with the highlight on Resume. Resume (or
/// the button again) goes back the way a game starts, the launcher's picture fading off the game. Close game asks, then lets
/// the game close itself, and ends it when it doesn't. The volume, Sleep and the rest are in the quick menu as always.
/// One game at a time, like a console: playing another one asks to close this one first. While one runs there is no music
/// here, since the game's own can still be playing.
/// The button also finds a game that was started some other way (from its store, or before console mode opened).
/// </summary>
public sealed partial class ConsoleView
{
    private Game? _running;
    private bool _resuming, _closing;

    /// <summary>The game that is open now: its Play is Resume.</summary>
    private bool IsRunning(Game? game) => game is not null && _running?.Id == game.Id;

    private void SetRunning(Game? game)
    {
        if (game is null ? _running is null : IsRunning(game)) return;
        _running = game;
        if (game is null) _closing = false;
        // On its cover too, so it is known from anywhere in the row and in the library.
        foreach (var tile in _shelf) if (tile.Playing is { } mark) mark.Visibility = IsRunning(tile.Game) ? Visibility.Visible : Visibility.Collapsed;
        foreach (var one in _host.ConsoleGames) one.IsRunning = IsRunning(one);
        RefreshRunning();
        if (_awake) { if (game is null) PickMusicSoon(350); else StopMusic(0.6); }
    }

    /// <summary>Resume or Play, and Close game, for the focused game.</summary>
    private void RefreshRunning()
    {
        RefreshGamePage();
        if (FocusedShelfGame is not { } game) return;
        var running = IsRunning(game);
        PlayLabel.Text = !running ? "Play" : _closing ? "Closing" : "Resume";
        PlayGlyph.Visibility = running && _closing ? Visibility.Collapsed : Visibility.Visible;
        ShowMeta(game);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PlayButton, running ? $"Resume {game.Name}" : game.PlayLabel);
        RefreshInfoActions();
    }

    /// <summary>Hours played as last read, by game: there at once the next time, and read again behind it.</summary>
    private readonly Dictionary<string, string?> _hoursPlayed = [];

    /// <summary>"Played 2 days ago" over Play, and "128 hours played" in its pill at the bottom right. The hours come from
    /// files, so they are read off this thread.</summary>
    private async void ShowMeta(Game game)
    {
        Show(known: _hoursPlayed.TryGetValue(game.Id, out var last), last);
        await Task.Delay(150); // not for every game the highlight only passes
        if (!Here()) return;
        var hours = await Task.Run(() => Playtime.Text(Playtime.Of(game)));
        _hoursPlayed[game.Id] = hours;
        if (Here()) Show(known: true, hours);

        bool Here() => ReferenceEquals(game, FocusedShelfGame);
        void Show(bool known, string? hours)
        {
            // A store can know the hours of a game and not when it was played: then only the pill says something.
            InfoMeta.Text = IsRunning(game) ? "Playing now" : game.LastPlayed is not null ? game.LastPlayedText : known && hours is null ? "Not played yet" : "";
            InfoMeta.Visibility = InfoMeta.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowHours(hours);
        }
    }

    /// <param name="hours">Null: the pill goes away, with what it said still in it while it fades.</param>
    private void ShowHours(string? hours)
    {
        if (hours is not null) HoursText.Text = $"{hours} played";
        HoursPill.Opacity = hours is null ? 0 : 1;
    }

    private void AddCloseAction() =>
        AddInfoAction("\uE711", "Close game", iconOnly: false, game => IsRunning(game) && !_closing, game => AskToClose(game, then: null));

    // ---------- The Xbox and the PlayStation button ----------

    private void HomeButton()
    {
        if (_start is not null || _resuming || _follow is { Leaving: true }) return;
        if (!_windowActive) { ComeFromGame(); return; }
        var home = !_library && !_menuOpen && !_askOpen && !_keysOpen && _overlays.Count == 0;
        if (home && _running is not null && !_closing) { Resume(); return; }
        if (home && _zone == Zone.Shelf && _shelfIndex == 0) return; // as far home as it gets
        CloseAsk();
        CloseMenu(instant: false);
        CloseKeys();
        CloseOverlays(instant: false);
        if (_library)
        {
            _searching = false;
            _query = "";
            ShowPage(library: false);
        }
        FocusRunning();
        UiSound.Play(UiSound.Kind.Back);
    }

    /// <summary>The highlight on Resume, or on the first game when none runs.</summary>
    private void FocusRunning()
    {
        var index = Math.Max(0, _shelf.FindIndex(t => IsRunning(t.Game)));
        _zone = _running is null ? Zone.Shelf : Zone.Play;
        _playIndex = 0;
        if (index != _shelfIndex) MoveShelfTo(index);
        RefreshFocus();
    }

    /// <summary>Pressed in a game (or in any other app while console mode is on): the home screen comes to the front.</summary>
    private async void ComeFromGame()
    {
        CloseAsk(instant: true);
        CloseMenu(instant: true);
        CloseOverlays(instant: true);
        if (_library) { CloseKeys(); _searching = false; _query = ""; ShowPage(library: false, instant: true); }
        _shelfStale = true;
        _zone = _running is null ? Zone.Shelf : Zone.Play;
        _playIndex = 0;
        var front = Native.InFront(); // before it is the launcher
        _host.TakeFront();
        _follow?.GoHome();
        UiSound.Play(UiSound.Kind.Open);
        if (_running is null)
        {
            await FindRunning(front);
            _follow?.GoHome();
        }
        FocusRunning();
    }

    /// <summary>Console mode opens, maybe over a game that was started on the desktop.</summary>
    private async void FindOpenGame()
    {
        await FindRunning(front: 0);
        if (_running is not null && _start is null && !_library && _overlays.Count == 0) FocusRunning();
    }

    /// <summary>A game nobody told us about: the one whose window was in front, or fills the screen.</summary>
    private async Task FindRunning(nint front)
    {
        var games = _host.ConsoleGames;
        var found = await Task.Run(() => GameStart.FindOpenGame(games, front));
        if (found is not { } open || _running is not null || _start is not null || Visibility != Visibility.Visible) return;
        _follow?.Stop(replaced: true);
        _pending = null;
        _follow = MakeStart(open.Game);
        _follow.Attach(open.Window);
        _host.PlayedNow(open.Game);
        SetRunning(open.Game);
        BuildShelf(focus: 0, entering: false); // it is the latest now
    }

    // ---------- Back to the game, or closing it ----------

    private async void Resume()
    {
        if (_follow is not { } game || _resuming || _closing) return;
        _resuming = true;
        UiSound.Play(UiSound.Kind.Accept);
        Sleep(0.2);
        Curtain(true, 180);
        // The game reads the controller too: it shouldn't find the button that was pressed here still down.
        var until = Environment.TickCount64 + 800;
        await Task.Delay(190);
        while (_host.PadHeld && Environment.TickCount64 < until) await Task.Delay(16);
        if (_follow == game) game.Resume();
        for (var i = 0; i < 20 && _windowActive && _follow == game; i++) await Task.Delay(100);
        _resuming = false;
        if (!_windowActive || _start is not null) return;
        // It didn't take the front (it hangs, or closed that moment).
        Curtain(false, 240);
        Wake();
    }

    /// <param name="then">What the game is closed for, if anything: the other game to play.</param>
    private void AskToClose(Game game, Game? then) => Ask(
        then is null ? $"Close {game.Name}" : $"Close {game.Name} first", IsRunning(game) ? "Anything you haven't saved is lost" : "It is still starting",
        then is null ? "Close game" : "Close and play", async () =>
        {
            if (then is not null && _pending?.Id == game.Id && _follow is { } waiting)
            {
                // Not on screen yet, so there is nothing to save: it ends on its own while the other one starts.
                if (!SameFolder(game, then)) waiting.CloseWhenSeen();
                else waiting.Stop(replaced: true);
                _follow = null;
                _pending = null;
                Play(then);
                return;
            }
            if (_follow is not { } follow || _closing || !IsRunning(game))
            {
                if (then is not null && _running is null) Play(then); // it closed by itself while this was asked
                return;
            }
            _closing = true;
            RefreshRunning();
            FocusRunning();
            var closed = await follow.CloseAsync();
            if (!closed)
            {
                _closing = false;
                RefreshRunning();
                _host.ShowMessage($"Could not close {game.Name}", "Windows doesn't allow it, so close it in the game itself");
                return;
            }
            SetRunning(null);
            RefreshFocus();
            if (then is not null) Play(then);
        });

    /// <summary>One of the two is inside the other's folder (an emulator's games), so they can't be told apart.</summary>
    private static bool SameFolder(Game one, Game other) =>
        Turbo.GameFolder(one) is not { } a || Turbo.GameFolder(other) is not { } b
        || $"{a}\\".StartsWith($"{b}\\", StringComparison.OrdinalIgnoreCase) || $"{b}\\".StartsWith($"{a}\\", StringComparison.OrdinalIgnoreCase);
}
