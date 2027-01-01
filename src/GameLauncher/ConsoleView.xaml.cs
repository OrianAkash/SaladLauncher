using System.Numerics;
using System.Runtime.InteropServices;
using GameLauncher.Models;
using GameLauncher.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace GameLauncher;

/// <summary>What console mode needs from the window around it.</summary>
internal partial interface IConsoleHost
{
    /// <summary>The games to show (none hidden), most recently played first.</summary>
    IReadOnlyList<Game> ConsoleGames { get; }
    /// <summary>Starts a game. Null once it was asked for, else why it could not be (the message is on screen).</summary>
    Task<string?> PlayFromConsole(Game game);
    /// <summary>The store forgot the game that is starting (it updated itself): asks it once more.</summary>
    void AskAgain(Game game);
    /// <summary>The game is on screen, or it isn't coming.</summary>
    void StartOver();
    /// <summary>The game closed: the launcher to the front, at once.</summary>
    void ComeHome();
    /// <summary>The launcher to the front, over a game that stays open.</summary>
    void TakeFront();
    /// <summary>Whether the launcher is right about being in front or not; <see cref="ConsoleView.WindowActive"/> is told when it
    /// wasn't.</summary>
    void CheckFront();
    /// <summary>A button of the controller is down.</summary>
    bool PadHeld { get; }
    /// <summary>The controller is a mouse for what this start shows (null: it is itself again).</summary>
    /// <param name="fromPad">The controller was used last, so the pointer comes to where it is needed.</param>
    void PointIn(GameStart? game, bool fromPad);
    /// <summary>The game is being played, though it wasn't started here.</summary>
    void PlayedNow(Game game);
    /// <summary>Something that went wrong, over the screen for a moment.</summary>
    void ShowMessage(string title, string text);
    /// <summary>Looks for games installed or removed meanwhile: how many are new, or null when some store could not be read.</summary>
    Task<int?> LookForGames();
    /// <summary>Everything the launcher changed on the PC (Turbo, notifications) goes back, before the PC restarts or shuts down.</summary>
    Task PutBack();
    /// <summary>The launcher's window.</summary>
    nint Window { get; }
    /// <summary>What is drawn in the window at a fraction of its size, while a game covers it, or at its own again. The
    /// window itself stays as it is.</summary>
    void DrawSmall(bool on);
    /// <summary>Turbo for games started from console mode (on when console mode opens).</summary>
    bool ConsoleTurbo { get; set; }
    void LeaveConsole();
    /// <summary>The direction pressed now is one that is being held down, not a new press.</summary>
    bool PadRepeats { get; }
    /// <summary>The version that is downloaded and waits for a restart; null when there is none.</summary>
    string? UpdateReady { get; }
    /// <summary>Looks for a newer version, and downloads it.</summary>
    /// <param name="downloading">Told how far that is, 0 to 100 (on any thread).</param>
    Task<Updater.State> CheckForUpdate(Action<int> downloading);
    /// <summary>Closes, updates, and comes back into console mode.</summary>
    void RestartToUpdate();
    /// <summary>What is held down on the controller now was a press already: no more come from it until it is let go.</summary>
    void HeldIsNoPress();
    /// <summary>A message or a dialog is over the page.</summary>
    bool MessageOpen { get; }
    /// <summary>Windows' "Animation effects": off means things snap and fade instead of moving.</summary>
    bool Animate { get; }
}

/// <summary>
/// Console mode: a full screen home for playing from the couch with a controller, inspired by game consoles
/// (an original design: Salad Launcher's own type, glass and colors).
/// - Home: the games you played last in a row, the focused one lifted under a white ring at the left while the
///   row slides past it; its art fills the screen, its colors wash the dark under it, and its logo, when you
///   last played and Play (in its own color) sit at the bottom left, how long you played it at the bottom right.
/// - Library: every game as covers, one launcher at a time or all, and search with an on screen keyboard.
/// - Top bar: Home and Library, Search, the quick menu and Turbo, then the controller's battery and the time.
/// - Quick menu (the Menu button): the music other apps play, volume and sound output, Turbo, FPS counter, HDR, settings,
///   launcher updates, back to the desktop, sleep, restart and shut down (those three and an update ask first).
/// Focus is the launcher's own: one white highlight, moved by the controller (Services/Gamepad.cs), the arrow
/// keys or the mouse, with a soft click for each move (Services/UiSound.cs). The parts live in
/// ConsoleView.Home.cs, ConsoleView.Library.cs, ConsoleView.Menu.cs (with ConsoleView.Now.cs, music from other apps, and
/// ConsoleView.Pc.cs, sound output, HDR and updates), ConsoleView.Pad.cs (pages over the page, and how the controller in use
/// names its buttons), ConsoleView.GamePage.cs and ConsoleView.Pictures.cs (a game's own page), ConsoleView.Achievements.cs,
/// ConsoleView.Starting.cs (from Play until the game is on screen), ConsoleView.Running.cs (home while a game runs),
/// ConsoleView.Light.cs (light over the cover under the highlight), ConsoleView.Intro.cs (the opening),
/// ConsoleView.Idle.cs (nobody is there) and ConsoleView.Message.cs (what went wrong).
/// </summary>
public sealed partial class ConsoleView : UserControl
{
    private readonly IConsoleHost _host;
    private readonly Compositor _c;

    /// <summary>Where the highlight is. Overlays (quick menu, the question, the keyboard) take the controller
    /// while they are open; under them, it is one of the page zones.</summary>
    private enum Zone { Bar, Shelf, Play, Filters, Grid, Keys, Menu, Ask }
    private Zone _zone = Zone.Shelf;
    private bool _library; // the Library page is showing (else Home)

    internal ConsoleView(IConsoleHost host)
    {
        _host = host;
        InitializeComponent();
        _c = ElementCompositionPreview.GetElementVisual(this).Compositor;
        SizeChanged += (_, _) => FitDesign();
        KeyDown += OnKeyDown;
        CharacterReceived += OnCharacterReceived;
        Stage.AddHandler(PointerMovedEvent, new PointerEventHandler((_, e) => PointerSeen(e)), true);
        Stage.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => { OnlyWoke(fromPad: false); ShowPointer(); }), true);
        Stage.AddHandler(PointerWheelChangedEvent, new PointerEventHandler((_, _) => { OnlyWoke(fromPad: false); ShowPointer(); }), true);
        BuildBar();
        BuildKeyboard();
        BuildMenu();
        AddCloseAction(); // the buttons after Play, in this order
        BuildAchievements();
        SetUpGamePage();
        _settingsMenu.Add(LookRow(), VersionRow()); // the last lines there, after Hidden games
        FollowMusicApps();
        PlayButton.Loaded += (_, _) => PlayButton.CenterPoint = new Vector3((float)PlayButton.ActualWidth / 2, 32, 0);
        ShelfRing.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(140) };
        PlayRing.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(140) };
        LibraryShade.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(220) };
        InfoLogo.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(180) };
        TurboMarkRing.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(140) };
        // Darker than the round buttons: some pictures have words or switches right under it.
        (HoursPill.Background, HoursPill.BorderBrush) = (new SolidColorBrush(Windows.UI.Color.FromArgb(0xD6, 0x14, 0x17, 0x1C)), GlassEdge);
        HoursPill.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(140) };
        ElementCompositionPreview.SetElementChildVisual(ShadeCorner, SoftShade(new(0.94f, -0.03f), new(0.42f, 0.34f),
            (0f, 0.62f), (0.3f, 0.56f), (0.5f, 0.42f), (0.7f, 0.2f), (0.86f, 0.06f), (1f, 0f)));
        ElementCompositionPreview.GetElementVisual(BackBlack).Opacity = 0;
    }

    private bool Animate => _host.Animate;

    // ---------- Showing and leaving ----------

    /// <summary>Console mode opens: the latest games, the highlight on the first, everything fresh.</summary>
    internal void Enter()
    {
        _entered++;
        if (Visibility == Visibility.Visible) LetGoOfGame(); // it was still on its way out
        Visibility = Visibility.Visible;
        _awake = false; // woken below, once the row is in
        _windowActive = true;
        FitDesign();
        _library = false;
        _searching = false;
        _query = "";
        CloseMenu(instant: true);
        CloseAsk(instant: true);
        CloseOverlays(instant: true);
        ShowPage(library: false, instant: true);
        var opening = TakeIntro(); // the first time: ConsoleView.Intro.cs
        (_openedAt, _rowUsed) = (Environment.TickCount64, false);
        BuildShelf(focus: 0, entering: !opening);
        _zone = Zone.Shelf;
        RefreshFocus();
        RefreshStatus();
        StartClock();
        _pointerNotes = 0;
        _padInUse = false;
        SetPointer(visible: true);
        Focus(FocusState.Programmatic);
        Wake();
        FindOpenGame();
        AchievementsSoon(1500);
        WarmLibrary();
        if (opening) { PlayIntro(); return; }

        // A soft arrival: the whole screen fades up out of a slightly larger picture, the row rising in after it.
        var stage = ElementCompositionPreview.GetElementVisual(Stage);
        var fade = _c.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1, EaseOut);
        fade.Duration = TimeSpan.FromMilliseconds(260);
        stage.StartAnimation("Opacity", fade);
        if (Animate)
        {
            Design.CenterPoint = new Vector3((float)Design.Width / 2, 540, 0);
            var settle = _c.CreateVector3KeyFrameAnimation();
            settle.InsertKeyFrame(0, new Vector3(1.025f, 1.025f, 1));
            settle.InsertKeyFrame(1, Vector3.One, EaseOut);
            settle.Duration = TimeSpan.FromMilliseconds(520);
            settle.Target = "Scale";
            Design.StartAnimation(settle);
        }
    }

    /// <summary>Back to the desktop: a quick fade, then out of the way (collapsed, so it costs nothing).</summary>
    internal async Task LeaveAsync()
    {
        var time = _entered;
        StopClock();
        CloseMessage(instant: true);
        _start?.Stop();
        _follow?.Stop();
        _latest?.PointNoMore();
        PointIn(null);
        Sleep(0.16);
        _padInUse = false;
        SetPointer(visible: true);
        var stage = ElementCompositionPreview.GetElementVisual(Stage);
        var fade = _c.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(1, 0, EaseOut);
        fade.Duration = TimeSpan.FromMilliseconds(160);
        stage.StartAnimation("Opacity", fade);
        await Task.Delay(170);
        if (time != _entered) return; // it was opened again meanwhile
        Visibility = Visibility.Collapsed;
        LetGoOfGame();
        LeavePictures();
    }

    private int _entered; // how often console mode was opened

    /// <summary>Nothing of a game that was starting or open stays on screen.</summary>
    private void LetGoOfGame()
    {
        PointIn(null);
        _start = _follow = null;
        _running = _pending = null;
        _closing = false;
        Curtain(false, 0);
        HideStart(instant: true);
    }

    private bool _windowActive = true;

    /// <summary>The window came back to the front (a game closed) or went behind one.</summary>
    internal void WindowActive(bool active)
    {
        _windowActive = active;
        if (_start is not null)
        {
            // The store's windows and the game take the front and give it back while the game starts: the loading screen
            // just carries on over them.
            if (active) Focus(FocusState.Programmatic); // for B
            return;
        }
        if (_follow is { } game && (game.Leaving || (game.Back && !active))) return; // BackHome or FollowOver carries on
        if (_resuming) return; // Resume sees to it
        if (active) Curtain(false, _follow is { Back: true } ? 420 : 240); // the game closed, or the user came here from it
        if (!active)
        {
            SetPointer(visible: true); // over other apps' windows it is theirs anyway; this keeps it safe
            Sleep(0.3);
            return;
        }
        SetPointer(visible: !_padInUse);
        Focus(FocusState.Programmatic);
        SeeMessage();
        RefreshStatus();
        // Back from a game: it is the most recent now, so the row starts with it.
        if (_shelfStale)
        {
            _shelfStale = false;
            BuildShelf(focus: 0, entering: false);
            if (_zone is Zone.Shelf or Zone.Play) RefreshFocus();
        }
        Wake();
        AchievementsSoon(800, 6000, 20000); // the store may still be writing down what was unlocked
    }

    /// <summary>A game is starting, or has just closed: the controller works whichever window has the front.</summary>
    internal bool Starting => _start is not null || _follow is { Back: true };

    /// <summary>A game is starting, or open.</summary>
    internal bool GameOn => _start is not null || _running is not null;

    /// <summary>The game that was started closed (maybe before it was ever on screen).</summary>
    internal void GameClosed() => _start?.GiveUp();

    /// <summary>The library changed under console mode (a scan finished, art arrived, a game was played).</summary>
    internal void GamesChanged()
    {
        if (Visibility != Visibility.Visible) return;
        if (_small) { _shelfStale = true; return; } // behind a game: once it is seen again
        // The highlight stays on its game, wherever that is in the row now (a scan makes new copies, so by id). A game
        // that is gone leaves it where it was. Just opened and not touched yet it stays on the first instead, which may be
        // another game once the stores have said what was played last.
        var index = _shelfIndex == 0 && !_rowUsed && Environment.TickCount64 - _openedAt < 4000 ? 0
            : FocusedShelfGame is { } focused ? ShelfGames().FindIndex(g => g.Id == focused.Id) : _shelfIndex;
        BuildShelf(focus: index < 0 ? _shelfIndex : index, entering: false);
        if (_library) FillLibrary(at: PickedId);
        RefreshFocus();
        AchievementsSoon(1500);
    }

    /// <summary>Some logos are drawn differently from now on (Services/LogoLook.cs): the one on screen with them.</summary>
    internal void LogosChanged()
    {
        if (Visibility == Visibility.Visible && !_small && FocusedShelfGame is { LogoPath: not null } game) InfoLogo.Source = game.Logo;
    }

    /// <summary>The design canvas is 1080 tall and as wide as the screen's shape, so the Viewbox fills the screen exactly.</summary>
    private void FitDesign()
    {
        if (ActualHeight <= 0) return;
        Design.Width = StartDesign.Width = Math.Max(1440, Math.Round(1080 * ActualWidth / ActualHeight));
        FitLibrary();
    }

    // ---------- Input ----------

    /// <summary>A controller press, or a key mapped to one. Overlays first, then the zone the highlight is in.</summary>
    internal void Handle(Pad pad, bool fromPad = true)
    {
        // Steam can turn a controller into keys for apps that aren't games: the same press then comes twice, once from each.
        var now = Environment.TickCount64;
        if (_lastPress.Pad == pad && _lastPress.FromPad != fromPad && now - _lastPress.At < 80) return;
        _lastPress = (pad, fromPad, now);
        if (pad == Pad.Home)
        {
            _padInUse = true;
            MessageTakes(pad);
            if (!_windowActive || !OnlyWoke(fromPad)) HomeButton();
            return;
        }
        if (_resuming) return;
        if (fromPad) PadUsed();
        if (OnlyWoke(fromPad)) return;
        if (MessageTakes(pad)) return;
        if (_start is not null)
        {
            if (pad == Pad.B) LeaveStart();
            return;
        }
        if (_follow is { Leaving: true }) return; // nothing to see yet
        if (_askOpen) { AskInput(pad); return; }
        if (_menuOpen) { MenuInput(pad); return; }
        if (pad == Pad.Menu && !_keysOpen) { OpenMenu(); return; } // on the keyboard, Menu is Done
        if (_keysOpen) { KeysInput(pad); return; }
        if (_overlays.Count > 0) { _overlays[^1].Input(pad); return; }

        switch (pad)
        {
            // In the library the bumpers step through the launchers; elsewhere they (and the triggers) switch pages.
            case Pad.LB or Pad.RB when _library && !_searching && _zone is Zone.Grid or Zone.Filters:
                StepFilter(pad == Pad.LB ? -1 : 1);
                return;
            case Pad.LB or Pad.LT: GoHome(); return;
            case Pad.RB or Pad.RT: GoLibrary(); return;
            case Pad.Y: OpenSearch(); return;
            case Pad.View: if (_library) GoHome(); else GoLibrary(); return;
        }

        switch (_zone)
        {
            case Zone.Bar: BarInput(pad); break;
            case Zone.Shelf: ShelfInput(pad); break;
            case Zone.Play: PlayInput(pad); break;
            case Zone.Filters: FiltersInput(pad); break;
            case Zone.Grid: GridInput(pad); break;
        }
    }

    private (Pad Pad, bool FromPad, long At) _lastPress;

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Controllers are read directly (Services/Gamepad.cs); if Windows also sends them as keys, ignore those.
        if (e.Key is >= VirtualKey.GamepadA and <= VirtualKey.GamepadRightThumbstickLeft) { e.Handled = true; return; }
        if (KeyOnlyWoke(e)) { e.Handled = true; return; }
        Pad? pad = e.Key switch
        {
            VirtualKey.Up => Pad.Up,
            VirtualKey.Down => Pad.Down,
            VirtualKey.Left => Pad.Left,
            VirtualKey.Right => Pad.Right,
            VirtualKey.Enter => Pad.A,
            VirtualKey.Space when !(_searching && (_keysOpen || _query.Length > 0)) => Pad.A,
            VirtualKey.Escape => Pad.B,
            VirtualKey.Back when !_searching => Pad.B,
            VirtualKey.PageUp => Pad.LB,
            VirtualKey.PageDown => Pad.RB,
            VirtualKey.Application or VirtualKey.F10 => Pad.Menu,
            // Tests drive the buttons only a controller has from the keyboard (F11 is the window's: in and out).
            VirtualKey.F1 when TestKeys => Pad.X,
            VirtualKey.F2 when TestKeys => Pad.Y,
            VirtualKey.F3 when TestKeys => Pad.View,
            VirtualKey.F4 when TestKeys => Pad.LT,
            VirtualKey.F6 when TestKeys => Pad.RT,
            _ => null,
        };
        if (e.Key == VirtualKey.Back && _searching && _start is null) { TypeKey("\b"); e.Handled = true; return; }
        if (pad is { } p)
        {
            _keyRepeats = e.KeyStatus.WasKeyDown;
            Handle(p, fromPad: TestKeys); // for tests, the keys stand in for the controller
            _keyRepeats = false;
            e.Handled = true;
        }
    }

    private bool _keyRepeats; // the key pressed now is being held down

    private static readonly bool TestKeys = Environment.GetEnvironmentVariable("GAMELAUNCHER_PADKEYS") == "1";

    /// <summary>Typing on a keyboard searches, like the desktop.</summary>
    private void OnCharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        e.Handled = true;
        if (_wakeKey || _start is not null || _askOpen || _menuOpen || _overlays.Count > 0 || char.IsControl(e.Character)) return;
        if (e.Character == ' ' && !(_searching && (_keysOpen || _query.Length > 0))) return; // Space pressed a thing
        if (!_searching) OpenSearch(showKeys: false);
        TypeKey(e.Character.ToString());
    }

    // ---------- The mouse pointer ----------
    // Hidden while the controller is in use, back as soon as the mouse is really moved (a nudge of the desk doesn't
    // count), clicked or scrolled. Windows keeps a show count for the thread, and other code sharing this thread's
    // input can move it (bringing the window to the front attaches it to another app's input for a moment, a game's
    // that hid its own pointer, say; and WinUI shows it again by itself when the mouse is nudged or what is under it
    // changes), so each change sets the count to exactly shown (0) or hidden (-1) instead of stepping it once and
    // hoping. But over WinUI's content the pointer belongs to WinUI's own input thread, not this one, so neither the
    // count nor SetCursor reaches it there. The console view's own cursor is set to a blank one too, for that thread
    // to draw, and while the controller is in use Windows is asked a few times a second whether a pointer shows (one
    // cheap call). If it does, it is hidden again, nudged by a pixel for WinUI to look again, and then moved to the
    // corner of the screen, which is what reliably gets it out of sight. (The check can't tell WinUI's copy of the
    // blank pointer from a visible one, so it goes to the corner even where the blank one would do.)

    [LibraryImport("user32.dll", EntryPoint = "ShowCursor")]
    private static partial int ShowCursorNative([MarshalAs(UnmanagedType.Bool)] bool show);

    [LibraryImport("user32.dll", EntryPoint = "SetCursor")]
    private static partial nint SetCursorNative(nint cursor);

    [LibraryImport("user32.dll", EntryPoint = "LoadCursorW")]
    private static partial nint LoadCursorNative(nint instance, nint name);

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo
    {
        public int Size, Flags;
        public nint Cursor;
        public int X, Y;
    }

    [LibraryImport("user32.dll", EntryPoint = "GetCursorInfo")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorInfoNative(ref CursorInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint
    {
        public int X, Y;
    }

    [LibraryImport("user32.dll", EntryPoint = "WindowFromPoint")]
    private static partial nint WindowFromPointNative(ScreenPoint point);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")]
    private static partial uint WindowThreadNative(nint window, out uint process);

    [LibraryImport("kernel32.dll", EntryPoint = "GetCurrentThreadId")]
    private static partial uint CurrentThreadNative();

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")]
    private static unsafe partial int ClassNameNative(nint window, char* name, int max);

    [LibraryImport("user32.dll", EntryPoint = "CreateCursor")]
    private static unsafe partial nint CreateCursorNative(nint instance, int hotX, int hotY, int width, int height, byte* and, byte* xor);

    [LibraryImport("user32.dll", EntryPoint = "DestroyCursor")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyCursorNative(nint cursor);

    [LibraryImport("user32.dll", EntryPoint = "SetCursorPos")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetCursorPosNative(int x, int y);

    [LibraryImport("user32.dll", EntryPoint = "MonitorFromPoint")]
    private static partial nint MonitorFromPointNative(ScreenPoint point, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public int Left, Top, Right, Bottom;
        public int WorkLeft, WorkTop, WorkRight, WorkBottom;
        public uint Flags;
    }

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MonitorInfoNative(nint monitor, ref MonitorInfo info);

    private static Microsoft.UI.Input.InputCursor? _blankCursor, _arrowCursor;
    private static bool _blankTried;

    /// <summary>
    /// A pointer with nothing in it, for WinUI's input thread to draw: Windows makes an empty 32 by 32 cursor (every
    /// pixel left as it is) and WinUI copies it into one of its own (IInputCursorStaticsInterop.CreateFromHCursor,
    /// in the Windows App SDK's Microsoft.UI.Input.InputCursor.Interop.h). Made once; null if that fails.
    /// </summary>
    private static unsafe Microsoft.UI.Input.InputCursor? BlankCursor()
    {
        if (_blankTried) return _blankCursor;
        _blankTried = true;
        var and = stackalloc byte[128];
        var xor = stackalloc byte[128];
        new Span<byte>(and, 128).Fill(0xFF); // keep the screen
        new Span<byte>(xor, 128).Clear(); // and change nothing
        var handle = CreateCursorNative(0, 0, 0, 32, 32, and, xor);
        if (handle == 0) return null;
        nint interop = 0, made = 0;
        try
        {
            var factory = WinRT.ActivationFactory.Get("Microsoft.UI.Input.InputCursor");
            var iid = new Guid("ac6f5065-90c4-46ce-beb7-05e138e54117");
            if (Marshal.QueryInterface(factory.ThisPtr, in iid, out interop) < 0) return null;
            // IInspectable's six methods first, then CreateFromHCursor.
            var create = (delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)(*(void***)interop)[6];
            if (create(interop, handle, &made) < 0 || made == 0) return null;
            _blankCursor = Microsoft.UI.Input.InputCursor.FromAbi(made);
        }
        catch (Exception e) when (e is COMException or InvalidCastException or TypeLoadException)
        {
            App.Note($"console: blank pointer not made ({e.GetType().Name} {e.HResult:x8})");
        }
        finally
        {
            if (made != 0) Marshal.Release(made);
            if (interop != 0) Marshal.Release(interop);
            DestroyCursorNative(handle); // WinUI keeps its own copy
        }
        return _blankCursor;
    }

    private static Microsoft.UI.Input.InputCursor ArrowCursor() =>
        _arrowCursor ??= Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.Arrow);

    private const int MoveToShow = 12; // how far the mouse has to move to bring the pointer back

    private bool _cursorHidden, _padInUse;
    private int _pointerNotes; // lines written this time in console mode about the pointer showing by itself
    private Windows.Foundation.Point? _hiddenAt; // where the mouse was once the pointer hid (its first move after)
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _pointerWatch;
    private int _hideMisses; // checks in a row that found the pointer showing though it was hidden again
    private bool _parked; // moved to the screen's corner as the last resort, until the mouse is used

    /// <summary>The controller was used (or opened console mode): the pointer would only be in the way.</summary>
    internal void PadUsed()
    {
        _padInUse = true;
        SetPointer(visible: false); // every press: a nudge of the mouse may have brought it back without a word
        if (PointerShowing(out var info))
            NotePointer($"console: pointer still showing right after hiding it (WinUI may take a moment), over {Over(info)}");
    }

    /// <summary>The controller was used last, not the mouse.</summary>
    internal bool PadInUse => _padInUse;

    private void ShowPointer()
    {
        if (_points is not null) return; // that may be the controller's: PadMouse knows
        _padInUse = false;
        if (_idle) OnlyWoke(fromPad: false); // the mouse was really moved
        if (_cursorHidden) SetPointer(visible: true);
    }

    private void SetPointer(bool visible)
    {
        var was = _cursorHidden;
        _cursorHidden = !visible;
        _hiddenAt = null;
        _hideMisses = 0;
        _parked = false;
        var before = SetCount(visible);
        // A count that something else moved means the pointer showed or hid by itself: worth a line, a few at most.
        var moved = before != (was ? -1 : 0);
        if (TestKeys || moved)
            NotePointer($"console: pointer {(visible ? "shown" : "hidden")}, count was {before}{(moved ? " (moved by something else)" : "")}");
        if (visible) _pointerWatch?.Stop();
        else if (_padInUse || _idle) WatchPointer(); // also when the window comes back to the front with the controller in use
    }

    /// <summary>Sets this thread's show count to exactly shown (0) or hidden (-1), and the image to match at once
    /// (not only when the mouse next moves): gone, or the arrow (console mode has no other). The count it was.</summary>
    private int SetCount(bool visible)
    {
        var goal = visible ? 0 : -1;
        var count = ShowCursorNative(visible);
        var before = count + (visible ? -1 : 1);
        for (var i = 0; i < 1000 && count != goal; i++) count = ShowCursorNative(count < goal);
        if (_windowActive) SetCursorNative(visible ? LoadCursorNative(0, 32512 /* IDC_ARROW */) : 0);
        // The one WinUI's input thread draws over the content (the count above doesn't reach that thread).
        ProtectedCursor = visible ? ArrowCursor() : BlankCursor() ?? ArrowCursor();
        return before;
    }

    private void WatchPointer()
    {
        if (_pointerWatch is null)
        {
            _pointerWatch = DispatcherQueue.CreateTimer();
            _pointerWatch.Interval = TimeSpan.FromMilliseconds(250);
            _pointerWatch.Tick += (_, _) => CheckPointer();
        }
        if (!_pointerWatch.IsRunning) _pointerWatch.Start();
    }

    /// <summary>While the controller is in use: if the pointer shows anyway, it is hidden again, and the first few
    /// times say what was under it, so a pointer that keeps coming back can be traced.</summary>
    private void CheckPointer()
    {
        if (!_cursorHidden || !(_padInUse || _idle) || (!_windowActive && _start is null) || Visibility != Visibility.Visible)
        {
            _pointerWatch?.Stop();
            return;
        }
        if (_parked || !PointerShowing(out var info))
        {
            _hideMisses = 0;
            return;
        }
        var before = SetCount(visible: false); // _hiddenAt stays: a mouse that is really moving still counts from there
        var still = PointerShowing(out _);
        NotePointer($"console: pointer showed again by itself, count was {before}, over {Over(info)}, hidden again{(still ? " failed" : "")}");
        // WinUI may only take up a new cursor once the mouse moves: a one pixel move and back makes it look again
        // (far below what counts as using the mouse). Still there after that: out of sight in the corner of the
        // screen it is on, until the mouse moves (its first move after is the jump, which only sets where moving
        // is counted from).
        if (++_hideMisses == 1)
        {
            SetCursorPosNative(info.X + 1, info.Y);
            SetCursorPosNative(info.X, info.Y);
            return;
        }
        var monitor = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!MonitorInfoNative(MonitorFromPointNative(new ScreenPoint { X = info.X, Y = info.Y }, 2 /* nearest */), ref monitor)) return;
        _hiddenAt = null;
        _parked = SetCursorPosNative(monitor.Right - 1, monitor.Bottom - 1);
        NotePointer($"console: pointer moved to the corner, since it kept showing");
    }

    /// <summary>Whether Windows draws the pointer now: shown, with an image (not hidden for touch or pen input).</summary>
    private static bool PointerShowing(out CursorInfo info)
    {
        info = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
        return GetCursorInfoNative(ref info) && (info.Flags & 1 /* CURSOR_SHOWING */) != 0 && info.Cursor != 0;
    }

    /// <summary>Which window the pointer is over, for the log: this window, or another app's (its kind).</summary>
    private static unsafe string Over(CursorInfo info)
    {
        var window = WindowFromPointNative(new ScreenPoint { X = info.X, Y = info.Y });
        if (window == 0) return "no window";
        var thread = WindowThreadNative(window, out var process);
        var name = stackalloc char[128];
        var length = ClassNameNative(window, name, 128);
        var kind = new string(name, 0, Math.Max(length, 0));
        if (thread == CurrentThreadNative()) return $"this window ({kind})";
        var app = "";
        try { app = System.Diagnostics.Process.GetProcessById((int)process).ProcessName; } catch (ArgumentException) { } catch (InvalidOperationException) { }
        return $"another app's window ({app} {kind})";
    }

    private void NotePointer(string line)
    {
        if (TestKeys || _pointerNotes++ < 8) App.Note(line);
    }

    private void PointerSeen(PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(null).Position;
        if (_cursorHidden && _hiddenAt is null) _mouseAt = p; // just hidden, or moved to the corner from here: not by a hand
        MouseMoved(p);
        if (!_cursorHidden) return;
        if (_hiddenAt is not { } from) { _hiddenAt = p; return; }
        if (Math.Abs(p.X - from.X) + Math.Abs(p.Y - from.Y) > MoveToShow) ShowPointer();
    }

    // ---------- Pages ----------

    private void GoHome()
    {
        if (!_library) { if (_zone != Zone.Shelf) { _zone = Zone.Shelf; RefreshFocus(); UiSound.Play(UiSound.Kind.Move); } return; }
        CloseKeys();
        _searching = false;
        _query = "";
        if (FocusedShelfGame is null) MoveShelfTo(0, instant: true); // it was the row's last tile that led there: home is a game
        ShowPage(library: false);
        _zone = Zone.Shelf;
        RefreshFocus();
        UiSound.Play(UiSound.Kind.Back);
    }

    private void GoLibrary()
    {
        if (_library) return;
        ShowPage(library: true);
        FillLibrary(at: _libraryPlace); // where you were the last time
        _zone = _libraryGames.Count > 0 ? Zone.Grid : Zone.Filters;
        if (_zone == Zone.Grid) SelectGrid(_gridIndex, instant: true);
        RefreshFocus();
        UiSound.Play(UiSound.Kind.Accept);
    }

    private int _pageTurns;

    /// <summary>Home or the library: the new one comes up into place as it fades in over the old one.</summary>
    /// <param name="instant">Nobody sees it.</param>
    private async void ShowPage(bool library, bool instant = false)
    {
        var turn = ++_pageTurns;
        var (coming, going) = library ? (LibraryPage, HomePage) : (HomePage, LibraryPage);
        instant |= library == _library;
        _library = library;
        LibraryShade.Opacity = Dimmed;
        RefreshTabs();
        RefreshSlideshow();
        PickMusicSoon();

        (coming.OpacityTransition, coming.TranslationTransition) = (null, null);
        coming.Visibility = Visibility.Visible;
        (coming.IsHitTestVisible, going.IsHitTestVisible) = (true, false);
        if (!instant)
        {
            (coming.Opacity, coming.Translation) = (0, new Vector3(0, Animate ? 24 : 0, 0));
            coming.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(180) };
            coming.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(220) };
        }
        (coming.Opacity, coming.Translation) = (1, Vector3.Zero);
        if (!instant)
        {
            going.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) };
            going.Opacity = 0;
            await Task.Delay(130);
            if (turn != _pageTurns) return;
        }
        going.Visibility = Visibility.Collapsed;
        going.OpacityTransition = null;
        going.Opacity = 1;
    }

    /// <summary>Puts the white highlight where <see cref="_zone"/> says, and takes it off everything else.</summary>
    private void RefreshFocus()
    {
        ShelfRing.Opacity = _zone == Zone.Shelf && !_library ? 1 : 0;
        RefreshPlayRow();
        RefreshBar();
        RefreshFilters();
        if (_zone != Zone.Grid && LibraryGrid.SelectedIndex >= 0)
        {
            _gridIndex = LibraryGrid.SelectedIndex;
            _settingGrid = true;
            LibraryGrid.SelectedIndex = -1;
            _settingGrid = false;
        }
        else if (_zone == Zone.Grid) SelectGrid(_gridIndex);
        ShowPickedName();
        FollowLight();
    }

    // ---------- Top bar ----------

    private enum BarItem { Home, Library, Search, Menu, Turbo }
    private static readonly BarItem[] BarOrder = [BarItem.Home, BarItem.Library, BarItem.Search, BarItem.Menu, BarItem.Turbo];
    private readonly Dictionary<BarItem, Border> _barParts = [];
    private int _barIndex;

    private void BuildBar()
    {
        foreach (var (item, text) in new[] { (BarItem.Home, "Home"), (BarItem.Library, "Library") })
        {
            var label = new TextBlock
            {
                Text = text, FontSize = 25, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                FontStretch = Windows.UI.Text.FontStretch.SemiCondensed, TextLineBounds = TextLineBounds.Tight,
                VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false,
            };
            var tab = new Border { Child = label, Padding = new Thickness(22, 0, 22, 0), Height = 52, CornerRadius = new CornerRadius(26) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tab, text);
            Clickable(tab, () => { _zone = Zone.Bar; _barIndex = Array.IndexOf(BarOrder, item); ActivateBar(); });
            Tabs.Children.Add(tab);
            _barParts[item] = tab;
        }
        foreach (var (item, glyph, name) in new[] { (BarItem.Search, "", "Search"), (BarItem.Menu, "", "Quick menu") })
        {
            var button = new Border
            {
                Width = 52, Height = 52, CornerRadius = new CornerRadius(26), BorderThickness = new Thickness(1), BorderBrush = GlassEdge,
                Child = new FontIcon { Glyph = glyph, FontSize = 21, IsTextScaleFactorEnabled = false },
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
            Clickable(button, () => { _barIndex = Array.IndexOf(BarOrder, item); ActivateBar(); });
            BarButtons.Children.Add(button);
            _barParts[item] = button;
        }
        TurboMark.Background = Clear; // a click anywhere on it
        Clickable(TurboMark, () => { _barIndex = Array.IndexOf(BarOrder, BarItem.Turbo); ActivateBar(); });
        RefreshBar();
    }

    private void RefreshTabs() => RefreshBar();

    private void RefreshBar()
    {
        foreach (var (item, part) in _barParts)
        {
            var focused = _zone == Zone.Bar && BarOrder[_barIndex] == item;
            var current = (item == BarItem.Home && !_library) || (item == BarItem.Library && _library);
            var tab = item is BarItem.Home or BarItem.Library;
            part.Background = focused ? White : tab ? Clear : DarkGlass;
            var ink = focused ? Ink : White;
            if (part.Child is TextBlock t) { t.Foreground = ink; t.Opacity = focused || current ? 1 : 0.55; }
            if (part.Child is FontIcon f) f.Foreground = ink;
            if (item == BarItem.Menu) RefreshUpdateDot(focused);
        }
        TurboMarkRing.Opacity = _zone == Zone.Bar && BarOrder[_barIndex] == BarItem.Turbo ? 1 : 0;
    }

    private void BarInput(Pad pad)
    {
        switch (pad)
        {
            case Pad.Left: MoveBar(-1); break;
            case Pad.Right: MoveBar(1); break;
            case Pad.B when _searching: CloseSearch(); break;
            case Pad.Down when _searching && _libraryGames.Count == 0: OpenKeys(); break; // nothing found: type again
            case Pad.Down or Pad.B:
                _zone = !_library ? Zone.Shelf : _libraryGames.Count > 0 ? Zone.Grid : Zone.Filters;
                RefreshFocus();
                UiSound.Play(pad == Pad.B ? UiSound.Kind.Back : UiSound.Kind.Move);
                break;
            case Pad.A: ActivateBar(); break;
        }
    }

    private void MoveBar(int step)
    {
        var next = _barIndex + step;
        if (next < 0 || next >= BarOrder.Length) { UiSound.Play(UiSound.Kind.Bump); return; }
        _barIndex = next;
        RefreshBar();
        UiSound.Play(UiSound.Kind.Move);
    }

    private void ActivateBar()
    {
        switch (BarOrder[_barIndex])
        {
            case BarItem.Home: GoHome(); _zone = Zone.Bar; RefreshFocus(); break;
            case BarItem.Library: GoLibrary(); _zone = Zone.Bar; RefreshFocus(); break;
            case BarItem.Search: OpenSearch(); break;
            case BarItem.Menu: OpenMenu(); break;
            case BarItem.Turbo:
                FlipTurbo();
                Pulse(TurboMark);
                UiSound.Play(UiSound.Kind.Toggle);
                break;
        }
    }

    /// <summary>Turbo for the games started from here.</summary>
    private void FlipTurbo()
    {
        _host.ConsoleTurbo = !_host.ConsoleTurbo;
        RefreshStatus();
        RefreshGamePage(); // "Default (on)"
    }

    // ---------- Status: Turbo, the controller, the clock ----------

    private DispatcherTimer? _clock;
    private int? _shownBattery = -1;
    private bool _shownPad;

    /// <summary>The controller came or went (from the window's reader), with its battery if it has one.</summary>
    internal void PadStatus(bool connected, int? battery)
    {
        if (connected == _shownPad && battery == _shownBattery) return;
        (_shownPad, _shownBattery) = (connected, battery);
        PadMark.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        PadBattery.Visibility = battery is null ? Visibility.Collapsed : Visibility.Visible;
        // Fluent battery glyphs: empty, a quarter, a half and full (Windows' own battery icons)
        PadBattery.Glyph = battery switch { 0 => "", 1 => "", 2 => "", _ => "" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PadMark,
            battery switch { null => "Controller connected", 0 => "Controller battery empty", 1 => "Controller battery low", 2 => "Controller battery half", _ => "Controller battery full" });
    }

    private void RefreshStatus()
    {
        var on = _host.ConsoleTurbo;
        TurboMarkTrack.Background = on ? TurboGreen : DarkGlass;
        TurboMarkTrack.BorderBrush = on ? Clear : GlassEdge;
        TurboMarkKnob.Background = on ? KnobOn : KnobOff;
        TurboMarkGlyph.Foreground = on ? TurboInk : White;
        TurboMarkKnob.Margin = new Thickness(on ? 27 : 3, 0, 0, 0);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(TurboMark, on ? "Turbo on" : "Turbo off");
    }

    private void StartClock()
    {
        Tick();
        _clock ??= new DispatcherTimer();
        _clock.Tick -= ClockTick;
        _clock.Tick += ClockTick;
        // On the minute, then every minute.
        _clock.Interval = TimeSpan.FromSeconds(60 - DateTime.Now.Second + 0.05);
        _clock.Start();
    }

    private void ClockTick(object? sender, object e)
    {
        Tick();
        _clock!.Interval = TimeSpan.FromSeconds(60 - DateTime.Now.Second + 0.05);
    }

    private void StopClock() => _clock?.Stop();

    private void Tick()
    {
        var now = DateTime.Now;
        Clock.Text = TimeText(now);
        MenuClock.Text = Clock.Text;
        MenuDate.Text = now.ToString("dddd d MMMM", System.Globalization.CultureInfo.CurrentCulture);
        ShowIdleTime(now);
    }

    /// <summary>The time the way Windows shows it here, without the dots some languages put in am and pm.</summary>
    private static string TimeText(DateTime t) =>
        t.ToString(System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern, System.Globalization.CultureInfo.CurrentCulture)
         .Replace(".", "");

    // ---------- Shared bits ----------

    private static readonly SolidColorBrush White = new(Microsoft.UI.Colors.White);
    private static readonly SolidColorBrush Ink = new(Windows.UI.Color.FromArgb(0xFF, 0x10, 0x12, 0x16));
    private static readonly SolidColorBrush Glass = new(Windows.UI.Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush GlassHover = new(Windows.UI.Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
    /// <summary>For what lies on the picture itself, with nothing dark under it: seen on a white sky as well as at night.</summary>
    private static readonly SolidColorBrush DarkGlass = new(Windows.UI.Color.FromArgb(0x8C, 0x14, 0x17, 0x1C)), DarkGlassHover = new(Windows.UI.Color.FromArgb(0xB3, 0x2A, 0x2E, 0x36));
    private static readonly SolidColorBrush GlassEdge = new(Windows.UI.Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush Clear = new(Microsoft.UI.Colors.Transparent);
    private static readonly SolidColorBrush KnobOff = new(Windows.UI.Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush KnobOn = new(Windows.UI.Color.FromArgb(0xFF, 0xF4, 0xF6, 0xF8));
    private static readonly SolidColorBrush TurboInk = new(Windows.UI.Color.FromArgb(0xFF, 0x0C, 0x1A, 0x11));
    private static readonly LinearGradientBrush TurboGreen = new()
    {
        StartPoint = new(0, 0), EndPoint = new(0, 1),
        GradientStops =
        {
            new GradientStop { Offset = 0, Color = Windows.UI.Color.FromArgb(0xFF, 0x2C, 0xC2, 0x69) },
            new GradientStop { Offset = 1, Color = Windows.UI.Color.FromArgb(0xFF, 0x1E, 0x9F, 0x55) },
        },
    };

    private CompositionEasingFunction? _easeOut;
    /// <summary>A strong ease out: quick to answer, gentle to land.</summary>
    private CompositionEasingFunction EaseOut => _easeOut ??= _c.CreateCubicBezierEasingFunction(new(0.23f, 1f), new(0.32f, 1f));

    /// <summary>Mouse and touch: a press on the part does what A would there. The mouse moves the highlight
    /// to it, so both stay in step.</summary>
    private void Clickable(FrameworkElement part, Action act)
    {
        part.Tapped += (_, e) =>
        {
            e.Handled = true;
            act();
            Focus(FocusState.Programmatic);
        };
        part.PointerEntered += (_, _) => Swap(from: (Glass, DarkGlass), to: (GlassHover, DarkGlassHover));
        part.PointerExited += (_, _) => Swap(from: (GlassHover, DarkGlassHover), to: (Glass, DarkGlass));

        void Swap((Brush, Brush) from, (Brush, Brush) to)
        {
            if (part is not Border { Background: { } now } border) return;
            if (ReferenceEquals(now, from.Item1)) border.Background = to.Item1;
            else if (ReferenceEquals(now, from.Item2)) border.Background = to.Item2;
        }
    }

    /// <summary>A soft pool of dark, for text on a picture. All of it in shares of the screen.</summary>
    private SpriteVisual SoftShade(Vector2 center, Vector2 radius, params (float At, float Alpha)[] stops)
    {
        var brush = _c.CreateRadialGradientBrush();
        brush.MappingMode = CompositionMappingMode.Relative;
        (brush.EllipseCenter, brush.EllipseRadius) = (center, radius);
        foreach (var (at, alpha) in stops)
            brush.ColorStops.Add(_c.CreateColorGradientStop(at, Windows.UI.Color.FromArgb((byte)(255 * alpha), 0, 0, 0)));
        var sprite = _c.CreateSpriteVisual();
        sprite.RelativeSizeAdjustment = Vector2.One;
        sprite.Brush = brush;
        return sprite;
    }

    /// <summary>A quick squeeze and release, the controller's version of pressing a button.</summary>
    private void Pulse(UIElement element)
    {
        if (!Animate) return;
        var press = _c.CreateVector3KeyFrameAnimation();
        press.InsertKeyFrame(0.35f, new Vector3(0.95f, 0.95f, 1), EaseOut);
        press.InsertKeyFrame(1, Vector3.One, EaseOut);
        press.Duration = TimeSpan.FromMilliseconds(220);
        press.Target = "Scale";
        element.StartAnimation(press);
    }
}
