using GameLauncher.Models;
using GameLauncher.Services;
using Microsoft.UI.Xaml;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;

namespace GameLauncher;

/// <summary>
/// The Turbo switch (see Services/Turbo.cs): off by default and remembered. With it on, Play first readies
/// the PC (Windows may ask for permission to pause services), starts the game, closes the picked apps, slows
/// down the other ones, and then follows the game until it closes to put everything back. Turning it off mid game puts everything
/// back at once.
/// </summary>
public sealed partial class MainWindow
{
    private CancellationTokenSource? _turboWatch;
    private bool _turboFromCode; // the switch is being set from settings, not by the user
    private bool _turboByPointer; // the last press on the switch was a click, so its knob may slide
    private FrameworkElement? _turboKnob;

    private bool TurboOn => TurboSwitch.IsChecked == true;

    private void SetUpTurbo()
    {
        SetTurboSwitch(Turbo.Settings.On);
        TurboSwitch.Checked += TurboSwitch_Toggled;
        TurboSwitch.Unchecked += TurboSwitch_Toggled;
        TurboSwitch.AddHandler(UIElement.PointerPressedEvent,
            new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => _turboByPointer = true), handledEventsToo: true);
        TurboSwitch.PreviewKeyDown += (_, _) => _turboByPointer = false;
        TurboSwitch.Loaded += (_, _) => PlaceTurboKnob(animate: false);
        AtStart(async () =>
        {
            // A session the launcher didn't finish: its game is still running (follow it again), or put it all back.
            if (await Task.Run(Turbo.Recover)) WatchTurbo();
        });
    }

    private void SetTurboSwitch(bool on)
    {
        _turboFromCode = true;
        TurboSwitch.IsChecked = on;
        _turboFromCode = false;
        PlaceTurboKnob(animate: false);
    }

    /// <summary>How far the ball travels: the switch is 60 wide, the ball 28 and 3 in from either end.</summary>
    private const float KnobTravel = 26;
    /// <summary>The straining turn on: long enough to read as effort, short enough not to be in the way.</summary>
    private const int StrainMs = 1050;

    /// <summary>
    /// The ball sits at the end that matches the state. It slides after a click (unless Windows has
    /// animations off) and moves at once from the keyboard or from code. Any straining still running is
    /// cut short: the last animation started on a property wins, so a quick one lands it where it belongs.
    /// </summary>
    private void PlaceTurboKnob(bool animate)
    {
        if (!FindTurboParts()) return;
        var to = new Vector3(TurboOn ? KnobTravel : 0, 0, 0);
        var slide = animate && _animate;
        var straining = _turboStrain.IsRunning && _turboStrain.ElapsedMilliseconds < StrainMs + 50;
        if (!straining)
        {
            // The usual case: a plain slide (a transition on the ball's place), or a snap.
            _turboStrain.Reset();
            _turboKnob!.TranslationTransition = slide ? new Vector3Transition { Duration = TimeSpan.FromMilliseconds(170) } : null;
            _turboKnob.Translation = to;
            return;
        }

        // Cut short while straining: from where the ball is now, to where it belongs.
        var from = StrainAt(_turboStrain.ElapsedMilliseconds / (float)StrainMs);
        _turboStrain.Reset();
        var c = TurboCompositor();
        var ms = slide ? 170 : 1;
        var move = c.CreateVector3KeyFrameAnimation();
        move.Target = "Translation";
        move.InsertKeyFrame(0, new Vector3(from, 0, 0));
        move.InsertKeyFrame(1, to, c.CreateCubicBezierEasingFunction(new(0.2f, 0.8f), new(0.3f, 1f)));
        move.Duration = TimeSpan.FromMilliseconds(ms);
        _turboKnob!.TranslationTransition = null;
        _turboKnob.Translation = to;
        _turboKnob.StartAnimation(move);
        _turboKnob.StartAnimation(Settle(c, "Scale", Vector3.One, ms));
        _turboKnob.StartAnimation(Settle(c, "Rotation", 0, ms));
        _turboCharge!.StartAnimation(Settle(c, "Opacity", 1, ms));
        _turboFlash!.StartAnimation(Settle(c, "Opacity", 0, ms));
    }

    /// <summary>Runs while the ball strains, so a click or key in the middle knows where it is.</summary>
    private readonly System.Diagnostics.Stopwatch _turboStrain = new();
    private FrameworkElement? _turboCharge, _turboFlash;

    private bool FindTurboParts()
    {
        _turboKnob ??= FindNamed(TurboSwitch, "Knob");
        _turboCharge ??= FindNamed(TurboSwitch, "Charge");
        _turboFlash ??= FindNamed(TurboSwitch, "Flash");
        if (_turboKnob is null || _turboCharge is null || _turboFlash is null) return false;
        _turboKnob.CenterPoint = new Vector3(14, 14, 0); // squash and wobble about the ball's middle
        return true;
    }


    private Compositor TurboCompositor() => ElementCompositionPreview.GetElementVisual(Ambient).Compositor;

    private static KeyFrameAnimation Settle(Compositor c, string property, object to, int ms)
    {
        KeyFrameAnimation a;
        switch (to)
        {
            case Vector3 v: { var k = c.CreateVector3KeyFrameAnimation(); k.InsertKeyFrame(1, v); a = k; break; }
            default: { var k = c.CreateScalarKeyFrameAnimation(); k.InsertKeyFrame(1, Convert.ToSingle(to)); a = k; break; }
        }
        a.Target = property;
        a.Duration = TimeSpan.FromMilliseconds(ms);
        return a;
    }

    private enum Ease { Push, Slip, Shake, Burst, Land }

    /// <summary>
    /// The straining turn on, key by key: time (0 to 1), the ball's place, its squash (width, height), its
    /// wobble in degrees, how much of the track's green shows, and how it eases into the key.
    /// It shoves, slips back, shakes under the load, gathers itself, then bursts over and lands.
    /// </summary>
    private static readonly (float T, float X, float Sx, float Sy, float Turn, float Green, Ease E)[] Strain =
    [
        (0.09f, 7, 1.06f, 0.94f, 0, 0.35f, Ease.Push),            // a first shove
        (0.16f, 3, 1.00f, 1.00f, 0, 0.10f, Ease.Slip),            // and it gives way
        (0.25f, 10, 1.08f, 0.92f, -5, 0.45f, Ease.Push),          // harder
        (0.28f, 8, 1.08f, 0.92f, 5, 0.28f, Ease.Shake),           // shaking under the load
        (0.31f, 11, 1.09f, 0.91f, -5, 0.50f, Ease.Shake),
        (0.34f, 9, 1.09f, 0.91f, 6, 0.32f, Ease.Shake),
        (0.37f, 12, 1.09f, 0.91f, -6, 0.55f, Ease.Shake),
        (0.40f, 10, 1.10f, 0.90f, 6, 0.36f, Ease.Shake),
        (0.43f, 13, 1.10f, 0.90f, -7, 0.62f, Ease.Shake),
        (0.46f, 11, 1.08f, 0.92f, 5, 0.40f, Ease.Shake),
        (0.53f, 5, 0.93f, 1.07f, 0, 0.12f, Ease.Slip),            // slips back
        (0.62f, 6, 0.86f, 1.12f, 0, 0.25f, Ease.Push),            // coils up
        (0.74f, KnobTravel, 1.16f, 0.86f, 0, 1.00f, Ease.Burst),   // and bursts across, stretched with speed
        (0.78f, KnobTravel + 3, 0.84f, 1.14f, 0, 1.00f, Ease.Land), // slams into the end
        (0.86f, KnobTravel - 1.5f, 1.05f, 0.96f, 0, 1.00f, Ease.Land),
        (0.93f, KnobTravel + 0.5f, 0.99f, 1.01f, 0, 1.00f, Ease.Land),
        (1.00f, KnobTravel, 1.00f, 1.00f, 0, 1.00f, Ease.Land),
    ];

    /// <summary>The moment the ball lands, as a share of the strain: the light in the track swells.</summary>
    private const float StrainLands = 0.78f;

    /// <summary>About where the ball is at this point of the strain (straight lines between keys is near enough).</summary>
    private static float StrainAt(float t)
    {
        float t0 = 0, x0 = 0;
        foreach (var k in Strain)
        {
            if (t <= k.T) return x0 + (k.X - x0) * Math.Clamp((t - t0) / (k.T - t0), 0, 1);
            (t0, x0) = (k.T, k.X);
        }
        return KnobTravel;
    }

    /// <summary>
    /// Turning Turbo on with a click: the ball strains to get across, as if pushing the PC for more, while
    /// the track's green sputters and then catches. Clicks only, and never with Windows' animations off
    /// (then it just snaps, like from the keyboard).
    /// </summary>
    private void StrainTurboKnob()
    {
        if (!FindTurboParts()) return;
        var c = TurboCompositor();
        var eases = new Dictionary<Ease, CompositionEasingFunction>
        {
            [Ease.Push] = c.CreateCubicBezierEasingFunction(new(0.25f, 0.6f), new(0.4f, 1f)),  // a shove that tires
            [Ease.Slip] = c.CreateCubicBezierEasingFunction(new(0.5f, 0f), new(0.7f, 0.6f)),    // giving way
            [Ease.Shake] = c.CreateLinearEasingFunction(),
            [Ease.Burst] = c.CreateCubicBezierEasingFunction(new(0.6f, 0f), new(0.2f, 1f)),    // slow to start, then all at once
            [Ease.Land] = c.CreateCubicBezierEasingFunction(new(0.3f, 0f), new(0.3f, 1f)),
        };

        var move = c.CreateVector3KeyFrameAnimation();
        var squash = c.CreateVector3KeyFrameAnimation();
        var turn = c.CreateScalarKeyFrameAnimation();
        var green = c.CreateScalarKeyFrameAnimation();
        move.InsertKeyFrame(0, Vector3.Zero);
        squash.InsertKeyFrame(0, Vector3.One);
        turn.InsertKeyFrame(0, 0);
        green.InsertKeyFrame(0, 0);
        foreach (var k in Strain)
        {
            var e = eases[k.E];
            move.InsertKeyFrame(k.T, new Vector3(k.X, 0, 0), e);
            squash.InsertKeyFrame(k.T, new Vector3(k.Sx, k.Sy, 1), e);
            turn.InsertKeyFrame(k.T, k.Turn, e);
            green.InsertKeyFrame(k.T, k.Green, e);
        }
        // As the ball lands, the light in the track swells for a moment and settles.
        var flash = c.CreateScalarKeyFrameAnimation();
        flash.InsertKeyFrame(0, 0);
        flash.InsertKeyFrame(StrainLands - 0.05f, 0);
        flash.InsertKeyFrame(StrainLands, 0.35f, eases[Ease.Shake]);
        flash.InsertKeyFrame(1, 0, c.CreateCubicBezierEasingFunction(new(0.2f, 0f), new(0.4f, 1f)));
        foreach (var (a, target) in new (KeyFrameAnimation, string)[] { (move, "Translation"), (squash, "Scale"), (turn, "Rotation"), (green, "Opacity"), (flash, "Opacity") })
        {
            a.Target = target;
            a.Duration = TimeSpan.FromMilliseconds(StrainMs);
        }

        _turboKnob!.TranslationTransition = null;
        _turboKnob.Translation = new Vector3(KnobTravel, 0, 0);
        _turboStrain.Restart();
        _turboKnob.StartAnimation(move);
        _turboKnob.StartAnimation(squash);
        _turboKnob.StartAnimation(turn);
        _turboCharge!.StartAnimation(green);
        _turboFlash!.StartAnimation(flash);
    }

    internal static FrameworkElement? FindNamed(DependencyObject parent, string name)
    {
        for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement { Name: var n } element && n == name) return element;
            if (FindNamed(child, name) is { } found) return found;
        }
        return null;
    }

    private async void TurboSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_turboFromCode) return;
        if (TurboOn && _turboByPointer && _animate) StrainTurboKnob(); // turning on by click: it strains to get there
        else PlaceTurboKnob(animate: _turboByPointer);
        _turboByPointer = false;
        // The first time, show what Turbo will do and let the user pick, before it does anything.
        if (TurboOn && !Turbo.Settings.Chosen && !await ShowTurboSettingsAsync(turningOn: true))
        {
            SetTurboSwitch(false);
            return;
        }
        Turbo.Settings.On = TurboOn;
        Turbo.SaveSettings();
        if (!TurboOn && Turbo.Active) await EndTurboAsync(early: true);
    }

    private async void TurboSettings_Click(object sender, RoutedEventArgs e) => await ShowTurboSettingsAsync(turningOn: false);

    /// <summary>FPS counter settings (FrameRateDialog). Its screen picture shows the "Jump back in" game's banner,
    /// already decoded for the banner.</summary>
    private async void FrameRateSettings_Click(object sender, RoutedEventArgs e) => await ShowFrameRateSettingsAsync();

    private async Task ShowFrameRateSettingsAsync()
    {
        if (_dialogOpen) return;
        _dialogOpen = true;
        try { await new FrameRateDialog(_heroGame?.Hero, _animate) { XamlRoot = Root.XamlRoot }.ShowAsync(); }
        finally { _dialogOpen = false; }
    }

    private async Task<bool> ShowTurboSettingsAsync(bool turningOn)
    {
        if (_dialogOpen) return false;
        _dialogOpen = true;
        try
        {
            var dialog = new TurboDialog(turningOn) { XamlRoot = Root.XamlRoot };
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally { _dialogOpen = false; }
    }

    /// <summary>Before the game starts. Null when Turbo is off: the game's own setting (Game settings) decides, and
    /// without one the switch does, which console mode turns on.</summary>
    private async Task<(Turbo.Begun Begun, string? Note)?> BeginTurboAsync(Game game)
    {
        if (!(game.UseTurbo ?? TurboOn)) return null;
        if (Turbo.GameFolder(game) is not { } folder)
            return (new Turbo.Begun(false, 0, false, NoFolder: true), "Turbo can't tell when this game closes, so it stays off this time");
        // Off the UI thread: Windows' permission prompt waits for the user.
        // Console mode: no services, since pausing them brings up Windows' permission prompt and a controller can't answer it.
        var services = !_inConsole;
        // Launchers this game doesn't need close first, which can take a moment: the click is answered at once.
        if (!_inConsole && AppWindow.IsVisible && await Task.Run(() => Turbo.ClosesLaunchers(game)))
            ShowToast($"Launching {game.Name}", "Closing other launchers first", InfoBarSeverity.Informational);
        var library = _games;
        var begun = await Task.Run(() => Turbo.Begin(game, folder, library, services));
        return (begun, begun.ServicesDeclined ? "Turbo is on, Windows services stay as they are" : "Turbo is on until the game closes");
    }

    /// <summary>Once the game is starting: close the picked apps, slow the others, then follow the game.</summary>
    private void AfterTurboLaunch()
    {
        _ = Task.Run(Turbo.MakeRoomAsync);
        WatchTurbo();
    }

    private void WatchTurbo()
    {
        _turboWatch?.Cancel();
        var watch = _turboWatch = new CancellationTokenSource();
        _ = FollowGameAsync(watch.Token);
    }

    private async Task FollowGameAsync(CancellationToken cancel)
    {
        var play = _consolePlays; // another game can be started before this one is seen to be closed
        bool ran;
        try { ran = await Task.Run(() => Turbo.WaitForGameToCloseAsync(cancel), cancel); }
        catch (OperationCanceledException) { return; }
        if (!Turbo.Active) return; // already put back (switched off)
        var screen = ScreenForTurbo();
        var ended = await Task.Run(() => Turbo.End(screen));
        if (_inConsole) { ConsoleGameClosed(play, ended.AppsReopened > 0); return; } // home again, no need to say so
        ShowToast("Turbo finished",
                  !ran ? "The game didn't start, so everything is back"
                  : ended.AppsReopened > 0 ? $"Everything is back, and {Game.Plural(ended.AppsReopened, "app")} opened again"
                  : "Everything is back as it was",
                  InfoBarSeverity.Informational);
    }

    /// <summary>Console mode's screen stays above the apps that come back, until another game is started there.</summary>
    private Turbo.ConsoleScreen? ScreenForTurbo()
    {
        if (!_inConsole) return null;
        var play = _consolePlays;
        return new Turbo.ConsoleScreen(WinRT.Interop.WindowNative.GetWindowHandle(this), Up: () => _inConsole, Taken: () => _consolePlays != play);
    }

    private async Task EndTurboAsync(bool early)
    {
        _turboWatch?.Cancel();
        var screen = ScreenForTurbo();
        var ended = await Task.Run(() => Turbo.End(screen));
        if (early)
            ShowToast("Turbo off", ended.AppsReopened > 0
                ? $"Everything is back, and {Game.Plural(ended.AppsReopened, "app")} opened again"
                : "Everything is back as it was", InfoBarSeverity.Informational);
    }
}
