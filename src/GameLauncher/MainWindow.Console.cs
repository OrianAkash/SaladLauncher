using GameLauncher.Models;
using GameLauncher.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace GameLauncher;

/// <summary>
/// Console mode (ConsoleView) from the window's side: going in and out, the controller, and Turbo.
/// - In: the console button in the top bar, F11, the controller's Menu button while the launcher is in front, or
///   starting with --console (how "Start with Windows" starts it). With "Start in Console Mode" on, every start is
///   one, and so is opening the window out of the tray (ComeUp). A start that waits in the tray still only waits.
///   The window goes full screen, the desktop page is collapsed (so it costs nothing while hidden), and the glass
///   backdrop is turned off under the opaque console screen.
/// - Turbo is on for every game started in console mode (unless Game settings says Always off for it), without
///   pausing Windows services: that needs Windows' permission prompt, which a controller can't answer (Orian's
///   call). Leaving puts the Turbo switch back to the user's own setting.
/// - The controller is read while the window is in front: every frame in console mode, ten times a second on the
///   desktop (only to notice Menu). A game in front has it to itself, but for the Xbox or PlayStation button,
///   which brings console mode to the front.
/// - Windows' notifications are off from going in to going out, games included (Services/DoNotDisturb.cs).
/// - Out: Desktop mode in the quick menu, or F11. The window comes back to the size it had.
/// </summary>
public sealed partial class MainWindow : IConsoleHost
{
    private ConsoleView? _console;
    private bool _inConsole;
    private Gamepad? _pad;
    private bool _wasMaximized;
    private bool _consoleTurbo;
    private DispatcherTimer? _padStatusTimer;

    private void SetUpConsole()
    {
        _pad = new Gamepad(DispatcherQueue);
        _pad.Pressed += OnPadPressed;
        _pad.ConnectionChanged += () => RefreshPadStatus();
        _pad.KindChanged += () => { _console?.PadIs(_pad.Kind); RefreshPadStatus(); };
        UiSound.On = PcControls.Settings.Sounds;
        UiSound.Felt = kind =>
        {
            // Only for somebody holding the controller, not for the keyboard or the mouse.
            if (!_inConsole || !PcControls.Settings.Vibration || _console is not { PadInUse: true }) return;
            if (kind == UiSound.Kind.Bump) _pad.Vibrate(Buzz.Bump);
            else if (kind == UiSound.Kind.Launch) _pad.Vibrate(Buzz.Launch);
        };
        FrontChanged += active =>
        {
            ReadPad(active || _console is { Starting: true });
            _console?.WindowActive(active && _inConsole);
            if (active) LookSoon(1500); // back from the desktop, maybe from installing something
        };
        AtStart(DoNotDisturb.Recover);
        if (!App.StartsInTray && (PcControls.Settings.StartInConsole || Environment.GetCommandLineArgs().Contains(PcControls.ConsoleArgument)))
        {
            (_wasMaximized, _opensMaximized) = (_opensMaximized, false); // for when it goes back to the desktop
            AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen); // before it shows, or a small window flashes by first
            Root.Loaded += (_, _) => EnterConsole();
        }
    }

    /// <summary>The window came to the front (true), or another one did.</summary>
    private event Action<bool>? FrontChanged;

    private DispatcherTimer? _frontTimer;
    private long _frontSoon;

    private void WatchFront()
    {
        var window = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (!Native.TestFront)
        {
            Activated += (_, e) => FrontIs(e.WindowActivationState != WindowActivationState.Deactivated);
            _frontTimer = new DispatcherTimer();
            _frontTimer.Tick += (_, _) =>
            {
                if (Native.IsInFront(window)) FrontIs(true);
                else if (Environment.TickCount64 > _frontSoon) _frontTimer.Interval = TimeSpan.FromMilliseconds(500);
            };
            return;
        }
        // Tests, out of sight, where Windows never says so.
        var was = true;
        var look = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        look.Tick += (_, _) => { if (Native.IsInFront(window) is var now && now != was) FrontChanged?.Invoke(was = now); };
        look.Start();
    }

    /// <summary>What Windows says about this window, checked against who really has the front. Activated only speaks for this
    /// program: it also comes when the focus moves in here while a game has the front, and the controller would then move the
    /// home screen behind that game. It may not be told again when it comes true, so that is looked for until it does, or
    /// until another window is said to have the front.</summary>
    private void FrontIs(bool active)
    {
        _frontTimer?.Stop();
        var window = WinRT.Interop.WindowNative.GetWindowHandle(this);
        // Nobody has the front while a game is on its way to it and too busy loading to take it.
        if (active && (_inConsole && _console is { GameOn: true } ? !Native.IsInFront(window) : Native.IsOtherInFront(window)))
        {
            if (_inConsole) App.Note($"console: told it is in front, but {FrontProgram()} is");
            active = false;
            _frontSoon = Environment.TickCount64 + 1000;
            if (_frontTimer is not null)
            {
                _frontTimer.Interval = TimeSpan.FromMilliseconds(50);
                _frontTimer.Start();
            }
        }
        FrontChanged?.Invoke(active);
    }

    public void CheckFront()
    {
        var window = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (_windowActive ? !Native.IsOtherInFront(window) : !Native.IsInFront(window)) return;
        App.Note(_windowActive ? $"console: thought it was in front, but {FrontProgram()} is" : "console: in front without being told");
        FrontIs(!_windowActive);
    }

    private static string FrontProgram() => System.IO.Path.GetFileName(Native.ProcessPath(Native.FrontProcess())) ?? "nobody";

    private void ReadPad(bool active)
    {
        if (_pad is null) return;
        if (_pad.Mouse is not null) _pad.Start(16, homeOnly: _console is not { Starting: true });
        else if (active) _pad.Start(_inConsole ? 16 : 100);
        else if (_inConsole) _pad.Start(33, homeOnly: true);
        else _pad.Stop();
    }

    private void OnPadPressed(Pad pad)
    {
        if (_inConsole)
        {
            // Only Home is for a screen that isn't in front after all.
            var was = _windowActive;
            CheckFront();
            if (!was || _windowActive || pad == Pad.Home || _console is { Starting: true }) _console?.Handle(pad);
            return;
        }
        // On the desktop, the controller only does one thing: Menu opens console mode.
        if (pad != Pad.Menu || _dialogOpen) return;
        EnterConsole();
        if (_inConsole) _console?.PadUsed();
    }

    private void ConsoleButton_Click(object sender, RoutedEventArgs e) => EnterConsole();

    private void ConsoleAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_dialogOpen) return;
        args.Handled = true;
        if (_inConsole) LeaveConsole();
        else EnterConsole();
    }

    private void EnterConsole()
    {
        if (_inConsole || _dialogOpen) return;
        _inConsole = true;
        var started = System.Diagnostics.Stopwatch.StartNew();
        UiSound.Prepare();
        DoNotDisturb.Begin();

        var made = -1L;
        if (_console is null)
        {
            _console = new ConsoleView(this);
            made = started.ElapsedMilliseconds;
            Microsoft.UI.Xaml.Controls.Grid.SetRowSpan(_console, 3);
            Microsoft.UI.Xaml.Controls.Canvas.SetZIndex(_console, 10);
            Root.Children.Add(_console);
        }
        HideToast(); // what is said from here on, console mode says in its own way
        SetDesktopShown(false);

        // Already full screen when it was opened again before it was quite closed.
        if (AppWindow.Presenter is OverlappedPresenter { State: var state })
        {
            _wasMaximized = state == OverlappedPresenterState.Maximized || _opensMaximized;
            _opensMaximized = false;
            AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        }

        _consoleTurbo = true;
        SetTurboSwitch(true); // not saved: the user's own setting comes back on the way out

        _pad?.Swallow(); // the Menu press that opened it isn't also a press inside
        if (_pad is not null) _console.PadIs(_pad.Kind);
        _console.Enter();
        RefreshPadStatus();
        ReadPad(_windowActive);
        _padStatusTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _padStatusTimer.Tick -= PadStatusTick;
        _padStatusTimer.Tick += PadStatusTick;
        _padStatusTimer.Start();
        LookSoon(2000);
        // Logged at the first frame drawn after it, so layout and drawing count too.
        var ready = started.ElapsedMilliseconds;
        void FirstFrame(object? s, object e)
        {
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= FirstFrame;
            App.Note($"console: on in {started.ElapsedMilliseconds} ms ({(made >= 0 ? $"screen made in {made} ms, " : "")}ready in {ready} ms)");
        }
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += FirstFrame;
    }

    public async void LeaveConsole() => await LeaveConsoleAsync();

    private async Task LeaveConsoleAsync()
    {
        if (!_inConsole || _console is null) return;
        _inConsole = false;
        var leave = ++_leaves;
        _padStatusTimer?.Stop();
        ReadPad(_windowActive);
        _ = DoNotDisturb.End();
        await _console.LeaveAsync();
        if (_inConsole || leave != _leaves) return; // went back in meanwhile

        AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
        if (_wasMaximized && AppWindow.Presenter is OverlappedPresenter p) p.Maximize();
        SetDesktopShown(true);
        SetTurboSwitch(Turbo.Settings.On);
        // What was played meanwhile is on top now.
        ApplyFilter(keepSelection: true);
        SearchButton.Focus(FocusState.Programmatic);
        App.Note("console: off");
    }

    private int _leaves;

    /// <summary>The desktop page goes out of the way under console mode (collapsed: nothing of it is drawn).</summary>
    private void SetDesktopShown(bool shown)
    {
        var v = shown ? Visibility.Visible : Visibility.Collapsed;
        TopBarPlate.Visibility = AppTitleBar.Visibility = Toolbar.Visibility = GamesGrid.Visibility = v;
        if (!shown) { ScrollEdge.Visibility = EmptyState.Visibility = Ambient.Visibility = Visibility.Collapsed; }
        else { ApplyBackdrop(); UpdateEmptyState(); }
        if (!shown) SystemBackdrop = null; // the console screen is opaque: no glass to work out under it
    }

    private void PadStatusTick(object? sender, object e) => RefreshPadStatus();

    private void RefreshPadStatus()
    {
        if (_console is null || !_inConsole || _pad is null) return;
        _console.PadStatus(_pad.Connected, _pad.Connected ? _pad.BatteryLevel() : null);
    }

    // ---------- IConsoleHost ----------

    public IReadOnlyList<Game> ConsoleGames => _games.Where(g => !g.Hidden).ToList();

    public bool Animate => _animate;

    public bool PadRepeats => _pad is { Repeating: true };

    public bool ConsoleTurbo
    {
        get => _consoleTurbo;
        set
        {
            _consoleTurbo = value;
            SetTurboSwitch(value);
            if (!value && Turbo.Active) _ = EndTurboAsync(early: false); // off mid game: put everything back now
        }
    }

    private int _consolePlays;
    private int _cameHome = -1; // the play it is already back from

    public Task<string?> PlayFromConsole(Game game)
    {
        _consolePlays++;
        return LaunchAsync(game);
    }

    public void AskAgain(Game game)
    {
        try { GameLibrary.Launch(game, quiet: true); }
        catch (Exception e) { App.Note($"could not ask again for {game.Id}: {e.Message}"); }
    }

    public void StartOver()
    {
        ReadPad(_windowActive);
        DoNotDisturb.CheckSoon();
    }

    public void ComeHome()
    {
        if (!_inConsole) return;
        if (_cameHome != _consolePlays) _pad?.Swallow(); // the press that quit the game isn't one on Play
        _cameHome = _consolePlays;
        AppWindow.Show(true);
        Native.BringToFront(WinRT.Interop.WindowNative.GetWindowHandle(this));
        ReadPad(true);
        LookSoon(3000);
    }

    // ---------- New games ----------

    private int _lookTicket;

    /// <summary>A quiet look for games installed or removed meanwhile, once console mode is up and still: when it opens, after a
    /// game, and when the PC wakes up. Never while a game starts or runs, and not when the last one was just now.</summary>
    private async void LookSoon(int ms)
    {
        if (!_inConsole) return;
        var ticket = ++_lookTicket;
        await Task.Delay(ms);
        if (ticket == _lookTicket && _inConsole && _windowActive && _console is { GameOn: false }) RescanIfOld();
    }

    public async Task<int?> LookForGames()
    {
        while (_scanning) await Task.Delay(100); // the quiet one
        var found = await RescanAsync(quiet: true);
        return found is not { } f || (f.Failed > 0 && f.New == 0) ? null : f.New;
    }

    public Task PutBack() => Task.WhenAny(Task.Delay(4000), Task.WhenAll(
        DoNotDisturb.End(), Task.Run(() => { if (Turbo.Active) Turbo.End(reopen: false); })));

    public void TakeFront()
    {
        if (!_inConsole) return;
        var window = WinRT.Interop.WindowNative.GetWindowHandle(this);
        AppWindow.Show(true);
        Native.BringToFront(window);
        if (Native.IsInFront(window)) { ReadPad(true); CheckFront(); }
        else App.Note("console: Home was pressed, but Windows kept the launcher from the front");
    }

    public bool PadHeld => _pad is { Running: true, AnyHeld: true };

    void IConsoleHost.PointIn(GameStart? game, bool fromPad)
    {
        _pad?.PointWith(game is null || !_inConsole ? null : new PadMouse(game, place: fromPad));
        ReadPad(_windowActive || _console is { Starting: true });
    }

    public void PlayedNow(Game game)
    {
        game.LastPlayed = DateTime.Now;
        _games = GameLibrary.Sort(_games);
        _ = Task.Run(() => GameLibrary.SaveCache(_games));
        Playtime.Follow(game); // timed from here on
    }

    public void ShowMessage(string title, string text) => ShowToast(title, text, Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error);

    public void HeldIsNoPress() => _pad?.Swallow();

    public bool MessageOpen => _dialogOpen || _console is { MessageShown: true };

    public void DrawSmall(bool on) => Native.DrawSmall(WinRT.Interop.WindowNative.GetWindowHandle(this), on);

    nint IConsoleHost.Window => WinRT.Interop.WindowNative.GetWindowHandle(this);

    /// <summary>Called when the library changes (a scan, a game played) so console mode can follow.</summary>
    private void ConsoleGamesChanged()
    {
        if (_inConsole) _console?.GamesChanged();
    }

    private CancellationTokenSource? _consoleWatch;

    /// <summary>A game started in console mode without Turbo (off for that game, or in the quick menu): nothing else
    /// follows it, and console mode still has to come back when it closes.</summary>
    private async void FollowForConsole(Game game)
    {
        if (Turbo.GameFolder(game) is not { } folder) return;
        var cancel = (_consoleWatch = new CancellationTokenSource()).Token;
        var play = _consolePlays;
        try
        {
            if (await Task.Run(() => Turbo.WaitForFolderToCloseAsync(folder, cancel), cancel)) ConsoleGameClosed(play);
        }
        catch (OperationCanceledException) { } // another game was started
    }

    /// <summary>A game started from console mode closed: come back to the front, like a console going home. Mostly that
    /// happened already, the moment its window went (ComeHome); this is a few seconds later, or for a game whose window
    /// was never seen.</summary>
    /// <param name="play">Which start it was. Another game was started since: this one is none of the screen's business.</param>
    private async void ConsoleGameClosed(int play, bool appsReopened = false)
    {
        if (!_inConsole || play != _consolePlays || (_cameHome == _consolePlays && !appsReopened)) return;
        if (_cameHome != _consolePlays) _console?.GameClosed();
        var window = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var plays = _consolePlays;
        AppWindow.Show(true);
        Native.BringToFront(window);
        // Apps Turbo opened again can take a moment to show up; come back over them once more (unless another
        // game was started meanwhile).
        await Task.Delay(2000);
        if (_inConsole && plays == _consolePlays && !Native.IsInFront(window)) Native.BringToFront(window);
    }
}
