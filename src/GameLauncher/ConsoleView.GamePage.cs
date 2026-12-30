using System.Numerics;
using GameLauncher.Models;
using GameLauncher.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GameLauncher;

/// <summary>
/// A game's own page: X on a game in the row or in the library, Down from Play, or More after it. The game keeps the whole
/// screen, its logo and Play move up from where they were on Home, and under them is what can be set for this game, one tile
/// each. Everything set here is saved the way the desktop's Edit and Game settings save it (MainWindow.GamePage.cs).
/// The tiles are <see cref="GamePageRow"/>s: <see cref="AddGamePageRow"/> adds one.
/// Made the first time it opens. Changing the pictures is a page of its own over it (ConsoleView.Pictures.cs).
/// </summary>
public sealed partial class ConsoleView
{
    // From the bottom of the 1080 high canvas: the tiles, Play, what is known about the game, its logo.
    private const double TilesBottom = 84, TileHigh = 132, PagePlayBottom = 256, StatsBottom = 362, PageMarkBottom = 460;
    private const double WidestTile = 234, TileGap = 14;
    /// <summary>How strong the shade and the colors are over a picture that fills the screen: more than on Home (FullShade and
    /// FullWash), since here there is text over the middle of it too.</summary>
    private const float PageShade = 0.8f, PageWash = 0.6f;

    /// <summary>One tile of the page.</summary>
    private sealed class GamePageRow
    {
        public required Func<Game, string> Glyph { get; init; }
        public required string Text { get; init; }
        public required Func<Game, string?> Value { get; init; }
        public required Func<Game, bool> Shown { get; init; }
        public required Action<Game> Act { get; init; }
        public Func<Game, bool>? Blocked { get; init; }

        // On screen, once the page was made
        public Border? Part;
        public FrameworkElement? Icon;
        public TextBlock? Label, Says;
    }

    private enum PageZone { Back, Play, Tiles }

    private readonly List<GamePageRow> _pageRows = [];
    private Overlay? _page;
    private Game? _pageGame; // the game whose page is open
    private PageZone _pageZone;
    private int _pageTile;
    private int _pageTicket;
    private bool _shadeFull; // a picture fills the screen (ShadeFor)
    private bool _pageFolder, _pageFps; // looked up when the page opens: Turbo and the counter can work for this game

    private Grid? _pageRoot, _pageMark, _pagePlayPart;
    private Image? _pageLogo;
    private TextBlock? _pageTitle, _pagePlayText, _pagePlayed, _pageLast, _pageStore;
    private FontIcon? _pagePlayIcon;
    private Border? _pageBack, _pagePlay, _pagePlayRing;
    private StackPanel? _pageStats, _pagePlayedPart, _pageTiles;

    private void SetUpGamePage()
    {
        AddInfoAction("\uE712", "More", iconOnly: false, _ => true, OpenGamePage);
        LibraryGrid.RightTapped += (_, e) =>
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is not Game game) return;
            e.Handled = true;
            _gridIndex = Math.Max(0, _libraryGames.IndexOf(game));
            OpenGamePage(game);
        };

        AddGamePageRow(_ => "\uE711", "Close game", _ => "Playing now", g => IsRunning(g) && !_closing, g => AskToClose(g, then: null));
        AddGamePageRow(_ => TrophyGlyph, "Achievements", AchievementsLine, g => AchievementsLine(g) is not null, g => OpenAchievements(g));
        AddGamePageRow(g => g.Favorite ? "\uE735" : "\uE734", "Favorite", g => g.Favorite ? "On" : "Off", _ => true, g =>
        {
            _host.SetFavorite(g, !g.Favorite);
            Flipped();
        });
        AddGamePageRow(_ => "\uE7FC", "Turbo", g => OwnSetting(g.UseTurbo, _host.ConsoleTurbo), _ => _pageFolder, g =>
        {
            _host.SetTurboFor(g, NextSetting(g.UseTurbo));
            Flipped();
        });
        AddGamePageRow(_ => "\uEC4A", "FPS counter", g => OwnSetting(g.ShowFps, FrameRate.Settings.On), _ => _pageFolder, g =>
        {
            _host.SetFpsFor(g, NextSetting(g.ShowFps));
            Flipped();
        }, blocked: g => !_pageFps && g.ShowFps is null && !FrameRate.Settings.On); // needs a permission given on the desktop
        AddGamePageRow(_ => "\uE8B9", "Pictures", _ => "Change", _ => true, OpenPictures);
        AddGamePageRow(_ => "\uED1A", "Hide", _ => "From library", _ => true, AskToHide);

        _settingsMenu.Add(new MenuRow("\uED1A", "Hidden games") { Opens = _hiddenMenu, Shown = () => _host.HiddenGames.Count > 0 });
        _hiddenMenu.Opening = ListHidden;
    }

    /// <summary>Adds a tile to the page, after the ones that are there.</summary>
    /// <param name="value">What it says under its name now, or null for nothing.</param>
    /// <param name="shown">Whether this game has it (asked whenever the page is refreshed).</param>
    /// <param name="act">A on it. The page is refreshed after it.</param>
    /// <param name="blocked">Greyed out for this game: A only gives the thud.</param>
    private void AddGamePageRow(Func<Game, string> glyph, string text, Func<Game, string?> value, Func<Game, bool> shown, Action<Game> act,
                                Func<Game, bool>? blocked = null) =>
        _pageRows.Add(new GamePageRow { Glyph = glyph, Text = text, Value = value, Shown = shown, Act = act, Blocked = blocked });

    private void AddGamePageRow(string glyph, string text, Func<Game, string?> value, Func<Game, bool> shown, Action<Game> act) =>
        AddGamePageRow(_ => glyph, text, value, shown, act);

    private static string OwnSetting(bool? own, bool others) => own switch
    {
        null => others ? "Default (on)" : "Default (off)", // the words in Game settings on the desktop
        true => "Always on",
        false => "Always off",
    };

    private static bool? NextSetting(bool? own) => own switch { null => true, true => false, false => null };

    private static void Flipped() => UiSound.Play(UiSound.Kind.Toggle);

    /// <summary>What Play is called on the page now.</summary>
    private (string Glyph, string Text) PagePlayWords(Game game) =>
        !IsRunning(game) ? ("\uF5B0", "Play") : _closing ? ("", "Closing") : ("\uF5B0", "Resume");

    /// <summary>Play on the page was pressed. The one way there, so what it does can be changed in one place.</summary>
    private void PlayFromPage(Game game) => Play(game, _pagePlay);

    /// <summary>Where this game's logo is on screen now, for the loading screen to carry on from. Null when it isn't.</summary>
    private FrameworkElement? MarkOnScreen(Game game) =>
        _pageGame is { } open ? open.Id == game.Id ? _pageMark : null
        : !_library && FocusedShelfGame?.Id == game.Id ? InfoMark : null;

    // ---------- Opening and closing ----------

    private void OpenGamePage(Game game)
    {
        if (_pageGame is not null || _start is not null) return;
        if (_pageRoot is null) MakeGamePage(game);
        _page ??= new Overlay("Game", GamePageInput, CloseGamePage);
        _pageGame = game;
        OpenOverlay(_page);
        (_pageZone, _pageTile) = (PageZone.Play, 0);
        LookUpGame();
        RefreshGamePage();

        // On Home the logo and Play are on screen already: they move up to make room. From the library it all rises in.
        var glide = !_library && FocusedShelfGame?.Id == game.Id;
        var ticket = ++_pageTicket;
        _pageRoot!.Visibility = Visibility.Visible;
        SetUnderPage(shown: false, instant: false);
        if (glide)
        {
            Info.Opacity = 0;
            Glide(_pageMark!, HomeMarkDown, 0, 460);
            Glide(_pagePlayPart!, HomePlayDown, 0, 460);
        }
        else
        {
            Slide(_pageMark!, new Vector3(0, 40, 0), show: true);
            Slide(_pagePlayPart!, new Vector3(0, 48, 0), show: true);
        }
        Slide(_pageTiles!, new Vector3(0, 72, 0), show: true);
        FadeElement(_pageBack!, show: true);

        ShadeFor(_shadeFull, TimeSpan.FromMilliseconds(260));
        ShowArt(game, immediate: true);
        ShowWash(game);
        RefreshSlideshow();
        if (_library) PickMusicSoon();
        UiSound.Play(UiSound.Kind.Open);
        ShowPlayed(game, ticket, after: glide ? 170 : 0); // once the logo is past the line
    }

    /// <summary>How far under its place on the page the logo is on Home, and Play. From the layout, so it fits any name.</summary>
    private float HomeMarkDown => (float)(InfoMark.TransformToVisual(Design).TransformPoint(default).Y - (1080 - PageMarkBottom - InfoMark.Height));
    private float HomePlayDown => (float)(PlayButton.TransformToVisual(Design).TransformPoint(default).Y - (1080 - PagePlayBottom - PlayButton.Height));

    /// <summary>The overlay's Close: called by CloseOverlay, also when the game is gone.</summary>
    private async void CloseGamePage(bool instant)
    {
        var game = _pageGame;
        _pageGame = null;
        var ticket = ++_pageTicket;
        SetUnderPage(shown: true, instant);
        ShadeFor(_shadeFull, TimeSpan.FromMilliseconds(220));
        ShowFocusedGame(immediate: true); // the screen is the row's game again
        RefreshSlideshow();
        PickMusicSoon();
        if (!instant)
        {
            var glide = Animate && !_library && FocusedShelfGame?.Id == game?.Id;
            FadeElement(_pageTiles!, show: false);
            FadeElement(_pageBack!, show: false);
            HideStats(); // the logo is about to pass over it
            _pagePlayRing!.Opacity = 0;
            if (glide)
            {
                Info.Opacity = 0; // until the page's own logo and Play are back in its place
                Glide(_pageMark!, 0, HomeMarkDown, 300);
                Glide(_pagePlayPart!, 0, HomePlayDown, 300);
                await Task.Delay(300);
            }
            else
            {
                FadeElement(_pageMark!, show: false);
                FadeElement(_pagePlayPart!, show: false);
                await Task.Delay(170);
            }
            if (ticket != _pageTicket) return; // open again
            if (glide)
            {
                foreach (var action in ShownInfoActions) FadeElement(action.Part, show: true);
                if (InfoMeta.Parent is UIElement meta) FadeElement(meta, show: true);
            }
        }
        Info.Opacity = 1;
        HideStats();
        _pageRoot!.Visibility = Visibility.Collapsed;
    }

    private void HideStats() => (_pageStats!.OpacityTransition, _pageStats.Opacity) = (null, 0);

    /// <summary>Home or the library, which stay as they are under the page, only out of sight.</summary>
    private void SetUnderPage(bool shown, bool instant)
    {
        foreach (var part in new UIElement[] { _library ? LibraryPage : HomePage, Tabs, BarButtons })
        {
            part.OpacityTransition = instant ? null : new ScalarTransition { Duration = TimeSpan.FromMilliseconds(shown ? 220 : 150) };
            part.Opacity = shown ? 1 : 0;
            part.IsHitTestVisible = shown;
        }
        Info.Opacity = 1;
        LibraryShade.Opacity = shown ? Dimmed : 0;
    }

    /// <summary>A part that is on screen already moves up or down to its new place.</summary>
    private void Glide(UIElement element, float from, float to, int ms)
    {
        var seen = _c.CreateScalarKeyFrameAnimation(); // whole at once, however it was left
        seen.InsertKeyFrame(0, 1);
        seen.InsertKeyFrame(1, 1);
        seen.Duration = TimeSpan.FromMilliseconds(1);
        seen.Target = "Opacity";
        element.StartAnimation(seen);
        var move = _c.CreateVector3KeyFrameAnimation();
        move.InsertKeyFrame(0, new Vector3(0, Animate ? from : to, 0));
        move.InsertKeyFrame(1, new Vector3(0, to, 0), EaseOut);
        move.Duration = TimeSpan.FromMilliseconds(ms);
        move.Target = "Translation";
        element.StartAnimation(move);
    }

    /// <summary>The library changed (a scan, a game played or hidden): the page goes on with the game's new copy, or closes
    /// when it is gone.</summary>
    private void GamePageFollows()
    {
        if (_pageGame is not { } open) return;
        if (_host.ConsoleGames.FirstOrDefault(g => g.Id == open.Id) is { } game)
        {
            _pageGame = game;
            LookUpGame();
            RefreshGamePage();
            ShowPlayed(game, _pageTicket);
            return;
        }
        if (_pictures is not null) CloseOverlay(_pictures, instant: true);
        CloseOverlay(_page!);
    }

    /// <summary>Whether Turbo and the FPS counter can work for this game at all.</summary>
    private void LookUpGame()
    {
        _pageFolder = Turbo.GameFolder(_pageGame!) is not null;
        _pageFps = FrameRate.HasAccess();
    }

    /// <summary>How long it was played is read from files, so it comes a moment later: the line with it fades in once it is
    /// there, and nothing on it moves.</summary>
    private async void ShowPlayed(Game game, int ticket, int after = 0)
    {
        var played = Task.Run(() => Playtime.Text(Playtime.Of(game)));
        await Task.Delay(after);
        var text = await played;
        if (ticket != _pageTicket || _pageGame?.Id != game.Id) return;
        _pagePlayed!.Text = text ?? "";
        _pagePlayedPart!.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        _pageStats!.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(200) };
        _pageStats.Opacity = 1;
    }

    // ---------- What is on it ----------

    private void MakeGamePage(Game first)
    {
        _pageRoot = new Grid { Visibility = Visibility.Collapsed };

        _pageBack = RoundBack(() => CloseOverlay(_page!));
        _pageBack.Margin = new Thickness(96, 46, 0, 0);
        _pageRoot.Children.Add(_pageBack);

        // The logo, or the name set like one: as on Home, so it can take over from there
        _pageLogo = new Image
        {
            MaxWidth = 620, MaxHeight = 200, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        _pageLogo.ImageFailed += (_, _) => (_pageLogo.Visibility, _pageTitle!.Visibility) = (Visibility.Collapsed, Visibility.Visible);
        _pageTitle = new TextBlock
        {
            FontSize = 84, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontStretch = Windows.UI.Text.FontStretch.Condensed, LineHeight = 80,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight, MaxLines = 2, TextWrapping = TextWrapping.Wrap, MaxWidth = 1000,
            VerticalAlignment = VerticalAlignment.Bottom, Foreground = White, IsTextScaleFactorEnabled = false,
        };
        _pageMark = new Grid { Height = 200, MinWidth = 200, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(96, 0, 0, PageMarkBottom) };
        _pageMark.Children.Add(_pageLogo);
        _pageMark.Children.Add(_pageTitle);
        _pageRoot.Children.Add(_pageMark);

        // Hours played, last played, store
        _pageStats = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 56, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(96, 0, 0, StatsBottom), Opacity = 0,
        };
        (_pagePlayedPart, _pagePlayed) = Stat("TIME PLAYED");
        (var last, _pageLast) = Stat("LAST PLAYED");
        (var store, _pageStore) = Stat("STORE");
        foreach (var stat in new[] { _pagePlayedPart, last, store }) _pageStats.Children.Add(stat);
        _pageRoot.Children.Add(_pageStats);

        // Play, in the game's color: the very brushes of Home's Play, so TintPlay colors both
        _pagePlayIcon = new FontIcon { FontSize = 20, Foreground = (Brush)PlayButton.Resources["ButtonForeground"], IsTextScaleFactorEnabled = false };
        _pagePlayText = PageWords("", 25, strong: true);
        _pagePlayText.Foreground = (Brush)PlayButton.Resources["ButtonForeground"];
        var inside = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center };
        inside.Children.Add(_pagePlayIcon);
        inside.Children.Add(_pagePlayText);
        _pagePlay = new Border
        {
            MinWidth = 232, Height = 64, Padding = new Thickness(38, 0, 44, 0), CornerRadius = new CornerRadius(32), Child = inside,
            Background = (Brush)PlayButton.Resources["ButtonBackground"], CenterPoint = new Vector3(116, 32, 0),
        };
        _pagePlay.PointerEntered += (_, _) => _pagePlay.Background = (Brush)PlayButton.Resources["ButtonBackgroundPointerOver"];
        _pagePlay.PointerExited += (_, _) => _pagePlay.Background = (Brush)PlayButton.Resources["ButtonBackground"];
        Clickable(_pagePlay, () => { _pageZone = PageZone.Play; RefreshPageFocus(); PressPage(); });
        _pagePlayRing = new Border
        {
            Margin = new Thickness(-7), CornerRadius = new CornerRadius(39), BorderThickness = new Thickness(3), BorderBrush = White,
            IsHitTestVisible = false, OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(140) },
        };
        _pagePlayPart = new Grid { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(96, 0, 0, PagePlayBottom) };
        _pagePlayPart.Children.Add(_pagePlayRing);
        _pagePlayPart.Children.Add(_pagePlay);
        _pageRoot.Children.Add(_pagePlayPart);

        _pageTiles = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = TileGap, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(96, 0, 0, TilesBottom),
        };
        foreach (var row in _pageRows) _pageTiles.Children.Add(MakePageTile(row, first));
        _pageRoot.Children.Add(_pageTiles);
        PageLayer.Children.Add(_pageRoot);
    }

    private Border MakePageTile(GamePageRow row, Game first)
    {
        row.Icon = MakeIcon(row.Glyph(first), 25);
        (row.Icon.HorizontalAlignment, row.Icon.VerticalAlignment) = (HorizontalAlignment.Left, VerticalAlignment.Top);
        row.Label = PageWords(row.Text, 25, strong: true);
        row.Says = PageWords("", 22);
        var text = new StackPanel { Spacing = 12, VerticalAlignment = VerticalAlignment.Bottom };
        text.Children.Add(row.Label);
        text.Children.Add(row.Says);
        var inside = new Grid();
        inside.Children.Add(row.Icon);
        inside.Children.Add(text);
        row.Part = new Border
        {
            Height = TileHigh, Padding = new Thickness(20, 20, 16, 20), CornerRadius = new CornerRadius(22), Background = Glass, Child = inside,
        };
        Clickable(row.Part, () =>
        {
            _pageZone = PageZone.Tiles;
            _pageTile = ShownPageRows.IndexOf(row);
            RefreshPageFocus();
            PressPage();
        });
        return row.Part;
    }

    private static (StackPanel, TextBlock) Stat(string name)
    {
        var label = PageWords(name, 19, strong: true, opacity: 0.72);
        label.CharacterSpacing = 100;
        var value = PageWords("", 29, strong: true);
        var part = new StackPanel { Spacing = 14 };
        part.Children.Add(label);
        part.Children.Add(value);
        return (part, value);
    }

    private static TextBlock PageWords(string text, double size, bool strong = false, double opacity = 1) => new()
    {
        Text = text, FontSize = size, Opacity = opacity, Foreground = White, TextLineBounds = TextLineBounds.Tight, VerticalAlignment = VerticalAlignment.Center,
        FontWeight = strong ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
        FontStretch = strong && size > 20 ? Windows.UI.Text.FontStretch.SemiCondensed : Windows.UI.Text.FontStretch.Normal,
        IsTextScaleFactorEnabled = false,
    };

    /// <summary>A round button like the ones in the top bar, where Home and Library were: one step back, for the mouse.</summary>
    private Border RoundBack(Action back)
    {
        var button = new Border
        {
            Width = 52, Height = 52, CornerRadius = new CornerRadius(26), HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top, Background = DarkGlass, BorderThickness = new Thickness(1), BorderBrush = GlassEdge,
            Child = new FontIcon { Glyph = "\uE72B", FontSize = 20, Foreground = White, IsTextScaleFactorEnabled = false },
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Back");
        Clickable(button, () => { UiSound.Play(UiSound.Kind.Back); back(); });
        return button;
    }

    /// <summary>A small dark disc with a white sign in it, in the corner of a cover: seen on any of them, louder than none.</summary>
    private static Border CornerMark(string glyph, double size, double margin) => new()
    {
        Width = size, Height = size, Margin = new Thickness(margin), CornerRadius = new CornerRadius(size / 2),
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false,
        Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xA6, 0x10, 0x12, 0x16)),
        Child = new FontIcon { Glyph = glyph, FontSize = Math.Round(size * 0.46), Foreground = White, IsTextScaleFactorEnabled = false },
    };

    private List<GamePageRow> ShownPageRows => _pageRows.Where(r => r.Part?.Visibility == Visibility.Visible).ToList();

    /// <summary>Everything on the page, read again from the game. Also for something that changed outside it.</summary>
    private void RefreshGamePage()
    {
        if (_pageGame is not { } game || _pageRoot is null) return;
        var logo = game.LogoPath is not null ? game.Logo : null;
        if (!ReferenceEquals(_pageLogo!.Source, logo)) _pageLogo.Source = logo;
        _pageLogo.Visibility = logo is null ? Visibility.Collapsed : Visibility.Visible;
        _pageTitle!.Visibility = logo is null ? Visibility.Visible : Visibility.Collapsed;
        _pageTitle.Text = game.CoverTitle;

        var last = IsRunning(game) ? "Playing now" : game.LastPlayedText.Replace("Played ", "", StringComparison.Ordinal);
        _pageLast!.Text = last.Length == 0 ? "Not yet" : char.ToUpper(last[0], System.Globalization.CultureInfo.CurrentCulture) + last[1..];
        _pageStore!.Text = game.IsAdded ? "Added by you" : game.Source;
        (_pagePlayIcon!.Glyph, _pagePlayText!.Text) = PagePlayWords(game);
        _pagePlayIcon.Visibility = _pagePlayIcon.Glyph.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_pagePlay!, $"{_pagePlayText.Text} {game.Name}");

        foreach (var row in _pageRows)
        {
            row.Part!.Visibility = row.Shown(game) ? Visibility.Visible : Visibility.Collapsed;
            if (row.Part.Visibility == Visibility.Collapsed) continue;
            var value = row.Value(game);
            if (row.Icon is FontIcon icon) icon.Glyph = row.Glyph(game);
            row.Says!.Text = value ?? "";
            row.Part.Opacity = row.Blocked is { } blocked && blocked(game) ? 0.5 : 1;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row.Part, value is null ? row.Text : $"{row.Text}, {value}");
        }
        // As wide as they like, or as fits next to each other.
        var shown = ShownPageRows;
        var width = Math.Min(WidestTile, Math.Floor((Design.Width - 192 - TileGap * (shown.Count - 1)) / Math.Max(1, shown.Count)));
        foreach (var row in shown) (row.Part!.Width, row.Part.CenterPoint) = (width, new Vector3((float)width / 2, (float)TileHigh / 2, 0));
        _pageTile = Math.Clamp(_pageTile, 0, Math.Max(0, shown.Count - 1));
        RefreshPageFocus();
    }

    private void RefreshPageFocus()
    {
        _pageBack!.Background = _pageZone == PageZone.Back ? White : DarkGlass;
        if (_pageBack.Child is FontIcon back) back.Foreground = _pageZone == PageZone.Back ? Ink : White;
        _pagePlayRing!.Opacity = _pageZone == PageZone.Play ? 1 : 0;
        var shown = ShownPageRows;
        for (var i = 0; i < shown.Count; i++)
        {
            var focused = _pageZone == PageZone.Tiles && i == _pageTile;
            shown[i].Part!.Background = focused ? White : Glass;
            Tint(shown[i].Icon!, focused ? Ink : White);
            shown[i].Label!.Foreground = shown[i].Says!.Foreground = focused ? Ink : White;
            shown[i].Says!.Opacity = 0.7;
        }
    }

    // ---------- Input ----------

    private void GamePageInput(Pad pad)
    {
        var zone = _pageZone;
        switch (pad)
        {
            case Pad.B:
                UiSound.Play(UiSound.Kind.Back);
                CloseOverlay(_page!);
                return;
            case Pad.A: PressPage(); return;
            case Pad.Up when zone != PageZone.Back: _pageZone = zone == PageZone.Tiles ? PageZone.Play : PageZone.Back; break;
            case Pad.Down when zone == PageZone.Back: _pageZone = PageZone.Play; break;
            case Pad.Down when zone == PageZone.Play && ShownPageRows.Count > 0: _pageZone = PageZone.Tiles; break;
            case Pad.Left when zone == PageZone.Tiles && _pageTile > 0: _pageTile--; break;
            case Pad.Right when zone == PageZone.Tiles && _pageTile < ShownPageRows.Count - 1: _pageTile++; break;
            case Pad.Up or Pad.Down or Pad.Left or Pad.Right: UiSound.Play(UiSound.Kind.Bump); return;
            default: return;
        }
        RefreshPageFocus();
        UiSound.Play(UiSound.Kind.Move);
    }

    private void PressPage()
    {
        if (_pageGame is not { } game) return;
        switch (_pageZone)
        {
            case PageZone.Back: UiSound.Play(UiSound.Kind.Back); CloseOverlay(_page!); return;
            case PageZone.Play: PlayFromPage(game); return;
        }
        if (ShownPageRows.ElementAtOrDefault(_pageTile) is not { } row) return;
        if (row.Blocked is { } blocked && blocked(game)) { UiSound.Play(UiSound.Kind.Bump); return; }
        Pulse(row.Part!);
        row.Act(game);
        RefreshGamePage();
    }

    // ---------- Hiding a game, and bringing it back (Settings in the quick menu) ----------

    private readonly MenuPage _hiddenMenu = new("Hidden games");

    private void AskToHide(Game game) =>
        Ask($"Hide {game.Name}", "You can bring it back from Settings in the quick menu", "Hide", () => _host.SetHidden(game, true));

    private void ListHidden()
    {
        _hiddenMenu.Rows.Clear();
        foreach (var game in _host.HiddenGames)
            _hiddenMenu.Add(new MenuRow("", $"Show {game.Name} again") { Height = RowHighTwo, Custom = () => HiddenRow(game), Act = () => ShowAgain(game) });
    }

    private static (FrameworkElement, Action<bool>) HiddenRow(Game game)
    {
        var line = new Grid { ColumnSpacing = 18, VerticalAlignment = VerticalAlignment.Center };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var cover = new Grid { Width = 42, Height = 62, CornerRadius = new CornerRadius(6), Background = game.TileBrush };
        cover.Children.Add(new Image { Source = game.Thumb, Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center });
        var name = new TextBlock
        {
            Text = game.Name, FontSize = 26, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxLines = 2,
            LineHeight = 30, IsTextScaleFactorEnabled = false,
        };
        var show = new TextBlock { Text = "Show", FontSize = 24, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false };
        Grid.SetColumn(name, 1);
        Grid.SetColumn(show, 2);
        foreach (var part in new FrameworkElement[] { cover, name, show }) line.Children.Add(part);
        return (line, focused => name.Foreground = show.Foreground = focused ? Ink : White);
    }

    private void ShowAgain(Game game)
    {
        _host.SetHidden(game, false);
        UiSound.Play(UiSound.Kind.Accept);
        var at = _menuIndex;
        if (_host.HiddenGames.Count == 0) _menuPath.RemoveAt(_menuPath.Count - 1); // the last one: back to Settings, which has no line for them now
        ShowMenuPage(_menuPath[^1]);
        if (_menuPath[^1] != _hiddenMenu) return;
        _menuIndex = Math.Min(at, _menuRows.Count - 1); // its lines are new ones: the one that came up in its place
        RefreshMenu();
        DispatcherQueue.TryEnqueue(BringRowIntoView);
    }
}
