using System.Numerics;
using GameLauncher.Models;
using GameLauncher.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media.Imaging;

namespace GameLauncher;

/// <summary>
/// Starting a game, like a console does it: the row and the bar clear away, the game's picture and logo stay with a
/// small ring under them, and the game comes up out of black. In between nothing else is seen, not the store's windows
/// and not the game's first empty ones: Services/GameStart.cs keeps the launcher's window in front until the game has
/// drawn, and steps aside when something needs an answer.
/// When the game closes, the way back is the same: the launcher is already there, black, right behind it, and the home
/// screen fades up out of that.
/// The game is started at the same moment as ever; the screen only covers the wait. One game at a time: until it is
/// there, the controller does nothing but B, which goes back.
/// </summary>
public sealed partial class ConsoleView
{
    private const int StillStartingAfter = 20; // seconds: long enough that most games never show it

    private GameStart? _start;
    private GameStart? _follow; // the game that is on screen now, until it closed and we are back
    private bool _curtain;
    private Game? _startGame;
    private Kind _startKind;
    private float _startBars;
    private int _startTicket;

    /// <summary>Starts a game: the button gives, a small chime, the music bows out under it, and the loading screen.</summary>
    private async void Play(Game game, UIElement? pressed = null)
    {
        if (_start is not null || _resuming || _closing) return; // one is starting
        Pulse(pressed ?? PlayButton);
        if (IsRunning(game)) { Resume(); return; }
        if (_running is { } running) { AskToClose(running, then: game); return; }
        UiSound.Play(UiSound.Kind.Launch);
        Sleep(0.9);
        _shelfStale = true;
        var start = ShowStart(game);
        if (await _host.PlayFromConsole(game) is not null) start.Stop(); // the message over the screen says why
    }

    /// <summary>Follows this game, from Play or once it is there already (<see cref="GameStart.Attach"/>).</summary>
    private GameStart MakeStart(Game game)
    {
        GameStart? start = null;
        void OnScreen(Action act) => DispatcherQueue.TryEnqueue(() => { if (_start is not null && _start == start) act(); });
        void After(Action act) => DispatcherQueue.TryEnqueue(() => { if (_follow is not null && _follow == start) act(); });
        return start = new GameStart(_host.Window, game.Name, Turbo.GameFolder(game),
            black: () => OnScreen(() => FadeTo(StartBlack, 1, 200)),
            aside: aside => OnScreen(() => ShowStartRing(!aside)),
            over: end => OnScreen(() => StartOver(end)),
            again: () => OnScreen(() => _host.AskAgain(game)),
            behind: on => After(() =>
            {
                if (on) SetRunning(game); // also when it was gone, and only made a new window
                if (!on && _resuming) return; // on its way there
                Curtain(on, on ? 0 : 240);
            }),
            home: () => After(BackHome),
            done: () => After(FollowOver));
    }

    private GameStart ShowStart(Game game)
    {
        _follow?.Stop(replaced: true);
        _follow = null;
        Curtain(false, 0);
        var start = _start = MakeStart(game);
        _startGame = game;
        var ticket = ++_startTicket;

        var logo = game.LogoPath is not null ? game.Logo : null;
        StartLogo.Source = logo;
        StartLogo.Visibility = logo is null ? Visibility.Collapsed : Visibility.Visible;
        StartTitle.Text = game.CoverTitle;
        StartTitle.Visibility = logo is null ? Visibility.Visible : Visibility.Collapsed;
        StartNote.Text = "";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(StartRing, $"Starting {game.Name}");

        // From the home screen the game's picture and logo are already there: the same ones carry on, and everything
        // around them goes.
        var mark = MarkOnScreen(game);
        var here = mark is not null;
        ShowStartArt(game, here);
        ShowStartWash(game);
        ElementCompositionPreview.GetElementVisual(StartBlack).Opacity = 0;
        StartLayer.Visibility = Visibility.Visible;
        FadeTo(StartLayer, 1, 280, from: 0);
        ShowStartRing(true);
        if (Animate)
        {
            // The logo settles down to where the buttons were; from the library it rises in instead.
            var rest = 1080 - StartMark.Margin.Bottom - StartMark.Height;
            var from = mark is not null ? (float)(mark.TransformToVisual(Design).TransformPoint(default).Y - rest) : 28;
            var glide = _c.CreateVector3KeyFrameAnimation();
            glide.InsertKeyFrame(0, new Vector3(0, from, 0));
            glide.InsertKeyFrame(1, Vector3.Zero, _c.CreateCubicBezierEasingFunction(new(0.4f, 0f), new(0.1f, 1f)));
            glide.Duration = TimeSpan.FromMilliseconds(760);
            glide.Target = "Translation";
            StartMark.StartAnimation(glide);
            // And the picture comes a touch closer, once: a picture that kept moving would cost the game that is
            // loading some of the graphics card.
            StartFrame.CenterPoint = new Vector3((float)ArtLayer.ActualWidth / 2, (float)ArtLayer.ActualHeight / 2, 0);
            var closer = _c.CreateVector3KeyFrameAnimation();
            closer.InsertKeyFrame(0, Vector3.One);
            closer.InsertKeyFrame(1, new Vector3(1.035f, 1.035f, 1), _c.CreateCubicBezierEasingFunction(new(0.45f, 0f), new(0.1f, 1f)));
            closer.Duration = TimeSpan.FromMilliseconds(2200);
            closer.Target = "Scale";
            StartFrame.StartAnimation(closer);
        }
        SetPointer(visible: false); // back as soon as the mouse is really moved
        start.Begin();
        SayStillStarting(ticket);
        return start;
    }

    private async void SayStillStarting(int ticket)
    {
        await Task.Delay(TimeSpan.FromSeconds(StillStartingAfter));
        if (ticket != _startTicket || _start is null) return;
        StartNote.Text = "Still starting";
        FadeTo(StartNote, 0.88f, 300, from: 0);
    }

    /// <summary>B: back to the row. The game may still come up by itself.</summary>
    private void LeaveStart()
    {
        if (_start is null) return;
        UiSound.Play(UiSound.Kind.Back);
        _start.Stop();
    }

    /// <summary>The game is on screen with the launcher right behind it, or it isn't coming.</summary>
    private void StartOver(GameStart.End end)
    {
        _follow = _start;
        _start = null;
        if (_follow is { HasWindow: true }) SetRunning(_startGame);
        _host.StartOver();
        // Behind the game nobody sees it go.
        HideStart(instant: end == GameStart.End.Playing);
        WindowActive(_windowActive);
    }

    /// <summary>Black over everything while the game is in front of it, so what shows the moment the game closes is black.</summary>
    private void Curtain(bool on, int ms)
    {
        if (on == _curtain) return;
        _curtain = on;
        if (ms > 0) FadeTo(BackBlack, on ? 1 : 0, ms);
        else
        {
            var visual = ElementCompositionPreview.GetElementVisual(BackBlack);
            visual.StopAnimation("Opacity");
            visual.Opacity = on ? 1 : 0;
        }
    }

    /// <summary>The game closed: to the front, and the home screen comes up out of the black.</summary>
    private void BackHome()
    {
        SetRunning(null);
        _host.ComeHome();
        if (_windowActive) WindowActive(true); // it was given the front before the game was really gone
        Curtain(false, 420);
    }

    /// <summary>The game is closed and the screen is ours, or somebody else's: what was held back until now.</summary>
    private void FollowOver()
    {
        _follow = null;
        SetRunning(null);
        _host.StartOver();
        if (!_windowActive) WindowActive(false);
        Curtain(false, 240);
    }

    private async void HideStart(bool instant)
    {
        var ticket = ++_startTicket;
        if (!instant && StartLayer.Visibility == Visibility.Visible)
        {
            FadeTo(StartLayer, 0, 260);
            await Task.Delay(280);
            if (ticket != _startTicket) return; // the next one is starting
        }
        StartLayer.Visibility = Visibility.Collapsed;
        StartRing.IsActive = false;
        StartArt.Source = null;
        StartLogo.Source = null;
        ElementCompositionPreview.SetElementChildVisual(StartWash, null);
        _startGame = null;
    }

    private void ShowStartRing(bool on)
    {
        StartRing.IsActive = on;
        FadeTo(StartRow, on ? 1 : 0, 400);
    }

    private void ShowStartArt(Game game, bool here)
    {
        BitmapImage? picture = null;
        (_startKind, _startBars) = (Kind.Banner, 0);
        if (here && _artFront is { Source: BitmapImage { PixelWidth: > 0 } shown } front)
            (picture, _startKind, _startBars) = (shown, KindOf(front), ReferenceEquals(front, ArtA) ? _barsA : _barsB);
        else if (ArtLibrary.KnownScenes(game.Id) is { Scenes: { Count: > 0 } scenes })
            (picture, _startKind, _startBars) = (NewBitmap(scenes[0].File, 1 / (1 - 2 * scenes[0].Bars)), Kind.Scene, scenes[0].Bars);
        else if (game.HeroPath is { } hero) picture = ArtBitmap(hero);

        var ready = picture is { PixelWidth: > 0 };
        StartFrame.OpacityTransition = null;
        StartFrame.Opacity = ready ? 1 : 0;
        StartFrame.OpacityTransition = new ScalarTransition { Duration = QuickFade };
        StartArt.Source = picture;
        if (ready) FitStart();
    }

    private void FitStart()
    {
        var full = FitPicture(StartArt, StartFrame, _startKind == Kind.Scene, _startBars) >= ArtLayer.ActualHeight;
        StartUnder.Opacity = full ? FullShade : 0.6; // the same as on the home screen
        StartWash.Opacity = full ? FullWash : 1;
    }

    private void StartArt_ImageOpened(object sender, RoutedEventArgs e)
    {
        FitStart();
        StartFrame.Opacity = 1;
    }

    private void StartLogo_ImageFailed(object sender, ExceptionRoutedEventArgs e)
    {
        StartLogo.Visibility = Visibility.Collapsed;
        StartTitle.Visibility = Visibility.Visible;
    }

    /// <summary>The game's colors in the shade, as on the home screen.</summary>
    private async void ShowStartWash(Game game)
    {
        var source = game.CoverPath ?? game.HeroPath;
        var colors = source is null ? TilePalette.Colors(game.Id) : await Palette.ForAsync(source);
        if (_startGame != game) return;
        ElementCompositionPreview.SetElementChildVisual(StartWash, colors is null ? null : MakeWash(colors));
    }

    private void FadeTo(UIElement element, float to, int ms, float? from = null)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var fade = _c.CreateScalarKeyFrameAnimation();
        if (from is { } f) fade.InsertKeyFrame(0, f);
        fade.InsertKeyFrame(1, to, EaseOut);
        fade.Duration = TimeSpan.FromMilliseconds(ms);
        visual.StartAnimation("Opacity", fade);
    }
}
