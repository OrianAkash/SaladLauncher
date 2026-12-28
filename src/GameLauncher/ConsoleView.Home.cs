using System.Numerics;
using GameLauncher.Models;
using GameLauncher.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace GameLauncher;

/// <summary>
/// Home: the row of games, and the focused game's art, colors and Play.
/// The highlight never travels along the row: it stays put at the left, and the row slides under it, so your
/// eyes stay in one place and the game's name and Play sit right below it. The focused cover is lifted to one
/// and a half times the others, standing on the same baseline. Moves are springs on the compositor that pick
/// up from wherever the row is, so holding a direction glides smoothly instead of stepping, and nothing waits
/// for a move to finish. With Windows animations off the row simply moves.
/// </summary>
public sealed partial class ConsoleView
{
    // Design units (the 1080 high canvas)
    private const float TileW = 112, TileH = 168, Lift = 1.5f, Gap = 20;
    private const float Slot = TileW + Gap;
    private const float LiftExtra = TileW * (Lift - 1); // the room the lifted cover takes beyond its slot
    private const int ShelfSize = 11;                   // games in the row; the library tile comes after them

    /// <summary>Row moves: quick and without overshoot (nothing was thrown). The lift: a breath of give.</summary>
    private static readonly Spring SlideSpring = new(0.3, 1), LiftSpring = new(0.28, 0.86), RiseSpring = new(0.42, 1);

    private sealed class ShelfTile(Game? game, FrameworkElement element, CompositionPropertySet props)
    {
        public Game? Game { get; } = game;          // null: the library tile at the end
        public FrameworkElement Element { get; } = element;
        public SpringScalar X { get; } = new(props, "X");
        public SpringScalar S { get; } = new(props, "S");
        public SpringScalar Y { get; } = new(props, "Y");
        public SpringScalar O { get; } = new(props, "O");
    }

    private readonly List<ShelfTile> _shelf = [];
    private int _shelfIndex;
    private bool _shelfStale;

    /// <summary>The game played last, then the favorites, then the others, each by when they were last played. A favorite is
    /// always in the row, so with many of them it gets longer.</summary>
    private List<Game> ShelfGames()
    {
        var games = _host.ConsoleGames; // the one played last is first
        var last = games.Count > 0 && games[0].LastPlayed is not null ? games[0] : null;
        var favorites = games.Where(g => g.Favorite && g != last).ToList();
        var others = games.Where(g => !g.Favorite && g != last);
        return (last is null ? favorites : favorites.Prepend(last)).Concat(others)
            .Take(Math.Max(ShelfSize, favorites.Count + (last is null ? 0 : 1))).ToList();
    }

    private Game? FocusedShelfGame => _shelfIndex < _shelf.Count ? _shelf[_shelfIndex].Game : null;

    /// <summary>The row, made again (it is a dozen small tiles). <paramref name="entering"/>: rise in one after another.</summary>
    private void BuildShelf(int focus, bool entering)
    {
        GamePageFollows();
        Shelf.Children.Clear();
        _shelf.Clear();
        var games = ShelfGames();
        var i = 0;
        foreach (var game in games.Cast<Game?>().Append(null))
        {
            var element = game is null ? LibraryTile() : GameTile(game);
            Canvas.SetTop(element, TileH * Lift - TileH); // on the row's baseline
            element.CenterPoint = new Vector3(0, TileH, 0); // lifts up and to the right from the bottom left
            Shelf.Children.Add(element);

            var props = _c.CreatePropertySet();
            props.InsertScalar("X", 0);
            props.InsertScalar("S", 1);
            props.InsertScalar("Y", 0);
            props.InsertScalar("O", 1);
            var tile = new ShelfTile(game, element, props);
            _shelf.Add(tile);

            var place = _c.CreateExpressionAnimation("Vector3(p.X, p.Y, 0)");
            place.SetReferenceParameter("p", props);
            place.Target = "Translation";
            element.StartAnimation(place);
            var size = _c.CreateExpressionAnimation("Vector3(p.S, p.S, 1)");
            size.SetReferenceParameter("p", props);
            size.Target = "Scale";
            element.StartAnimation(size);
            // Covers that slide off to the left of the highlight fade out as they go; nothing shows behind it.
            var fade = _c.CreateExpressionAnimation($"Clamp((p.X + {Slot * 0.55f}) / {Slot * 0.55f}, 0, 1) * p.O");
            fade.SetReferenceParameter("p", props);
            fade.Target = "Opacity";
            element.StartAnimation(fade);

            var index = i++;
            element.Tapped += (_, e) =>
            {
                e.Handled = true;
                Focus(FocusState.Programmatic);
                if (_library) return;
                if (_zone != Zone.Shelf) { _zone = Zone.Shelf; RefreshFocus(); }
                if (index != _shelfIndex) MoveShelfTo(index);
            };
            element.DoubleTapped += (_, e) =>
            {
                e.Handled = true;
                if (index == _shelfIndex) ActivateShelf();
            };
        }

        _shelfIndex = Math.Clamp(focus, 0, _shelf.Count - 1);
        for (var t = 0; t < _shelf.Count; t++)
        {
            var tile = _shelf[t];
            tile.X.Snap(TargetX(t));
            tile.S.Snap(t == _shelfIndex ? Lift : 1);
        }
        if (entering && Animate) RiseShelf();
        else if (_rowWaits) HideRow(); // the opening is still on
        ShowFocusedGame(immediate: true);
        FollowLight();
    }

    private const int RowTiles = 13; // as many as the screen shows

    /// <summary>The row rises in, one after another, quickly: the last starts well inside half a second.</summary>
    private void RiseShelf()
    {
        _rowWaits = false;
        for (var t = 0; t < _shelf.Count && t < RowTiles; t++)
        {
            var (y, o) = (_shelf[t].Y, _shelf[t].O);
            y.Snap(26);
            o.Snap(0);
            var delay = 90 + (int)(46 * Math.Pow(t, 0.85));
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
            {
                await Task.Delay(delay);
                y.Go(0, RiseSpring);
                o.Go(1, RiseSpring);
            });
        }
    }

    /// <summary>Where a tile rests when the focus is on <see cref="_shelfIndex"/>: the focused one at 0 (under the
    /// ring), the ones after it to its right past the lifted cover, the ones before it off to the left.</summary>
    private float TargetX(int index)
    {
        var d = index - _shelfIndex;
        return d * Slot + (d > 0 ? LiftExtra : 0);
    }

    private FrameworkElement GameTile(Game game)
    {
        var tile = new Grid
        {
            Width = TileW, Height = TileH, CornerRadius = new CornerRadius(10),
            Background = game.TileBrush,
        };
        tile.Children.Add(new Image { Source = game.Cover, Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        if (game.TileDimVisibility == Visibility.Visible)
            tile.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(0x66, 0, 0, 0)) });
        if (game.TileLogo is { } logo)
            tile.Children.Add(new Image { Source = logo, Stretch = Stretch.Uniform, MaxWidth = 92, MaxHeight = 64, Margin = new Thickness(8, 0, 8, 16) });
        if (game.ShowsNameOnTile)
            tile.Children.Add(new TextBlock
            {
                Text = game.CoverTitle, Margin = new Thickness(10, 11, 10, 0), VerticalAlignment = VerticalAlignment.Top,
                FontSize = 19, FontWeight = Microsoft.UI.Text.FontWeights.Bold, FontStretch = Windows.UI.Text.FontStretch.Condensed,
                LineHeight = 19, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, TextWrapping = TextWrapping.Wrap,
                MaxLines = 5, Foreground = White, IsTextScaleFactorEnabled = false,
            });
        tile.Children.Add(new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)) });
        if (game.Favorite) tile.Children.Add(CornerMark("\uE735", 24, 6));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, game.Favorite ? $"{game.Name}, favorite" : game.Name);
        return tile;
    }

    /// <summary>The last tile in the row: the way to every game.</summary>
    private FrameworkElement LibraryTile()
    {
        var tile = new Grid
        {
            Width = TileW, Height = TileH, CornerRadius = new CornerRadius(10), Background = Glass,
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(1),
        };
        var inside = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        inside.Children.Add(new FontIcon { Glyph = "", FontSize = 30, Foreground = White, IsTextScaleFactorEnabled = false });
        inside.Children.Add(new TextBlock
        {
            Text = "LIBRARY", FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, CharacterSpacing = 100,
            Foreground = White, Opacity = 0.8, HorizontalAlignment = HorizontalAlignment.Center, IsTextScaleFactorEnabled = false,
        });
        tile.Children.Add(inside);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, "Library");
        return tile;
    }

    private void ShelfInput(Pad pad)
    {
        switch (pad)
        {
            case Pad.Left: StepShelf(-1); break;
            case Pad.Right: StepShelf(1); break;
            case Pad.Up:
                _zone = Zone.Bar;
                _barIndex = Array.IndexOf(BarOrder, BarItem.Home);
                RefreshFocus();
                UiSound.Play(UiSound.Kind.Move);
                break;
            case Pad.Down:
                _zone = Zone.Play;
                _playIndex = 0;
                RefreshFocus();
                UiSound.Play(UiSound.Kind.Move);
                break;
            case Pad.A: ActivateShelf(); break;
            case Pad.X when FocusedShelfGame is { } game: OpenGamePage(game); break;
        }
    }

    private void PlayInput(Pad pad)
    {
        switch (pad)
        {
            case Pad.Up or Pad.B:
                _zone = Zone.Shelf;
                RefreshFocus();
                UiSound.Play(pad == Pad.B ? UiSound.Kind.Back : UiSound.Kind.Move);
                break;
            case Pad.A: ActivatePlayRow(); break;
            case Pad.X when FocusedShelfGame is { } game: OpenGamePage(game); break;
            case Pad.Left or Pad.Right when ShownInfoActions is { Count: > 0 } more:
                var next = _playIndex + (pad == Pad.Left ? -1 : 1);
                if (next < 0 || next > more.Count) { UiSound.Play(UiSound.Kind.Bump); return; }
                _playIndex = next;
                RefreshPlayRow();
                UiSound.Play(UiSound.Kind.Move);
                break;
            case Pad.Left or Pad.Right: StepShelf(pad == Pad.Left ? -1 : 1); break; // only Play: the row answers from here
            case Pad.Down: UiSound.Play(UiSound.Kind.Bump); break;
        }
    }

    private void StepShelf(int step)
    {
        var next = _shelfIndex + step;
        if (next < 0 || next >= _shelf.Count) { UiSound.Play(UiSound.Kind.Bump); Nudge(step); return; }
        MoveShelfTo(next);
        UiSound.Play(UiSound.Kind.Move);
    }

    private void MoveShelfTo(int index)
    {
        var before = _shelfIndex;
        _shelfIndex = index;
        for (var t = 0; t < _shelf.Count; t++)
        {
            var tile = _shelf[t];
            if (Animate) tile.X.Go(TargetX(t), SlideSpring); else tile.X.Snap(TargetX(t));
            if (t == before || t == index)
            {
                var size = t == index ? Lift : 1;
                if (Animate) tile.S.Go(size, LiftSpring); else tile.S.Snap(size);
            }
        }
        ShowFocusedGame(immediate: false);
        FollowLight();
    }

    /// <summary>At either end the row gives a little and comes back, so the press is felt rather than ignored.</summary>
    private void Nudge(int step)
    {
        if (!Animate) return;
        foreach (var (tile, t) in _shelf.Select((s, t) => (s, t)))
        {
            var rest = TargetX(t);
            tile.X.Go(rest - step * 10, new Spring(0.12, 1));
            var x = tile.X;
            DispatcherQueue.TryEnqueue(async () => { await Task.Delay(90); x.Go(rest, new Spring(0.32, 0.7)); });
        }
    }

    private void ActivateShelf()
    {
        if (FocusedShelfGame is { } game) Play(game);
        else GoLibrary(); // the library tile
    }

    private void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        Focus(FocusState.Programmatic);
        ActivateShelf();
    }

    // ---------- The focused game: name, Play, art and colors ----------

    private void ShowFocusedGame(bool immediate)
    {
        var game = FocusedShelfGame;
        if (game is null)
        {
            // The library tile
            InfoLogo.Source = null;
            InfoLogo.Visibility = Visibility.Collapsed;
            InfoTitle.Visibility = Visibility.Visible;
            InfoTitle.Text = "LIBRARY";
            InfoMeta.Text = Game.Plural(_host.ConsoleGames.Count, "game");
            InfoSource.Text = "";
            PlayLabel.Text = "Open";
            PlayGlyph.Visibility = Visibility.Visible;
            PlayGlyph.Glyph = "";
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PlayButton, "Open the library");
        }
        else
        {
            var logo = game.LogoPath is not null ? game.Logo : null;
            InfoLogo.Opacity = 0;
            InfoLogo.Source = logo;
            InfoLogo.Visibility = logo is null ? Visibility.Collapsed : Visibility.Visible;
            if (logo is BitmapImage { PixelWidth: > 0 }) InfoLogo.Opacity = 1; // already decoded: no fade
            InfoTitle.Visibility = logo is null ? Visibility.Visible : Visibility.Collapsed;
            InfoTitle.Text = game.CoverTitle;
            InfoSource.Text = game.SourceLabel;
            PlayGlyph.Glyph = "";
            RefreshRunning(); // Play or Resume, and since when
        }
        RefreshInfoActions();
        ShowArt(_pageGame ?? game, immediate); // a game's page is over the row, and the screen is that game's
        ShowWash(_pageGame ?? game);
        if (!_library) PickMusicSoon();
    }

    private void InfoLogo_ImageOpened(object sender, RoutedEventArgs e) => InfoLogo.Opacity = 1;

    private void InfoLogo_ImageFailed(object sender, ExceptionRoutedEventArgs e)
    {
        InfoLogo.Visibility = Visibility.Collapsed;
        InfoTitle.Visibility = Visibility.Visible;
    }

    // ---------- Art: the focused game's pictures across the screen ----------
    // Like a console's home screen, the focused game fills the screen: its store screenshots ("scenes", Services/
    // ArtLibrary.Scenes.cs), one after another, each settling from a touch closer as it fades in. A game with none yet
    // shows its banner across the top while they are fetched (only once you rest on it), then the first picture
    // fades in over it; a game Steam doesn't sell keeps its banner. While the row is moving quickly only the game
    // you stop on is loaded. Pictures are decoded at the screen's width (sharp on a TV, no bigger than that), and a
    // screenshot with black film bars is shown past them, so the picture fills the screen and not the bars.
    // Between changes the picture holds still (one that kept moving would cost the compositor a frame every refresh).
    // The slideshow waits while a game is running or the window is behind another; with Windows animations off
    // pictures only fade.

    private enum Kind { Banner, Scene }

    private const int SceneSeconds = 9;
    private static readonly TimeSpan QuickFade = TimeSpan.FromMilliseconds(420), SceneFade = TimeSpan.FromMilliseconds(1400);

    private string? _artPath;
    private Grid? _artFront;
    private Kind _kindA, _kindB;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _artWait;
    private Game? _artNext;
    private int _revealTicket;

    // The focused game's scenes, as far as they are here, and the slideshow through them.
    private string? _sceneGameId;
    private readonly List<ArtLibrary.Scene> _scenes = [];
    private int _sceneIndex;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _sceneTimer, _sceneWait;
    private CancellationTokenSource? _sceneFetch;
    private readonly Dictionary<string, long> _sceneFailed = []; // game id: when Steam couldn't be reached for it
    /// <summary>Off while a game is starting or running, or the window is behind another: the slideshow and the
    /// music wait.</summary>
    private bool _awake = true;

    private void ShowArt(Game? game, bool immediate)
    {
        _artNext = game;
        if (immediate) { ShowArtNow(); return; }
        if (_artWait is null)
        {
            _artWait = DispatcherQueue.CreateTimer();
            _artWait.IsRepeating = false;
            _artWait.Interval = TimeSpan.FromMilliseconds(110);
            _artWait.Tick += (_, _) => ShowArtNow();
        }
        _artWait.Stop();
        _artWait.Start();
    }

    private void ShowArtNow()
    {
        var game = _artNext;
        if (game?.Id != _sceneGameId)
        {
            LeaveScenes();
            _sceneGameId = game?.Id;
            if (game is not null) LoadScenes(game);
        }
        if (_scenes.Count > 0)
        {
            if (!_scenes.Exists(s => s.File == _artPath)) ShowScene(0, slow: false);
        }
        else ShowPicture(game?.HeroPath, Kind.Banner, slow: false);
    }

    /// <summary>The scenes already here, and the rest asked for once the row has rested on the game a moment.</summary>
    private void LoadScenes(Game game)
    {
        // A banner you picked yourself comes before the store's screenshots.
        if (GameLibrary.OwnPicture(game, banner: true) is { } own) _scenes.Add(new ArtLibrary.Scene(own, 0));
        if (ArtLibrary.KnownScenes(game.Id) is { } known)
        {
            _scenes.AddRange(known.Scenes);
            if (known.Complete) { RefreshSlideshow(); return; }
        }
        if (_sceneWait is null)
        {
            _sceneWait = DispatcherQueue.CreateTimer();
            _sceneWait.IsRepeating = false;
            _sceneWait.Interval = TimeSpan.FromMilliseconds(600);
            _sceneWait.Tick += (_, _) => FetchScenes();
        }
        _sceneWait.Stop();
        _sceneWait.Start();
        RefreshSlideshow();
    }

    private async void FetchScenes()
    {
        var game = _artNext;
        if (game is null || game.Id != _sceneGameId) return;
        if (_sceneFailed.TryGetValue(game.Id, out var failed) && Environment.TickCount64 - failed < 120_000) return;
        _sceneFetch?.Cancel();
        var fetch = _sceneFetch = new CancellationTokenSource();
        // A screen wider than 1920 pixels gets the full size pictures, so they stay sharp.
        var large = ActualWidth * (XamlRoot?.RasterizationScale ?? 1) > 1920;
        try
        {
            await foreach (var scene in ArtLibrary.ScenesAsync(game.Id, game.Name, large, fetch.Token))
            {
                if (fetch.IsCancellationRequested || game.Id != _sceneGameId) return;
                _scenes.Add(scene);
                if (_scenes.Count == 1) ShowScene(0, slow: true); // over the banner
                RefreshSlideshow();
            }
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or InvalidOperationException
                                       or UnauthorizedAccessException)
        {
            if (!fetch.IsCancellationRequested) _sceneFailed[game.Id] = Environment.TickCount64;
        }
    }

    /// <summary>Another game (or none) is focused: its slideshow and fetch stop.</summary>
    private void LeaveScenes()
    {
        _sceneWait?.Stop();
        _sceneFetch?.Cancel();
        _sceneFetch = null;
        _scenes.Clear();
        _sceneIndex = 0;
        RefreshSlideshow();
    }

    private void ShowScene(int index, bool slow)
    {
        _sceneIndex = index;
        ShowPicture(_scenes[index].File, _scenes[index].File == _artNext?.HeroPath ? Kind.Banner : Kind.Scene, slow, _scenes[index].Bars);
    }

    /// <summary>The slideshow runs only on Home, awake, with more than one picture.</summary>
    private void RefreshSlideshow()
    {
        FollowLight(); // waits for the same things
        var run = _awake && !_idle && (!_library || _pageGame is not null) && _scenes.Count > 1 && Visibility == Visibility.Visible;
        if (!run) { _sceneTimer?.Stop(); return; }
        if (_sceneTimer is null)
        {
            _sceneTimer = DispatcherQueue.CreateTimer();
            _sceneTimer.IsRepeating = true;
            _sceneTimer.Interval = TimeSpan.FromSeconds(SceneSeconds);
            _sceneTimer.Tick += (_, _) =>
            {
                if (_scenes.Count > 1) ShowScene((_sceneIndex + 1) % _scenes.Count, slow: true);
            };
        }
        if (!_sceneTimer.IsRunning) _sceneTimer.Start();
    }

    /// <summary>Puts a picture on the screen: it fades in over the one before (<paramref name="slow"/>: the
    /// slideshow's long cross fade), which goes once it is covered.</summary>
    private async void ShowPicture(string? path, Kind kind, bool slow, float bars = 0)
    {
        if (path == _artPath) return;
        _artPath = path;
        var ticket = ++_revealTicket;
        if (path is null)
        {
            ShadeFor(full: false, QuickFade);
            ArtFrameA.OpacityTransition = new ScalarTransition { Duration = QuickFade };
            ArtFrameB.OpacityTransition = new ScalarTransition { Duration = QuickFade };
            ArtFrameA.Opacity = ArtFrameB.Opacity = 0;
            _artFront = null;
            await Task.Delay(QuickFade);
            if (ticket != _revealTicket) return;
            TakeOff(ArtA);
            TakeOff(ArtB);
            return;
        }
        var incoming = ReferenceEquals(_artFront, ArtA) ? ArtB : ArtA;
        if (await DrawPicture(path, kind, bars, () => ticket == _revealTicket) is not { } picture) return;
        var frame = FrameOf(incoming);
        frame.OpacityTransition = null;
        frame.Opacity = 0;
        frame.OpacityTransition = new ScalarTransition { Duration = slow ? SceneFade : QuickFade };
        Canvas.SetZIndex(frame, 1);
        Canvas.SetZIndex(FrameOf(Other(incoming)), 0);
        if (ReferenceEquals(incoming, ArtA)) _kindA = kind; else _kindB = kind;
        Put(incoming, picture);
        _artFront = incoming;
        Reveal(incoming);
    }

    private Grid FrameOf(Grid image) => ReferenceEquals(image, ArtA) ? ArtFrameA : ArtFrameB;
    private Grid Other(Grid image) => ReferenceEquals(image, ArtA) ? ArtB : ArtA;
    private Kind KindOf(Grid image) => ReferenceEquals(image, ArtA) ? _kindA : _kindB;

    private void ArtLayer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        Fit(ArtA);
        Fit(ArtB);
        if (_start is not null) FitStart();
    }

    /// <summary>
    /// How strong the dark at the bottom and the game's colors in it are. A banner needs both: it ends halfway down, and
    /// the rest of the screen is made of them. A picture that fills the screen is there to be seen, so it only gets as
    /// much as the text on it needs (white on a white picture stays readable, with the shade from the left).
    /// </summary>
    private const float FullShade = 0.35f, FullWash = 0.45f;

    /// <summary>Changes as long as the picture takes to fade in (<paramref name="over"/>), so the bottom of the screen
    /// comes with the rest of it.</summary>
    private void ShadeFor(bool full, TimeSpan over)
    {
        if (ShadeUnder.OpacityTransition?.Duration != over) ShadeUnder.OpacityTransition = new ScalarTransition { Duration = over };
        if (WashLayer.OpacityTransition?.Duration != over) WashLayer.OpacityTransition = new ScalarTransition { Duration = over };
        _shadeFull = full;
        ShadeUnder.Opacity = !full ? 1 : _pageGame is null ? FullShade : PageShade;
        WashLayer.Opacity = !full ? 1 : _pageGame is null ? FullWash : PageWash;
    }

    private async void Reveal(Grid image)
    {
        var height = Fit(image);
        var frame = FrameOf(image);
        ShadeFor(full: height >= ArtLayer.ActualHeight, frame.OpacityTransition?.Duration ?? QuickFade);
        var ticket = _revealTicket;
        frame.Opacity = 1;
        // The one before stays whole under the new one until it is covered, so the screen never dips darker
        // halfway through, then goes.
        var under = FrameOf(Other(image));
        if (Animate)
        {
            // It settles from a touch larger, like a camera finishing a push in: a scene slowly, over its long fade.
            var scene = KindOf(image) == Kind.Scene;
            frame.CenterPoint = new Vector3((float)ArtLayer.ActualWidth / 2, (float)height / 2, 0);
            var settle = _c.CreateVector3KeyFrameAnimation();
            settle.InsertKeyFrame(0, scene ? new Vector3(1.035f, 1.035f, 1) : new Vector3(1.04f, 1.04f, 1));
            settle.InsertKeyFrame(1, Vector3.One, EaseOut);
            settle.Duration = TimeSpan.FromMilliseconds(scene ? 2000 : 1600);
            settle.Target = "Scale";
            frame.StartAnimation(settle);
        }
        await Task.Delay((frame.OpacityTransition?.Duration ?? QuickFade) + TimeSpan.FromMilliseconds(60));
        if (ticket != _revealTicket) return; // another picture came meanwhile and has taken over
        under.OpacityTransition = null;
        under.Opacity = 0;
        TakeOff(Other(image));
    }

    /// <summary>
    /// A banner wider than the screen (about 3 to 1) spans its width at the top and fades out below (drawn that way
    /// already: Services/SharpPicture.cs). A scene, or art as tall as the screen, fills it, and only its lowest part is
    /// shaded, so the picture still leads. Returns the art's height on screen.
    /// </summary>
    private double Fit(Grid image) => FitPicture(image, FrameOf(image));

    private double FitPicture(Grid image, Grid frame)
    {
        var height = ArtLayer.ActualHeight;
        if (PictureOn(image) is not { } picture || height <= 0) return height;
        var wide = picture.Foot < 1;
        var shown = picture.Foot * height;

        _drawn[image].Size = new Vector2((float)ArtLayer.ActualWidth, (float)(picture.Foot * picture.Pixels.Height * ArtLayer.ActualWidth / picture.Pixels.Width));
        // A banner's frame still fills the screen, dark under the banner, so as it fades in it covers the picture
        // before it whole. Ending at the banner's foot, it showed the new picture's top over the old one's bottom
        // until the fade was done, and then the bottom changed.
        frame.VerticalAlignment = VerticalAlignment.Stretch;
        frame.Background = wide ? Stage.Background : null;
        if (frame.Children.Count > 1 && frame.Children[1] is FrameworkElement fade) // the fade into the dark below
        {
            fade.Opacity = wide ? 1 : 0;
            fade.VerticalAlignment = VerticalAlignment.Top;
            fade.Height = wide ? shown : double.NaN;
        }
        return shown;
    }

    // ---------- Music: the focused game's own, else the launcher's theme ----------
    // Picked once the row has rested on a game for a moment, so moving along the row doesn't start and stop
    // pieces; between two games without music of their own the theme just carries on. The library is the
    // theme's. Quiet while a game starts or runs, while the window is behind another (Services/ConsoleMusic.cs), while
    // another app plays music (ConsoleView.Now.cs), and once nobody has been there for a while: to Windows it is sound
    // playing, which keeps the PC from going to sleep the way it is set up to (ConsoleView.Idle.cs).

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _musicWait;
    private int _musicTicket;

    private void PickMusicSoon(int ms = 700)
    {
        if (_musicWait is null)
        {
            _musicWait = DispatcherQueue.CreateTimer();
            _musicWait.IsRepeating = false;
            _musicWait.Tick += (_, _) => PickMusic();
        }
        _musicWait.Interval = TimeSpan.FromMilliseconds(ms);
        _musicWait.Stop();
        _musicWait.Start();
    }

    private bool MayPlayMusic =>
        PcControls.Settings.Music && _awake && !_introOn && !_sleepSoon && !_musicRests && _running is null && _othersPlay == false && Visibility == Visibility.Visible;

    private async void PickMusic()
    {
        if (!MayPlayMusic) return;
        var ticket = ++_musicTicket;
        var game = _pageGame ?? (_library ? null : FocusedShelfGame);
        var looking = game is null ? Task.FromResult<Services.Sounds.GameTrack?>(null) : GameMusic.TrackAsync(game);
        if (await Task.WhenAny(looking, Task.Delay(600)) != looking && ticket == _musicTicket && MayPlayMusic)
            ConsoleMusic.Play(null); // the first look through a large game takes seconds: not to the last game's music
        var track = await looking;
        if (ticket != _musicTicket || !MayPlayMusic) return;
        ConsoleMusic.Play(track);
    }

    private void StopMusic(double seconds)
    {
        _musicTicket++;
        _musicWait?.Stop();
        ConsoleMusic.Stop(seconds);
    }

    /// <summary>Back in front: the slideshow and the music pick up.</summary>
    private void Wake()
    {
        if (_awake) return;
        _awake = true;
        RefreshSlideshow();
        PickMusicSoon(350);
        FollowPc();
        WatchIdle();
    }

    /// <summary>A game is starting or the window went behind another: everything holds still and goes quiet.</summary>
    private void Sleep(double fade)
    {
        _awake = false;
        _othersPlay = null; // looked at afresh the next time
        StopIdle();
        RefreshSlideshow();
        StopMusic(fade);
        FollowPc();
    }

    // ---------- Colors: the game's palette in the shade, and Play in its color ----------

    private ContainerVisual? _washRoot;
    private ContainerVisual? _washNow;
    private string? _washKey;

    private async void ShowWash(Game? game)
    {
        var source = game?.CoverPath ?? game?.HeroPath;
        var key = game is null ? "library" : source ?? "tile:" + game.Id;
        if (key == _washKey) return;
        _washKey = key;
        uint[]? colors = game is null ? null : source is null ? TilePalette.Colors(game.Id) : await Palette.ForAsync(source);
        if (key != _washKey) return; // moved on while the colors were read
        TintPlay(colors?[0]);

        if (_washRoot is null)
        {
            _washRoot = _c.CreateContainerVisual();
            _washRoot.RelativeSizeAdjustment = Vector2.One;
            ElementCompositionPreview.SetElementChildVisual(WashLayer, _washRoot);
        }
        var old = _washNow;
        var wash = colors is null ? null : MakeWash(colors);
        _washNow = wash;
        if (wash is not null)
        {
            wash.Opacity = 0;
            _washRoot.Children.InsertAtTop(wash);
            Fade(wash, 1, 380);
        }
        if (old is not null)
        {
            Fade(old, 0, 380);
            await Task.Delay(420);
            _washRoot.Children.Remove(old);
            old.Dispose();
        }
    }

    /// <summary>Three soft pools: the main color under the name at the bottom left, the others at the bottom
    /// right and top left, leaving the art's middle clear.</summary>
    private ContainerVisual MakeWash(uint[] colors)
    {
        (Vector2 Center, Vector2 Radius, float Strength)[] pools =
        [
            (new(0.06f, 1.02f), new(0.78f, 0.9f), 0.52f),
            (new(0.96f, 1.08f), new(0.5f, 0.55f), 0.34f),
            (new(-0.02f, -0.06f), new(0.42f, 0.48f), 0.3f),
        ];
        (float At, float Share)[] falloff = [(0f, 1f), (0.35f, 0.9f), (0.58f, 0.6f), (0.78f, 0.26f), (0.9f, 0.08f), (1f, 0f)];
        var root = _c.CreateContainerVisual();
        root.RelativeSizeAdjustment = Vector2.One;
        for (var i = 0; i < 3 && i < colors.Length; i++)
        {
            var (center, radius, strength) = pools[i];
            var argb = colors[i];
            var brush = _c.CreateRadialGradientBrush();
            brush.MappingMode = CompositionMappingMode.Relative;
            brush.EllipseCenter = center;
            brush.EllipseRadius = radius;
            foreach (var (at, share) in falloff)
                brush.ColorStops.Add(_c.CreateColorGradientStop(at, Windows.UI.Color.FromArgb((byte)(255 * strength * share), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb)));
            var sprite = _c.CreateSpriteVisual();
            sprite.RelativeSizeAdjustment = Vector2.One;
            sprite.Brush = brush;
            root.Children.InsertAtTop(sprite);
        }
        return root;
    }

    private void Fade(Visual visual, float to, int ms)
    {
        var fade = _c.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(1, to, EaseOut);
        fade.Duration = TimeSpan.FromMilliseconds(ms);
        visual.StartAnimation("Opacity", fade);
    }

    /// <summary>Play in a light shade of the game's main color with a deep shade of it for the label (the
    /// desktop's rule, Services/PlayColor.cs); near white when there is no color to go by. At once: the
    /// controller moves it, and controller moves don't animate colors.</summary>
    private void TintPlay(uint? main)
    {
        var set = main is { } argb ? PlayColor.For(argb) : PlayColor.For(0xFFE8ECF2);
        void Put(string key, Windows.UI.Color color)
        {
            if (PlayButton.Resources.TryGetValue(key, out var value) && value is SolidColorBrush brush) brush.Color = color;
        }
        Put("ButtonBackground", set.Fill);
        Put("ButtonBackgroundPointerOver", set.Hover);
        Put("ButtonBackgroundPressed", set.Pressed);
        Put("ButtonForeground", set.Text);
        Put("ButtonForegroundPointerOver", set.Text);
        Put("ButtonForegroundPressed", set.Text);
    }
}
