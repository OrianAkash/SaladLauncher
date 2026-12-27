using System.Globalization;
using System.Numerics;
using GameLauncher.Models;
using GameLauncher.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace GameLauncher;

/// <summary>
/// Nobody is there. After two minutes on Home or in the library the menus fade away and leave the games' own pictures, one
/// after another across the whole screen, a large quiet clock, and the music. Any button, key, click or real movement of
/// the mouse brings the menus back exactly as they were, and does nothing else.
/// After a quarter of an hour the music fades out until the next press, idle screen or not: it doesn't play on for an empty
/// room, and Windows can put the PC to sleep by its own settings, which it doesn't while something plays.
/// "Sleep when idle" (off until it is picked) puts the PC to sleep once nothing at all was touched for that long, with a
/// minute's notice that any button takes back. Not while another program keeps the PC awake: a film, music, a download.
/// Nothing runs for any of it while somebody is there: a press only notes the time, and one timer waits for the moment the
/// first of them could be due. It all stops with the window going behind another, or a game starting.
/// </summary>
public sealed partial class ConsoleView
{
    // Tests don't wait for minutes
    private static readonly long IdleAfter = TestSeconds("GAMELAUNCHER_IDLE_SECONDS") ?? 120_000;
    private static readonly long MusicAfter = TestSeconds("GAMELAUNCHER_MUSIC_SECONDS") ?? 15 * 60_000;
    private static readonly long? TestSleepAfter = TestSeconds("GAMELAUNCHER_SLEEP_SECONDS");

    private static long? TestSeconds(string name) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), out var seconds) && seconds > 0 ? seconds * 1000L : null;

    private long _touched; // when a button, a key or the mouse was last used here
    private Windows.Foundation.Point? _mouseAt;
    private bool _musicRests; // nobody was there for so long that the music stopped
    private bool _wakeKey; // the key that only woke it is still down
    private DispatcherQueueTimer? _idleTimer;

    /// <summary>Whether console mode may rest at all: in front, on screen, and no game starting. One that waits behind it is fine.</summary>
    private bool MayIdle() =>
        _awake && _windowActive && !_introOn && !_resuming && !_closing && _start is null && Visibility == Visibility.Visible;

    /// <summary>Whether the PC may go to sleep by itself: not with a game open.</summary>
    private bool MaySleep() => MayIdle() && _running is null && _follow is null;

    /// <summary>Nothing over the page that waits for an answer.</summary>
    private bool OnlyThePage => !_menuOpen && !_askOpen && !_keysOpen && !_host.MessageOpen;

    // ---------- Somebody is there ----------

    /// <summary>A press. True when that is all it was: it ended the opening, or brought the menus back.</summary>
    private bool OnlyWoke(bool fromPad)
    {
        _touched = Environment.TickCount64;
        MusicBack();
        if (fromPad) PcAwake.InUse();
        if (!_introOn && !_idle && !_sleepSoon) return false;
        if (_introOn) SkipIntro();
        CancelSleep();
        EndIdle();
        if (fromPad) _host.HeldIsNoPress(); // or holding it down would move on from where it woke
        return true;
    }

    /// <summary>The same for a key: held down, it still only woke, and so does what it types.</summary>
    private bool KeyOnlyWoke(KeyRoutedEventArgs e)
    {
        if ((int)e.Key is >= 0xAD and <= 0xB7) return false; // volume and media keys: those are Windows'
        if (_wakeKey && e.KeyStatus.WasKeyDown) return true;
        return _wakeKey = OnlyWoke(fromPad: false);
    }

    /// <summary>The mouse moved here: really, not a nudge of the desk.</summary>
    private void MouseMoved(Windows.Foundation.Point to)
    {
        if (_mouseAt is { } from && Math.Abs(to.X - from.X) + Math.Abs(to.Y - from.Y) <= MoveToShow) return;
        _mouseAt = to;
        _touched = Environment.TickCount64;
        MusicBack();
    }

    /// <summary>Somebody is there again: so is the music, if it had stopped for that.</summary>
    private void MusicBack()
    {
        if (!_musicRests) return;
        _musicRests = false;
        PickMusicSoon(50);
        SetIdleTimer();
    }

    // ---------- Waiting ----------

    /// <summary>In front, with no game around: the wait starts.</summary>
    private void WatchIdle()
    {
        _touched = Environment.TickCount64;
        MusicBack();
        SetIdleTimer();
    }

    /// <summary>A game is starting, or the window went behind another: all of it off, at once.</summary>
    private void StopIdle()
    {
        _idleTimer?.Stop();
        if (_introOn) SkipIntro();
        CancelSleep();
        EndIdle(instant: true);
    }

    /// <summary>Sets the timer to when the next thing could be due, going by what was touched until now.</summary>
    /// <param name="atLeast">Something was due and couldn't be (a menu is open): look again after this long.</param>
    private void SetIdleTimer(long atLeast = 250)
    {
        _idleTimer?.Stop();
        if (!_awake) return;
        var now = Environment.TickCount64;
        var wait = long.MaxValue;
        if (!_idle && PcControls.Settings.IdleScreen) wait = _touched + IdleAfter - now;
        if (!_musicRests && PcControls.Settings.Music) wait = Math.Min(wait, _touched + MusicAfter - now);
        if (SleepAfter is { } after && !_sleepSoon) wait = Math.Min(wait, Math.Max(after - SleepNotice - PcUntouched, _sleepNotBefore - now));
        if (wait == long.MaxValue) return;
        if (_idleTimer is null)
        {
            _idleTimer = DispatcherQueue.CreateTimer();
            _idleTimer.IsRepeating = false;
            _idleTimer.Tick += (_, _) => IdleDue();
        }
        _idleTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(wait, atLeast));
        _idleTimer.Start();
    }

    private void IdleDue()
    {
        if (PcAwake.Slept()) _touched = Environment.TickCount64; // somebody woke the PC, maybe with the controller
        var now = Environment.TickCount64;
        var blocked = false;
        if (!_musicRests && now - _touched >= MusicAfter)
        {
            _musicRests = true; // also when none plays just now: none starts by itself either
            if (ConsoleMusic.Now is not null) App.Note("console: music rests, nobody is there");
            StopMusic(4);
        }
        if (!_idle && PcControls.Settings.IdleScreen && now - _touched >= IdleAfter)
        {
            if (MayIdle() && OnlyThePage) BeginIdle();
            else blocked = true;
        }
        if (SleepAfter is { } after && !_sleepSoon && now >= _sleepNotBefore && PcUntouched >= after - SleepNotice)
        {
            if (MaySleep()) SleepSoon();
            else blocked = true;
        }
        SetIdleTimer(blocked ? Math.Min(IdleAfter, 15_000) : 250);
    }

    // ---------- The idle screen ----------

    private const int PictureSeconds = 24;
    private static readonly TimeSpan PictureFade = TimeSpan.FromMilliseconds(3200);

    private readonly record struct IdlePicture(string Game, string File, float Bars, Kind Kind);

    private bool _idle;
    private int _idleTicket;
    private Grid? _idleArt, _idleDesign;                 // all of it, and the 1080 high canvas for the clock
    private readonly Grid[] _idleImage = new Grid[2];    // the one on screen and the one fading in over it, in turns
    private readonly Grid[] _idleFrame = new Grid[2];
    private int _idleFront;
    private StackPanel? _idleTime;
    private TextBlock? _idleClock, _idleDate;
    private List<IdlePicture> _idlePictures = [];
    private int _idleNext;
    private IdlePicture _idleComing;
    private DispatcherQueueTimer? _idleChange;
    private int _idlePlace;

    private async void BeginIdle()
    {
        _idle = true;
        var ticket = ++_idleTicket;
        App.Note("console: idle screen on");
        MakeIdle();
        RefreshSlideshow(); // the pictures under it hold still
        SetPointer(visible: false);
        _idleDesign!.Width = Design.Width;
        _idlePlace = 0;
        PlaceIdleTime(slowly: false);
        ShowIdleTime(DateTime.Now);
        _idleFrame[0].Opacity = _idleFrame[1].Opacity = 0;
        IdleLayer.Visibility = _idleArt!.Visibility = Visibility.Visible;
        ElementCompositionPreview.GetElementVisual(_idleArt).Opacity = 0;

        var games = _host.ConsoleGames;
        var pictures = await Task.Run(() => IdlePictures(games)); // looks for the files
        if (ticket != _idleTicket) return;
        (_idlePictures, _idleNext, _idleFront) = (pictures, 0, 0);

        // The picture that is there stays, and the menus go from in front of it. One that doesn't fill the screen makes way
        // for one that does.
        if (_artFront is { } front && PictureOn(front) is { Path: { } path } shown && (pictures.Count == 0 || shown.Foot >= 1))
        {
            _idleComing = new IdlePicture(_sceneGameId ?? "", path, 0, KindOf(front));
            Put(_idleImage[0], shown);
            FitPicture(_idleImage[0], _idleFrame[0]);
            _idleFrame[0].OpacityTransition = null;
            _idleFrame[0].Opacity = 1;
            ShowIdle();
        }
        else if (pictures.Count > 0) NextIdlePicture(); // fades all of it in once it is here
        else ShowIdle(); // no pictures at all: the clock on its own

        if (_idleChange is null)
        {
            _idleChange = DispatcherQueue.CreateTimer();
            _idleChange.IsRepeating = true;
            _idleChange.Interval = TimeSpan.FromSeconds(PictureSeconds);
            _idleChange.Tick += (_, _) => NextIdlePicture();
        }
        _idleChange.Start();
    }

    /// <summary>All of it comes up slowly: nobody asked for it.</summary>
    private void ShowIdle()
    {
        var fade = _c.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(1, 1, _c.CreateCubicBezierEasingFunction(new(0.45f, 0f), new(0.55f, 1f)));
        fade.Duration = TimeSpan.FromMilliseconds(1800);
        ElementCompositionPreview.GetElementVisual(_idleArt!).StartAnimation("Opacity", fade);
    }

    private async void EndIdle(bool instant = false)
    {
        if (!_idle) return;
        _idle = false;
        var ticket = ++_idleTicket;
        _idleChange?.Stop();
        if (!_padInUse) SetPointer(visible: true);
        RefreshSlideshow();
        SetIdleTimer();
        if (!instant)
        {
            FadeTo(_idleArt!, 0, 300);
            await Task.Delay(320);
            if (ticket != _idleTicket) return;
        }
        _idleArt!.Visibility = Visibility.Collapsed;
        if (!_sleepSoon) IdleLayer.Visibility = Visibility.Collapsed;
        foreach (var image in _idleImage) TakeOff(image);
    }

    /// <summary>The pictures that are here, a different game each time, the games in a new order every time. Only screen
    /// filling ones; when no game has any, their banners, as on Home. Nothing is fetched for it.</summary>
    private static List<IdlePicture> IdlePictures(IReadOnlyList<Game> games)
    {
        var mixed = games.ToArray();
        Random.Shared.Shuffle(mixed);
        var scenes = mixed.Select(g => (Id: g.Id, List: ArtLibrary.KnownScenes(g.Id)?.Scenes ?? [])).ToList();
        var list = new List<IdlePicture>();
        for (var i = 0; i < ArtLibrary.SceneCount; i++)
            foreach (var (id, some) in scenes)
                if (i < some.Count) list.Add(new IdlePicture(id, some[i].File, some[i].Bars, Kind.Scene));
        if (list.Count == 0)
            list.AddRange(mixed.Where(g => g.HeroPath is { } hero && File.Exists(hero)).Select(g => new IdlePicture(g.Id, g.HeroPath!, 0, Kind.Banner)));
        return list;
    }

    private async void NextIdlePicture()
    {
        if (_idlePictures.Count == 0) return;
        var next = _idlePictures[_idleNext++ % _idlePictures.Count];
        // Not two in a row of one game, if there is another: also not the one Home was on.
        for (var i = 0; i < _idlePictures.Count && next.Game == _idleComing.Game; i++) next = _idlePictures[_idleNext++ % _idlePictures.Count];
        if (next.File == _idleComing.File) return; // the only one
        _idleComing = next;
        var ticket = _idleTicket;
        var image = _idleImage[1 - _idleFront];
        if (await DrawPicture(next.File, next.Kind, next.Bars, () => ticket == _idleTicket) is not { } picture) return;

        // A long fade in over the one before, which goes once it is covered.
        var before = _idleFront;
        _idleFront = 1 - before;
        var frame = _idleFrame[_idleFront];
        var first = PictureOn(_idleImage[before]) is null;
        Put(image, picture);
        FitPicture(image, frame);
        Canvas.SetZIndex(frame, 1);
        Canvas.SetZIndex(_idleFrame[before], 0);
        frame.OpacityTransition = null;
        frame.Opacity = first ? 1 : 0;
        if (first)
        {
            ShowIdle();
            return;
        }
        frame.OpacityTransition = new ScalarTransition { Duration = PictureFade };
        frame.Opacity = 1;
        if (Animate)
        {
            // It comes to rest while it fades in. Only then: a picture that never stops moving keeps the whole PC drawing.
            frame.CenterPoint = new Vector3((float)ArtLayer.ActualWidth / 2, (float)ArtLayer.ActualHeight / 2, 0);
            var rest = _c.CreateVector3KeyFrameAnimation();
            rest.InsertKeyFrame(0, new Vector3(1.05f, 1.05f, 1));
            rest.InsertKeyFrame(1, Vector3.One, _c.CreateCubicBezierEasingFunction(new(0.2f, 0.6f), new(0.35f, 1f)));
            rest.Duration = PictureFade * 1.8;
            rest.Target = "Scale";
            frame.StartAnimation(rest);
        }
        _idlePlace++;
        PlaceIdleTime(slowly: true);
        await Task.Delay(PictureFade + TimeSpan.FromMilliseconds(100));
        if (ticket != _idleTicket) return;
        _idleFrame[before].OpacityTransition = null;
        _idleFrame[before].Opacity = 0;
        TakeOff(_idleImage[before]);
    }

    // ---------- The clock ----------

    /// <summary>Where the clock goes from picture to picture, in steps wider than its strokes, so no part of a TV shows the
    /// same thing for hours.</summary>
    private static readonly Vector2[] IdlePlaces = [new(0, 0), new(26, -14), new(52, -30), new(34, -52), new(8, -40), new(-18, -22), new(-26, 2), new(-8, 14)];

    /// <summary>It glides there while the pictures change, slowly enough not to be noticed. Without animations it is moved
    /// while it is faded out.</summary>
    private async void PlaceIdleTime(bool slowly)
    {
        var to = new Vector3(IdlePlaces[_idlePlace % IdlePlaces.Length], 0);
        if (slowly && Animate)
        {
            var glide = _c.CreateVector3KeyFrameAnimation();
            glide.InsertKeyFrame(1, to, _c.CreateCubicBezierEasingFunction(new(0.45f, 0f), new(0.55f, 1f)));
            glide.Duration = PictureFade;
            glide.Target = "Translation";
            _idleTime!.StartAnimation(glide);
            return;
        }
        if (slowly)
        {
            FadeTo(_idleTime!, 0, 500);
            await Task.Delay(520);
        }
        _idleTime!.Translation = to;
        FadeTo(_idleTime, 1, slowly ? 900 : 1);
    }

    /// <summary>The time, large, with am or pm small beside it where the clock here has one, and the date.</summary>
    private void ShowIdleTime(DateTime now)
    {
        if (!_idle || _idleClock is null) return;
        var culture = CultureInfo.CurrentCulture;
        var pattern = culture.DateTimeFormat.ShortTimePattern;
        var half = pattern.Contains("tt") ? now.ToString("tt", culture).Replace(".", "") : "";
        var time = now.ToString(pattern.Replace("tt", "").Trim(), culture);
        _idleClock.Inlines.Clear();
        var small = new Run { Text = half, FontSize = 58, FontWeight = Microsoft.UI.Text.FontWeights.Normal };
        if (half.Length > 0 && pattern.StartsWith('t')) _idleClock.Inlines.Add(small);
        _idleClock.Inlines.Add(new Run { Text = time });
        if (half.Length > 0 && !pattern.StartsWith('t'))
        {
            small.Text = " " + half;
            _idleClock.Inlines.Add(small);
        }
        _idleDate!.Text = MenuDate.Text;
    }

    /// <summary>Made the first time nobody is there.</summary>
    private void MakeIdle()
    {
        if (_idleArt is not null) return;
        _idleArt = new Grid { Background = Stage.Background };
        var pictures = new Grid(); // the two take turns being in front, both behind the clock
        _idleArt.Children.Add(pictures);
        for (var i = 0; i < 2; i++)
        {
            _idleImage[i] = new Grid();
            _idleFrame[i] = new Grid { VerticalAlignment = VerticalAlignment.Top, Opacity = 0 };
            _idleFrame[i].Children.Add(_idleImage[i]);
            _idleFrame[i].Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Fill = (Brush)Resources["ArtFade"] });
            pictures.Children.Add(_idleFrame[i]);
        }

        // One soft corner of shade under the clock; the rest of the picture stays as it is.
        var shade = new Grid();
        ElementCompositionPreview.SetElementChildVisual(shade, IdleShade());
        _idleArt.Children.Add(shade);

        _idleClock = new TextBlock
        {
            Margin = new Thickness(-7, 0, 0, 0), // its large digits have air on their left: in line with the date
            FontSize = 176, FontWeight = Microsoft.UI.Text.FontWeights.SemiLight, Foreground = White, TextLineBounds = TextLineBounds.Tight,
            IsTextScaleFactorEnabled = false,
        };
        _idleDate = new TextBlock { FontSize = 34, Foreground = White, Opacity = 0.9, TextLineBounds = TextLineBounds.Tight, IsTextScaleFactorEnabled = false };
        _idleTime = new StackPanel { Spacing = 40, Margin = new Thickness(96, 0, 0, 96), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom };
        _idleTime.Children.Add(_idleClock);
        _idleTime.Children.Add(_idleDate);
        _idleDesign = new Grid { Width = 1920, Height = 1080 };
        _idleDesign.Children.Add(_idleTime);
        _idleArt.Children.Add(new Viewbox { Stretch = Stretch.Uniform, Child = _idleDesign });
        IdleLayer.Background = Clear; // a click on it is for it
        IdleLayer.Children.Insert(0, _idleArt);
    }

    private SpriteVisual IdleShade()
    {
        var brush = _c.CreateRadialGradientBrush();
        brush.MappingMode = CompositionMappingMode.Relative;
        brush.EllipseCenter = new Vector2(0.02f, 1.02f);
        brush.EllipseRadius = new Vector2(0.78f, 0.92f);
        foreach (var (at, alpha) in new[] { (0f, 0.8f), (0.3f, 0.74f), (0.5f, 0.58f), (0.68f, 0.32f), (0.84f, 0.11f), (1f, 0f) })
            brush.ColorStops.Add(_c.CreateColorGradientStop(at, Windows.UI.Color.FromArgb((byte)(255 * alpha), 0, 0, 0)));
        var sprite = _c.CreateSpriteVisual();
        sprite.RelativeSizeAdjustment = Vector2.One;
        sprite.Brush = brush;
        return sprite;
    }

    // ---------- Sleep when idle ----------

    private static readonly int[] SleepChoices = [0, 15, 30, 60, 120]; // minutes, 0 is off

    private bool _sleepSoon;
    private int _sleepTicket;
    private long _sleepNotBefore;
    private Border? _sleepNote;
    private TextBlock? _sleepCount;

    private static long? SleepAfter =>
        PcControls.Settings.SleepAfter <= 0 ? null : TestSleepAfter ?? PcControls.Settings.SleepAfter * 60_000L;

    /// <summary>How long before it the notice shows: a minute, shorter in tests.</summary>
    private static long SleepNotice => Math.Min(60_000, (TestSleepAfter ?? long.MaxValue) / 2);

    /// <summary>How long nothing was touched on the whole PC. In tests the buttons are the test's own, and what somebody does
    /// on the PC meanwhile isn't about them.</summary>
    private long PcUntouched =>
        Math.Min(Environment.TickCount64 - _touched, TestKeys ? long.MaxValue : PcAwake.Untouched);

    /// <summary>A minute's notice, then sleep. Anything touched meanwhile takes it back.</summary>
    private async void SleepSoon()
    {
        var ticket = ++_sleepTicket;
        _sleepSoon = true;
        // Our own music counts as sound playing for Windows too, so it has to stop first to hear about the others.
        var untouched = PcUntouched;
        var quiet = ConsoleMusic.Now is null;
        if (!quiet)
        {
            StopMusic(1.6);
            await Task.Delay(2800);
        }
        if (!Still()) return;
        if (PcAwake.Wanted) { NotNow(); return; }

        App.Note("console: sleeping soon");
        ShowSleepNote(true);
        for (var left = (int)(SleepNotice / 1000); left > 0; left--)
        {
            _sleepCount!.Text = left.ToString();
            await Task.Delay(1000);
            if (!Still()) return;
        }
        if (PcAwake.Wanted) { NotNow(); return; }
        ShowSleepNote(false);
        EndIdle(); // home again when it wakes up
        await Task.Delay(400);
        if (!Still()) return;
        _sleepSoon = false;
        PcControls.Do(PcControls.Power.Sleep);
        WatchIdle(); // from here on it counts anew
        PickMusicSoon();

        // Nothing touched, still in front.
        bool Still()
        {
            if (ticket != _sleepTicket) return false;
            if (MaySleep() && PcUntouched >= untouched) return true;
            CancelSleep();
            return false;
        }

        void NotNow()
        {
            App.Note("console: not sleeping, another program keeps the PC awake");
            _sleepNotBefore = Environment.TickCount64 + Math.Min(15 * 60_000, SleepAfter ?? 0);
            CancelSleep();
        }
    }

    private void CancelSleep()
    {
        if (!_sleepSoon) return;
        _sleepSoon = false;
        _sleepTicket++;
        ShowSleepNote(false);
        PickMusicSoon(200);
        SetIdleTimer();
    }

    /// <summary>A small plate at the top, clear of the clock, the menu and the keyboard.</summary>
    private async void ShowSleepNote(bool on)
    {
        if (on)
        {
            if (_sleepNote is null) MakeSleepNote();
            IdleLayer.Visibility = _sleepNote!.Visibility = Visibility.Visible;
            ((Grid)_sleepNote.Parent).Width = Design.Width;
            FadeTo(_sleepNote, 1, 600, from: 0);
            return;
        }
        if (_sleepNote is not { Visibility: Visibility.Visible }) return;
        FadeTo(_sleepNote, 0, 200);
        await Task.Delay(220);
        if (_sleepSoon) return;
        _sleepNote.Visibility = Visibility.Collapsed;
        if (_idleArt is not { Visibility: Visibility.Visible }) IdleLayer.Visibility = Visibility.Collapsed;
    }

    private void MakeSleepNote()
    {
        _sleepCount = new TextBlock
        {
            FontSize = 25, Foreground = White, Opacity = 0.7, MinWidth = 32, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            TextLineBounds = TextLineBounds.Tight, IsTextScaleFactorEnabled = false,
        };
        Typography.SetNumeralAlignment(_sleepCount, FontNumeralAlignment.Tabular);
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        line.Children.Add(new FontIcon { Glyph = "\uE708", FontSize = 22, Foreground = White, IsTextScaleFactorEnabled = false });
        line.Children.Add(new TextBlock
        {
            Text = "Sleeping soon", FontSize = 25, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontStretch = Windows.UI.Text.FontStretch.SemiCondensed,
            Foreground = White, VerticalAlignment = VerticalAlignment.Center, TextLineBounds = TextLineBounds.Tight, IsTextScaleFactorEnabled = false,
        });
        line.Children.Add(_sleepCount);
        _sleepNote = new Border
        {
            Child = line, Height = 64, Padding = new Thickness(28, 0, 28, 0), CornerRadius = new CornerRadius(32), HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 40, 0, 0), BorderThickness = new Thickness(1), BorderBrush = Glass,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xE6, 0x10, 0x12, 0x16)), Visibility = Visibility.Collapsed,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(_sleepNote, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var design = new Grid { Height = 1080 };
        design.Children.Add(_sleepNote);
        IdleLayer.Background = Clear;
        IdleLayer.Children.Add(new Viewbox { Stretch = Stretch.Uniform, Child = design });
    }

    // ---------- Settings ----------

    private void AddIdleSettings() => _settingsMenu.Add(
        new MenuRow("\uE8B2", "Startup animation")
        {
            Rule = true,
            On = () => PcControls.Settings.StartupAnimation,
            Act = () => Keep(s => s.StartupAnimation = !s.StartupAnimation),
        },
        new MenuRow("\uE7B5", "Idle screen")
        {
            On = () => PcControls.Settings.IdleScreen,
            Act = () => { Keep(s => s.IdleScreen = !s.IdleScreen); SetIdleTimer(); },
        },
        new MenuRow("\uE708", "Sleep when idle")
        {
            Value = () => PcControls.Settings.SleepAfter switch { <= 0 => "Off", 60 => "1 hour", 120 => "2 hours", var minutes => $"{minutes} min" },
            Step = way => PickSleep(Array.IndexOf(SleepChoices, PcControls.Settings.SleepAfter) + way),
            Act = () => PickSleep((Array.IndexOf(SleepChoices, PcControls.Settings.SleepAfter) + 1) % SleepChoices.Length),
        });

    private void PickSleep(int choice)
    {
        if (choice < 0 || choice >= SleepChoices.Length) { UiSound.Play(UiSound.Kind.Bump); return; }
        Keep(s => s.SleepAfter = SleepChoices[choice]);
        _sleepNotBefore = 0;
        SetIdleTimer();
        RefreshMenu();
        UiSound.Play(UiSound.Kind.Move);
    }
}
