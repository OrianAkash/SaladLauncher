using System.Globalization;
using System.Numerics;
using GameLauncher.Models;
using GameLauncher.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace GameLauncher;

/// <summary>
/// Achievements, from every store that keeps them on the PC (Services/Achievements.cs), in one place. Two pages over the page:
/// - All games (the quick menu's "Achievements"): the latest unlocks on top, then every game that has any with how far it is,
///   the one with the latest unlock first. Which store a game is from stands on its card, so it says itself whose are here.
/// - One game (from there, or the trophy after Play): how far it is, and the list.
/// Both are a <see cref="GlideList"/> under one ring. They are made when they open and gone when they close; what they show is
/// already in memory by then.
/// </summary>
public sealed partial class ConsoleView
{
    private const string TrophyGlyph = "trophy"; // drawn here (Trophy): Windows' icon font has none
    private const double Edge = 96;              // the page's margin at the left and right, like everywhere in console mode

    /// <summary>One of the two pages while it is open.</summary>
    private sealed class AchievementPage
    {
        public required Overlay Overlay { get; init; }
        public required Grid Root { get; init; }
        /// <summary>What comes up into place as it opens.</summary>
        public required Grid Moving { get; init; }
        public required GlideList List { get; init; }
        public required Border Back { get; init; }
        /// <summary>Shows what is known now, with the ring where it was.</summary>
        public required Action Refresh { get; init; }
    }

    private AchievementPage? _allGamesPage, _oneGamePage;

    private void BuildAchievements() =>
        AddInfoAction(TrophyGlyph, "Achievements", iconOnly: true, game => Achievements.Of(game.Id) is not null, game => OpenAchievements(game));

    // ---------- For the rest of console mode ----------

    /// <summary>"12 of 50", or null when nothing is known about this game's achievements. From memory, at once.</summary>
    private static string? AchievementsLine(Game game) => Achievements.Of(game.Id) is { } known ? CountText(known) : null;

    /// <summary>The page with a game's achievements, over whatever is open. Nothing happens for a game without any.</summary>
    /// <param name="at">The one the ring starts on (its key), else the first.</param>
    private void OpenAchievements(Game game, string? at = null)
    {
        if (Achievements.Of(game.Id) is not { } known) return;
        if (_oneGamePage is { } old) CloseOverlay(old.Overlay, instant: true);
        ShowAchievementPage(_oneGamePage = OneGamePage(game, at), page => { if (_oneGamePage == page) _oneGamePage = null; });
        ShowRates(known, _oneGamePage);
    }

    /// <summary>The page with all games, from the quick menu.</summary>
    private void OpenAllAchievements()
    {
        if (_allGamesPage is { } open) // under a game's page, with the menu over it: back to it
        {
            while (_overlays.Count > 0 && _overlays[^1] != open.Overlay) CloseOverlay(_overlays[^1]);
            return;
        }
        if (!Achievements.Known) AchievementsSoon(0); // pressed before they were ever read: it fills in a moment
        ShowAchievementPage(_allGamesPage = AllGamesPage(), page => { if (_allGamesPage == page) _allGamesPage = null; });
    }

    private int _achievementLooks;
    private bool _lookingForAchievements;

    /// <summary>
    /// Looks for new unlocks after so many milliseconds, once for each. A store writes its files when a game closes, or some
    /// seconds later when it has synced, so after a game that is a few times. Not while a game has the screen.
    /// </summary>
    private async void AchievementsSoon(params int[] waits)
    {
        if (_lookingForAchievements && waits.Length == 1 && Achievements.Known) return; // one is on its way already
        var look = ++_achievementLooks;
        _lookingForAchievements = true;
        foreach (var wait in waits)
        {
            if (wait > 0) await Task.Delay(wait);
            if (look != _achievementLooks) return;
            if (!_awake || Visibility != Visibility.Visible) break;
            var games = _host.ConsoleGames.Select(g => (g.Id, g.InstallDir)).ToList();
            if (!await Achievements.RefreshAsync(games)) continue;
            RefreshInfoActions();
            RefreshGamePage();
            _allGamesPage?.Refresh();
            _oneGamePage?.Refresh();
        }
        if (look == _achievementLooks) _lookingForAchievements = false;
    }

    /// <summary>How rare each is comes from the internet for Steam's: shown once it is here.</summary>
    private async void ShowRates(GameAchievements known, AchievementPage page)
    {
        if (await Achievements.RatesAsync(known) && _oneGamePage == page) page.List.Refill();
    }

    // ---------- Both pages ----------

    private AchievementPage MakeAchievementPage(string name, Game? backdrop, UIElement? beside, Func<GlideList> list, Action accept, Action refresh)
    {
        var glide = list();
        var root = new Grid();
        root.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle // a little past the screen's edges, where the canvas is scaled to fit
            { Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x08, 0x09, 0x0C)), Margin = new Thickness(-4) });
        if (backdrop?.HeroPath is { } hero && Uri.TryCreate(hero, UriKind.Absolute, out var picture)) root.Children.Add(Backdrop(picture));
        var moving = new Grid();
        if (beside is not null) moving.Children.Add(beside);
        moving.Children.Add(glide.Content);
        root.Children.Add(moving);

        // With the mouse there has to be something to press; the controller has B, so then it isn't there.
        var back = new Border
        {
            Width = 52, Height = 52, CornerRadius = new CornerRadius(26), Background = Glass, Margin = new Thickness(24, 46, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed,
            Child = new FontIcon { Glyph = "\uE72B", FontSize = 19, Foreground = White, IsTextScaleFactorEnabled = false },
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(back, "Back");
        root.Children.Add(back);

        AchievementPage? page = null;
        void Leave()
        {
            CloseOverlay(page!.Overlay);
            UiSound.Play(UiSound.Kind.Back);
        }
        Clickable(back, Leave);
        root.PointerMoved += (_, _) => back.Visibility = _cursorHidden ? Visibility.Collapsed : Visibility.Visible;
        root.PointerWheelChanged += (_, e) =>
        {
            e.Handled = true;
            glide.Wheel(e.GetCurrentPoint(root).Properties.MouseWheelDelta);
        };
        root.Tapped += (_, e) => e.Handled = true;

        void Input(Pad pad)
        {
            if (_padInUse) back.Visibility = Visibility.Collapsed;
            if (pad == Pad.B) Leave();
            else if (pad == Pad.A) accept();
            else if (pad is Pad.Up or Pad.Down or Pad.Left or Pad.Right or Pad.LB or Pad.RB or Pad.LT or Pad.RT)
                UiSound.Play(glide.Move(pad) ? UiSound.Kind.Move : UiSound.Kind.Bump);
        }
        return page = new AchievementPage
        {
            Root = root, Moving = moving, List = glide, Back = back, Refresh = refresh,
            Overlay = new Overlay(name, Input, instant => HideAchievementPage(page!, instant)),
        };
    }

    private readonly Dictionary<AchievementPage, Action<AchievementPage>> _pageGone = [];

    private void ShowAchievementPage(AchievementPage page, Action<AchievementPage> gone)
    {
        _pageGone[page] = gone;
        PageLayer.Children.Add(page.Root);
        OpenOverlay(page.Overlay);
        _sceneTimer?.Stop(); // nobody sees the pictures behind it change
        FadeElement(page.Root, show: true);
        if (Animate) Slide(page.Moving, new Vector3(0, 40, 0), show: true);
        UiSound.Play(UiSound.Kind.Accept);
    }

    private async void HideAchievementPage(AchievementPage page, bool instant)
    {
        if (_pageGone.Remove(page, out var gone)) gone(page);
        if (_pageGone.Count == 0) RefreshSlideshow();
        page.Root.IsHitTestVisible = false;
        if (!instant)
        {
            FadeElement(page.Root, show: false);
            await Task.Delay(170);
        }
        PageLayer.Children.Remove(page.Root);
        if (_pageGone.Count > 0) return;
        _icons.Clear();
        _ = Achievements.TrimIconsAsync();
    }

    /// <summary>The game's banner across the top, faint, melting into the page.</summary>
    private static Grid Backdrop(Uri picture)
    {
        var dark = Windows.UI.Color.FromArgb(0xFF, 0x08, 0x09, 0x0C);
        var backdrop = new Grid { VerticalAlignment = VerticalAlignment.Top, Height = 764, Margin = new Thickness(-4), IsHitTestVisible = false };
        backdrop.Children.Add(new Image
        {
            Source = new BitmapImage { DecodePixelWidth = 1280, UriSource = picture }, Stretch = Stretch.UniformToFill, Opacity = 0.24,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        });
        var fade = new LinearGradientBrush { StartPoint = new(0.5, 0), EndPoint = new(0.5, 1) };
        foreach (var (at, alpha) in new[] { (0.0, 0x30), (0.35, 0x50), (0.6, 0x99), (0.8, 0xE0), (0.96, 0xFF) })
            fade.GradientStops.Add(new GradientStop { Offset = at, Color = dark with { A = (byte)alpha } });
        backdrop.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Fill = fade, Margin = new Thickness(0, 0, 0, -4) }); // past the picture's last line
        return backdrop;
    }

    // ---------- All games ----------

    private const int LatestCards = 3;

    private AchievementPage AllGamesPage()
    {
        List<(Game Game, Achievement One)> latest = [];
        List<(Game Game, GameAchievements Known)> games = [];
        GlideList? glide = null;

        var title = Words("Achievements", 40, bold: true);
        var stores = Caps("");
        var latestLabel = Caps("LATEST");
        var gamesLabel = Caps("GAMES");
        var empty = Words("", 34, bold: true);

        void Open()
        {
            if (glide!.Index < latest.Count) OpenAchievements(latest[glide.Index].Game, latest[glide.Index].One.Key);
            else if (glide.Index - latest.Count < games.Count) OpenAchievements(games[glide.Index - latest.Count].Game);
        }

        void Refresh()
        {
            var on = glide!.Index - latest.Count is >= 0 and var row && row < games.Count ? games[row].Game.Id : null;
            var index = glide.Index;
            games = _host.ConsoleGames.Select(g => (Game: g, Known: Achievements.Of(g.Id)!)).Where(g => g.Known is not null)
                         .OrderByDescending(g => g.Known.Latest ?? DateTime.MinValue).ToList(); // those with none keep the order they were played in
            latest = games.SelectMany(g => g.Known.All.Where(a => a.When is not null).Take(LatestCards).Select(a => (g.Game, One: a)))
                          .OrderByDescending(a => a.One.When).Take(LatestCards).ToList();
            if (on is not null) index = latest.Count + Math.Max(0, games.FindIndex(g => g.Game.Id == on));
            Lay(index);
        }

        void Lay(int index)
        {
            const double gap = 24, latestHeight = 144, gameHeight = 140;
            var width = Design.Width - Edge * 2;
            var cells = new List<GlideList.Cell>();
            var top = 168.0;
            for (var i = 0; i < latest.Count; i++)
            {
                var w = (width - gap * (LatestCards - 1)) / LatestCards;
                cells.Add(new(new Rect(Edge + i * (w + gap), top, w, latestHeight), 0, 7));
            }
            if (latest.Count > 0) top += latestHeight + 84;
            Canvas.SetTop(gamesLabel, top - 36);
            for (var i = 0; i < games.Count; i++)
            {
                var w = (width - gap) / 2;
                cells.Add(new(new Rect(Edge + i % 2 * (w + gap), top + i / 2 * (gameHeight + gap), w, gameHeight), 1, 7));
            }
            var height = top + (games.Count + 1) / 2 * (gameHeight + gap) + 48;
            latestLabel.Visibility = latest.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            gamesLabel.Visibility = games.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            // Whose games these are: the stores that keep achievements where they can be read, and no word about the others.
            stores.Text = string.Join("     ", games.Select(g => g.Game.SourceLabel).Where(s => s.Length > 0).Distinct().Order(StringComparer.CurrentCulture));
            stores.Width = width;
            empty.Text = games.Count == 0 && Achievements.Known ? "No achievements here" : "";
            glide!.Set(cells, height, index);
        }

        var page = MakeAchievementPage("achievements", _host.ConsoleGames.Where(g => Achievements.Of(g.Id)?.Latest is not null)
            .MaxBy(g => Achievements.Of(g.Id)!.Latest), empty, () => glide = new GlideList(this, kind => kind == 0 ? LatestCard(i => latest[i]) : GameCard(i => games[i - latest.Count]))
            { Clicked = Open }, Open, Refresh);
        stores.TextAlignment = TextAlignment.Right;
        (empty.HorizontalAlignment, empty.VerticalAlignment, empty.Margin) = (HorizontalAlignment.Center, VerticalAlignment.Center, new Thickness(0, 0, 0, 80));
        foreach (var (words, y) in new[] { (title, 46.0), (stores, 66), (latestLabel, 132), (gamesLabel, 0) })
        {
            Canvas.SetLeft(words, Edge);
            Canvas.SetTop(words, y);
            glide!.Content.Children.Add(words);
        }
        Refresh();
        return page;
    }

    /// <summary>An unlock on top of the page: its picture, its name, and whose and when.</summary>
    private GlideList.Made LatestCard(Func<int, (Game Game, Achievement One)> what)
    {
        var icon = new IconSpot(88, 14);
        var name = Words("", 25, bold: true, lines: 2);
        var game = OneLine(22, bold: false);
        var when = Words("", 22, opacity: 0.56);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, game, when } };
        (game.Margin, game.Opacity) = (new Thickness(0, 4, 0, 0), 0.76);
        var card = Card(new Thickness(22, 0, 20, 0), 20, (icon.Element, GridLength.Auto), (words, new GridLength(1, GridUnitType.Star)));
        return new(0, card, i =>
        {
            var (from, one) = what(i);
            (name.Text, when.Text) = (one.Name, WhenText(one.When!.Value));
            Put(game, from.Name, White);
            // A long name gets smaller letters before it runs out of room.
            game.FontSize = 22;
            game.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            var room = (Design.Width - Edge * 2 - 48) / LatestCards - 150; // without the picture and what is around it
            if (game.DesiredSize.Width > room) game.FontSize = Math.Max(17, Math.Floor(22 * room / game.DesiredSize.Width));
            ShowIcon(icon, one.Icon);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, $"{one.Name}, {from.Name}, {when.Text}");
        });
    }

    /// <summary>A game: its cover, its name, how far it is, and which store it is from.</summary>
    private GlideList.Made GameCard(Func<int, (Game Game, GameAchievements Known)> what)
    {
        var cover = new Border { Width = 76, Height = 114, CornerRadius = new CornerRadius(8) };
        var name = Words("", 26, bold: true, lines: 2);
        (name.LineHeight, name.LineStackingStrategy) = (29, LineStackingStrategy.BlockLineHeight);
        var store = Caps("");
        var count = Words("", 24);
        var mark = Trophy(20);
        var bar = new ShareBar(6);
        store.VerticalAlignment = VerticalAlignment.Center;
        (mark.Margin, mark.VerticalAlignment) = (new Thickness(0, 0, 10, 0), VerticalAlignment.Center);
        var end = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { mark, count } };
        var under = new Grid { Children = { store, end } };
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 11, Children = { name, bar.Element, under } };
        var card = Card(new Thickness(12, 0, 26, 0), 22, (cover, GridLength.Auto), (words, new GridLength(1, GridUnitType.Star)));
        return new(1, card, i =>
        {
            var (game, known) = what(i);
            (name.Text, store.Text, count.Text) = (game.Name, game.SourceLabel, CountText(known));
            mark.Visibility = known.Finished ? Visibility.Visible : Visibility.Collapsed;
            cover.Background = game.TileBrush;
            cover.Child = Cover(game, 8);
            bar.Show(known.Share);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, $"{game.Name}, {count.Text}");
        });
    }

    // ---------- One game ----------

    private AchievementPage OneGamePage(Game game, string? at)
    {
        const double left = 640, row = 118;
        List<Achievement?> rows = []; // null: the line that stands for the hidden ones
        var known = Achievements.Of(game.Id)!;
        GlideList? glide = null;

        var name = Words("", 40, bold: true, lines: 3);
        var store = Caps(game.SourceLabel);
        var count = Words("", 56, bold: true);
        var mark = Trophy(34);
        var share = Words("", 24, opacity: 0.72);
        var bar = new ShareBar(8);
        store.Margin = new Thickness(0, 14, 0, 0);
        (mark.Margin, mark.VerticalAlignment, mark.HorizontalAlignment) = (new Thickness(0, 6, 0, 0), VerticalAlignment.Center, HorizontalAlignment.Right);
        (share.VerticalAlignment, share.HorizontalAlignment, share.Margin) = (VerticalAlignment.Bottom, HorizontalAlignment.Right, new Thickness(0, 0, 0, 12));
        var beside = new StackPanel
        {
            Width = 420, Margin = new Thickness(Edge, 128, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Children =
            {
                new Border { Width = 220, Height = 330, CornerRadius = new CornerRadius(12), Background = game.TileBrush, HorizontalAlignment = HorizontalAlignment.Left, Child = Cover(game, 12) },
                name, store,
                new Grid { Margin = new Thickness(0, 34, 0, 12), Children = { count, share, mark } },
                bar.Element,
            },
        };
        name.Margin = new Thickness(0, 28, 0, 0);

        void Refresh()
        {
            var on = glide!.Index < rows.Count ? rows[glide.Index]?.Key : null;
            known = Achievements.Of(game.Id) ?? known;
            Lay(on);
        }

        void Lay(string? on)
        {
            (name.Text, count.Text) = (game.Name, CountText(known));
            share.Text = $"{Math.Floor(known.Share * 100):0}%";
            mark.Visibility = known.Finished ? Visibility.Visible : Visibility.Collapsed;
            share.Visibility = known.Finished ? Visibility.Collapsed : Visibility.Visible;
            bar.Show(known.Share);
            rows = known.All.Where(a => a.Unlocked || !a.Hidden).ToList<Achievement?>();
            if (rows.Count < known.Total) rows.Add(null);
            var width = Design.Width - left - Edge + 24;
            var cells = rows.Select((_, i) => new GlideList.Cell(new Rect(left, 128 - 9 + i * row, width, row), 0, 0)).ToList();
            glide!.Set(cells, 128 + rows.Count * row + 72, Math.Max(0, rows.FindIndex(a => a is not null && a.Key == on)));
        }

        var page = MakeAchievementPage("game achievements", game, beside, () => glide = new GlideList(this,
            _ => AchievementRow(i => (rows[i], rows[i] is { } a ? known.RateOf(a) : null, known.Total - rows.Count + 1))), () => { }, Refresh);
        Lay(at);
        return page;
    }

    /// <summary>One achievement: its picture, its name, what it is for, when it was unlocked and how rare it is. Locked ones are
    /// grey, and the hidden ones among them are one line that says how many.</summary>
    private GlideList.Made AchievementRow(Func<int, (Achievement? One, double? Rate, int Hidden)> what)
    {
        var icon = new IconSpot(75, 12);
        var name = Words("", 26, bold: true);
        var description = Words("", 23, lines: 2);
        var when = Words("", 23);
        var rate = Words("", 22, opacity: 0.6);
        when.TextAlignment = rate.TextAlignment = TextAlignment.Right;
        rate.Margin = new Thickness(0, 3, 0, 0);
        description.Margin = new Thickness(0, 2, 0, 0);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, description } };
        var end = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MinWidth = 180, Children = { when, rate } };
        var line = Card(new Thickness(24, 0, 26, 0), 26, (icon.Element, GridLength.Auto), (words, new GridLength(1, GridUnitType.Star)), (end, GridLength.Auto));
        line.Background = Clear;
        return new(0, line, i =>
        {
            var (one, rare, hidden) = what(i);
            var got = one is { Unlocked: true };
            name.Text = one?.Name ?? Game.Plural(hidden, "hidden achievement");
            description.Text = one?.Description ?? "";
            when.Text = got && one!.When is { } t ? WhenText(t) : "";
            rate.Text = rare is { } r ? $"{r.ToString("0.0", CultureInfo.CurrentCulture)}% of players" : "";
            description.Visibility = description.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            when.Visibility = when.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            rate.Visibility = rate.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            (name.Opacity, description.Opacity) = got ? (1, 0.76) : (0.62, 0.5);
            icon.Element.Opacity = got ? 1 : one?.LockedIcon is not null ? 0.8 : 0.4;
            ShowIcon(icon, got ? one!.Icon : one?.LockedIcon ?? one?.Icon);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(line, string.Join(", ",
                new[] { name.Text, description.Text, got ? "unlocked" : one is null ? "" : "locked", when.Text, rate.Text }.Where(s => s.Length > 0)));
        });
    }

    // ---------- Pieces ----------

    private static string CountText(GameAchievements known) => $"{known.Unlocked} of {known.Total}";

    /// <summary>"Yesterday", or the date once it is a week ago.</summary>
    private static string WhenText(DateTime t) => (DateTime.Today - t.Date).Days switch
    {
        <= 0 => "Today",
        1 => "Yesterday",
        < 7 and var days => $"{days} days ago",
        _ => t.ToString(t.Year == DateTime.Now.Year ? "d MMMM" : "d MMMM yyyy", CultureInfo.CurrentCulture),
    };

    private static TextBlock Words(string text, double size, bool bold = false, double opacity = 1, int lines = 1) => new()
    {
        Text = text, FontSize = size, Opacity = opacity, Foreground = White, IsTextScaleFactorEnabled = false,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretch = bold ? Windows.UI.Text.FontStretch.SemiCondensed : Windows.UI.Text.FontStretch.Normal,
        MaxLines = lines, TextWrapping = lines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = lines > 1 ? TextTrimming.None : TextTrimming.Clip,
    };

    /// <summary>A small label in capitals, like the store under a game's name on Home.</summary>
    private static TextBlock Caps(string text) => new()
    {
        Text = text, FontSize = 20, FontWeight = FontWeights.SemiBold, CharacterSpacing = 100, Opacity = 0.6, Foreground = White, IsTextScaleFactorEnabled = false,
    };

    private static Grid Card(Thickness padding, double spacing, params (FrameworkElement Part, GridLength Width)[] parts)
    {
        var card = new Grid { Background = CardFill, CornerRadius = new CornerRadius(20), Padding = padding, ColumnSpacing = spacing };
        foreach (var (part, width) in parts)
        {
            card.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            Grid.SetColumn(part, card.Children.Count);
            card.Children.Add(part);
        }
        return card;
    }

    private static readonly SolidColorBrush CardFill = new(Windows.UI.Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));

    /// <summary>A game's cover with the hairline all covers have.</summary>
    private static Grid Cover(Game game, double radius)
    {
        var cover = new Grid { CornerRadius = new CornerRadius(radius) };
        cover.Children.Add(new Image { Source = game.Cover, Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        cover.Children.Add(new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(radius), BorderBrush = Glass });
        return cover;
    }

    /// <summary>How far a game is: a thin white line on a fainter one.</summary>
    private sealed class ShareBar
    {
        private readonly ColumnDefinition _done = new(), _rest = new();
        public Grid Element { get; }

        public ShareBar(double height)
        {
            Element = new Grid { Height = height, CornerRadius = new CornerRadius(height / 2), Background = Glass };
            Element.ColumnDefinitions.Add(_done);
            Element.ColumnDefinitions.Add(_rest);
            Element.Children.Add(new Border { Background = White, CornerRadius = new CornerRadius(height / 2) });
        }

        public void Show(double share) =>
            (_done.Width, _rest.Width) = (new GridLength(share, GridUnitType.Star), new GridLength(1 - share, GridUnitType.Star));
    }

    /// <summary>A trophy in the thin lines of Windows' own icons.</summary>
    private static Path Trophy(double size)
    {
        var lines = new PathGeometry();
        var k = size / 24; // drawn on 24 by 24
        void Line(double x, double y, bool closed, params PathSegment[] parts)
        {
            var figure = new PathFigure { StartPoint = new(x * k, y * k), IsClosed = closed, IsFilled = false };
            foreach (var part in parts) figure.Segments.Add(part);
            lines.Figures.Add(figure);
        }
        LineSegment To(double x, double y) => new() { Point = new(x * k, y * k) };
        ArcSegment Round(double x, double y, double radius, SweepDirection way) =>
            new() { Point = new(x * k, y * k), Size = new(radius * k, radius * k), SweepDirection = way };
        Line(6.5, 2.75, true, To(17.5, 2.75), To(17.5, 9.5), Round(6.5, 9.5, 5.5, SweepDirection.Clockwise));    // the cup
        Line(6.5, 5, false, To(2.75, 5), To(2.75, 6.5), Round(7, 10.75, 4.25, SweepDirection.Counterclockwise)); // its handles
        Line(17.5, 5, false, To(21.25, 5), To(21.25, 6.5), Round(17, 10.75, 4.25, SweepDirection.Clockwise));
        Line(12, 15, false, To(12, 21));                                                                         // the foot
        Line(7.5, 21, false, To(16.5, 21));
        return new Path
        {
            Data = lines, Width = size, Height = size, Stroke = White, StrokeThickness = Math.Max(1.4, 1.5 * k),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        };
    }

    /// <summary>An icon by its glyph in Windows' icon font, or the trophy, which isn't in it. <see cref="Tint"/> colors both.</summary>
    private static FrameworkElement MakeIcon(string glyph, double size) =>
        glyph == TrophyGlyph ? Trophy(size) : new FontIcon { Glyph = glyph, FontSize = size, IsTextScaleFactorEnabled = false };

    private static void Tint(FrameworkElement icon, Brush ink)
    {
        if (icon is FontIcon glyph) glyph.Foreground = ink;
        else if (icon is Path drawn) drawn.Stroke = ink;
    }

    // ---------- Their small pictures ----------
    // Asked for a moment after a row shows up, so a row that only flies past while the stick is held asks for nothing. Kept
    // decoded while a page is open.

    /// <summary>Where a small picture goes, with a trophy in its place until it is here (or for good, without a connection).</summary>
    private sealed class IconSpot
    {
        public Grid Element { get; }
        public Image Picture { get; } = new() { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        public Path Stand { get; }
        public string? Wanted { get; set; }

        public IconSpot(double size, double radius)
        {
            Stand = Trophy(size * 0.38);
            Stand.Opacity = 0.4;
            Element = new Grid
            {
                Width = size, Height = size, CornerRadius = new CornerRadius(radius), Background = Glass, VerticalAlignment = VerticalAlignment.Center,
                Children = { Stand, Picture },
            };
            Picture.ImageOpened += (_, _) => Stand.Visibility = Visibility.Collapsed;
        }
    }

    private readonly Dictionary<string, BitmapImage> _icons = [];
    private readonly HashSet<IconSpot> _iconsWanted = [];
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _iconWait;

    private void ShowIcon(IconSpot spot, string? icon)
    {
        if (spot.Wanted == icon && spot.Picture.Source is not null) return;
        spot.Wanted = icon;
        var known = icon is not null && _icons.TryGetValue(icon, out var picture) ? picture : null;
        spot.Picture.Source = known;
        spot.Stand.Visibility = known is { PixelWidth: > 0 } ? Visibility.Collapsed : Visibility.Visible;
        if (icon is null || known is not null) return;
        _iconsWanted.Add(spot);
        if (_iconWait is null)
        {
            _iconWait = DispatcherQueue.CreateTimer();
            _iconWait.IsRepeating = false;
            _iconWait.Interval = TimeSpan.FromMilliseconds(70);
            _iconWait.Tick += (_, _) =>
            {
                foreach (var wanted in _iconsWanted) LoadIcon(wanted);
                _iconsWanted.Clear();
            };
        }
        if (!_iconWait.IsRunning) _iconWait.Start();
    }

    private async void LoadIcon(IconSpot spot)
    {
        if (spot.Wanted is not { } icon || await Achievements.IconAsync(icon, () => spot.Wanted == icon) is not { } file || spot.Wanted != icon) return;
        if (!_icons.TryGetValue(icon, out var picture))
        {
            if (_icons.Count > 300) _icons.Clear(); // those on screen stay with their rows
            var scale = Math.Max(1, ActualHeight * (XamlRoot?.RasterizationScale ?? 1) / 1080);
            _icons[icon] = picture = new BitmapImage { DecodePixelHeight = (int)Math.Ceiling(spot.Element.Height * scale), UriSource = new Uri(file) };
        }
        spot.Picture.Source = picture;
        FadeElement(spot.Picture, show: true);
    }
}
