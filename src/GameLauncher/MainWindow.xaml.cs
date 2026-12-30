using System.Numerics;
using GameLauncher.Models;
using GameLauncher.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace GameLauncher;

public sealed partial class MainWindow : Window
{
    private const string AllSources = "All";

    private List<Game> _games;
    private List<Game> _visible = [];
    private string _sourceFilter = AllSources;
    private Game? _heroGame;
    private bool _scanning;
    private bool _rebuildingSources;
    private bool _showHidden;

    /// <summary>Windows' "Animation effects" setting. Off means state changes snap instead of move.</summary>
    private readonly bool _animate;

    // Kept alive for their change events: Windows' text size, transparency and contrast theme can all change
    // while the launcher is open.
    private readonly Windows.UI.ViewManagement.UISettings _uiSettings = new();
    private Windows.UI.ViewManagement.AccessibilitySettings? _accessibility;
    /// <summary>Windows' "Text size", 1 to 2.25. Text grows by itself; fixed heights around it grow with it.</summary>
    private double _textScale = 1;
    /// <summary>A Windows contrast theme is on.</summary>
    private bool _highContrast;

    public MainWindow()
    {
        _animate = _uiSettings.AnimationsEnabled; // one settings object for everything it tells
        InitializeComponent();

        try
        {
            _accessibility = new Windows.UI.ViewManagement.AccessibilitySettings();
            _highContrast = _accessibility.HighContrast;
            _accessibility.HighContrastChanged += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                _highContrast = _accessibility.HighContrast;
                ApplyBackdrop();
            });
        }
        catch (Exception) { _accessibility = null; } // not available: the XAML theme still follows Windows
        _uiSettings.AdvancedEffectsEnabledChanged += (_, _) => DispatcherQueue.TryEnqueue(ApplyBackdrop);
        _uiSettings.TextScaleFactorChanged += (_, _) => DispatcherQueue.TryEnqueue(() => ApplyTextScale(_uiSettings.TextScaleFactor));
        ApplyBackdrop();
        _textScale = _uiSettings.TextScaleFactor;
        ApplyTextScale(_textScale); // sizes only: the library is not loaded yet

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        // The app icon for Alt+Tab and the taskbar: from the exe itself, no file to read.
        if (Native.AppIcon() is var icon and not 0) AppWindow.SetIcon(Microsoft.UI.Win32Interop.GetIconIdFromIcon(icon));
        SetUpPlace();

        // Hero art fades in once decoded instead of popping. Fades only (no movement),
        // so they stay on even with reduced motion.
        HeroImage.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(220) };
        HeroArt.MaxWidth = HeroArtWidth;
        HeroLogo.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(220) };
        AddPressFeedback(HeroPlay);
        SetUpToast();
        SetUpPointerEffects();
        SetUpTurbo();
        SetUpAmbient();
        SetUpTopBar();
        SetUpUpdates();
        SetUpConsole();
        WatchFront();
        SetUpQuickLaunch();
        SetUpRunning();

        // First frame: show whatever the last scan found. No disk walking yet.
        _games = GameLibrary.Sort(GameLibrary.LoadCache());
        RebuildSourceBar();
        ApplyFilter();
        App.Note($"start: {_games.Count} games from the cache, {_games.Count(g => g.CoverPath is not null || g.HeroPath is not null)} with art, build {BuildStamp()}");
        FrameRate.StopLeftoversLater();

        // Keys go somewhere from the start (typing anywhere searches), without a keyboard focus ring at launch.
        // Not while it starts in the tray: that would take the front from the app in use (ComeUp does it then).
        Root.Loaded += (_, _) => { if (AppWindow.IsVisible) SearchButton.Focus(FocusState.Pointer); };
        Root.KeyDown += Root_KeyDown;
        AtStart(() => { var games = _games.ToList(); _ = Task.Run(() => Playtime.Recover(games)); });
        AtStart(async () => await RescanAsync(quiet: _games.Count > 0));
    }

    /// <summary>Work for once the launcher is up: when the window is, or right away when it starts in the tray, where
    /// the window may not show for hours.</summary>
    private void AtStart(Action run)
    {
        if (App.StartsInTray) DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => run());
        else Root.Loaded += (_, _) => run();
    }

    // ---------- Windows display settings ----------

    /// <summary>
    /// Frosted glass, unless Windows' "Transparency effects" is off (then a flat color, like other apps) or a
    /// contrast theme is on (then the theme's own window color, from ContrastWindowFill in the XAML).
    /// </summary>
    private void ApplyBackdrop()
    {
        if (!_highContrast && _uiSettings.AdvancedEffectsEnabled)
        {
            if (SystemBackdrop is not FrostedBackdrop) SystemBackdrop = new FrostedBackdrop();
            Root.Background = null;
        }
        else
        {
            SystemBackdrop = null;
            Root.Background = new SolidColorBrush(FrostedBackdrop.Solid);
        }
        // A contrast theme's window color stays exactly the theme's: no game colors in it.
        Ambient.Visibility = _highContrast ? Visibility.Collapsed : Visibility.Visible;
        if (_highContrast) UpdateWash(null);
        else if (_selected is not null && _washKey is null) UpdateWash(_selected); // back from a contrast theme
        UpdateScrollEdge();
        RefreshTopBarColors();
    }

    /// <summary>The name row under covers (two lines and the label) at normal text size.</summary>
    private const double CaptionAtNormalSize = 56;
    private double _captionHeight = CaptionAtNormalSize;

    /// <summary>
    /// Text grows with Windows' "Text size" on its own; this grows the few fixed heights around it, so
    /// names, labels and buttons are never cut off: the name row under covers, and the banner.
    /// </summary>
    private void ApplyTextScale(double scale)
    {
        var changed = Math.Abs(scale - _textScale) > 0.001;
        _textScale = scale;
        FrameRate.TextScale = scale; // the FPS counter in games grows with Windows' text size too
        _captionHeight = Math.Ceiling(CaptionAtNormalSize * scale);
        Hero.Height = Math.Round(236 + 40 * (scale - 1));
        if (!changed) return;
        FitTiles(GamesGrid.ActualWidth);
        ApplyFilter(keepSelection: true); // makes the tiles again, with the new name row
        LayoutToolbar();
    }

    // ---------- Scanning ----------

    /// <returns>How many games are new, and how many stores could not be read. Null when one is on already.</returns>
    private async Task<(int New, int Failed)?> RescanAsync(bool quiet)
    {
        if (_scanning) return null;
        _scanning = true;
        ShowScanning(true);
        var started = _lastScan = DateTime.Now;
        try
        {
            var (games, errors) = await GameLibrary.ScanAsync(_games.ToList());
            // The scan ran in the background: games added, removed or hidden meanwhile win over its snapshot.
            var now = _games.GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.First());
            games.RemoveAll(g => g.IsAdded && !now.ContainsKey(g.Id));
            foreach (var g in games)
                if (now.TryGetValue(g.Id, out var current))
                {
                    g.Hidden = current.Hidden;
                    g.TakeEdits(current); // edits made while the scan ran
                    if (current.LastPlayed > (g.LastPlayed ?? DateTime.MinValue)) g.LastPlayed = current.LastPlayed;
                }
            var scanned = games.ToHashSet(); // by reference: a game added by hand that the scan carried over is in both
            games = GameLibrary.Sort(games.Concat(_games.Where(g => g.IsAdded && !scanned.Contains(g))));
            var withArt = ArtLibrary.Apply(games).Count; // art found or made before: scanners report the game without it
            App.Note($"scan: {games.Count} games in {(DateTime.Now - started).TotalMilliseconds:0} ms, art put back on {withArt}{(errors.Count > 0 ? ", errors: " + string.Join("; ", errors) : "")}");
            var fresh = games.Where(g => !now.ContainsKey(g.Id)).ToList();
            if (now.Count > 0) foreach (var g in fresh) g.Arrived = DateTime.Now; // not on the very first scan: then all are new
            // It looks by itself at every start and now and then in console mode, mostly for nothing: then nothing on screen
            // is made again. Rescan always does, so a picture that didn't load gets another chance.
            if (quiet && GameLibrary.Same(_games, games)) games = _games;
            else
            {
                _games = games;
                ShowRunning(); // on the new copy of the game being played
                RebuildSourceBar();
                ApplyFilter(keepSelection: true);
                ConsoleGamesChanged();
                _quick?.GamesChanged();
                _ = Task.Run(() => GameLibrary.SaveCache(games));
            }
            _ = FillArtAsync(askAgain: !quiet); // anything still missing, in the background (Rescan asks Steam afresh)
            // Each cover's colors read ahead, so a click finds them ready (only new pictures are read).
            _ = Palette.WarmAsync(games.Where(g => !g.Hidden).Select(g => g.CoverPath ?? g.HeroPath).OfType<string>().ToList());
            LookAtLogos();

            if (errors.Count > 0 && quiet && _inConsole) { } // nobody asked, and nobody on the couch can do anything about it
            else if (errors.Count > 0)
                ShowToast("Some launchers could not be scanned", string.Join("\n", errors.Select(Plain)), InfoBarSeverity.Warning);
            else if (!quiet)
            {
                // What you pressed it for is whether anything is new. The number is the one next to the covers: without hidden games.
                fresh.RemoveAll(g => g.Hidden);
                ShowToast(fresh.Count switch { 0 => "No new games", 1 => $"Found {fresh[0].Name}", _ => $"Found {fresh.Count} new games" },
                          $"{Game.Plural(games.Count(g => !g.Hidden), "game")} in your library", InfoBarSeverity.Success);
            }
            return (fresh.Count, errors.Count);
        }
        finally
        {
            _scanning = false;
            ShowScanning(false);
            UpdateEmptyState();
        }
    }

    /// <summary>The Rescan icon turns into a spinner in the same spot, so the toolbar never shifts.</summary>
    private void ShowScanning(bool on)
    {
        ScanRing.IsActive = on;
        ScanRing.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        RescanIcon.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(RescanButton, on ? "Scanning" : "Rescan");
        RescanButton.IsEnabled = EmptyRescan.IsEnabled = !on;
    }

    private async void RescanButton_Click(object sender, RoutedEventArgs e) => await RescanAsync(quiet: false);

    // ---------- Filtering ----------

    /// <summary>Games the grid can show: hidden ones only with "Show hidden games" on.</summary>
    private IEnumerable<Game> Shown => _showHidden ? _games : _games.Where(g => !g.Hidden);

    /// <summary>The launchers the bar has buttons for now (All not included).</summary>
    private List<string> _barSources = [];

    private void RebuildSourceBar()
    {
        // Games you added yourself come from no launcher: they go last, as Other.
        var sources = Shown.Select(g => g.Source).Distinct().OrderBy(s => s == Game.AddedSource).ThenBy(s => s).ToList();
        if (!sources.Contains(_sourceFilter)) _sourceFilter = AllSources;

        // The same launchers as the bar has (every scan, hide and edit asks): the buttons stay, only the pick
        // follows the filter, so nothing is made again.
        if (sources.SequenceEqual(_barSources) && SourceBar.Items.Count == sources.Count + 1)
        {
            if (SourceBar.SelectedItem is ListViewItem { Tag: string picked } && picked == _sourceFilter) return;
            _rebuildingSources = true;
            SourceBar.SelectedItem = SourceBar.Items.OfType<ListViewItem>().FirstOrDefault(i => (string)i.Tag == _sourceFilter);
            _rebuildingSources = false;
            PlaceThumb(animate: false);
            return;
        }
        _barSources = sources;

        _rebuildingSources = true;
        SourceBar.Items.Clear();
        ListViewItem? selected = null;
        foreach (var source in sources.Prepend(AllSources))
        {
            // Launcher names are Labels: capitals. Narrator still reads the plain name.
            // A Label: capitals, centered by their own height (tight line bounds), not by a line box that
            // leaves room for descenders capitals never have.
            var label = new TextBlock
            {
                Text = Game.NameOf(source).ToUpper(System.Globalization.CultureInfo.CurrentCulture),
                FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, CharacterSpacing = 80,
                TextLineBounds = TextLineBounds.Tight, VerticalAlignment = VerticalAlignment.Center,
            };
            var item = new ListViewItem { Content = label, Tag = source };
            AutomationProperties.SetName(item, Game.NameOf(source));
            SourceBar.Items.Add(item);
            if (source == _sourceFilter) selected = item;
        }
        SourceBar.SelectedItem = selected;
        _rebuildingSources = false;
        PlaceThumbAfterLayout();
    }

    // ---------- Settings ----------

    private async void SettingsButton_Click(object sender, RoutedEventArgs e) => await ShowSettingsAsync();

    /// <summary>The settings page. Turbo and the FPS counter open from it and come back to it: only one page can be open at
    /// a time, so it closes meanwhile.</summary>
    private async Task ShowSettingsAsync(bool toQuickLaunch = false)
    {
        if (_dialogOpen || _tray is null) return;
        _dialogOpen = true;
        try
        {
            var settings = new SettingsDialog(this, _tray, toQuickLaunch) { XamlRoot = Root.XamlRoot };
            while (true)
            {
                settings.Load();
                await settings.ShowAsync();
                ContentDialog? page = settings.Next switch
                {
                    SettingsDialog.Page.Turbo => new TurboDialog(turningOn: false),
                    SettingsDialog.Page.Fps => new FrameRateDialog(_heroGame?.Hero, _animate),
                    _ => null,
                };
                if (page is null) break;
                page.XamlRoot = Root.XamlRoot;
                await page.ShowAsync();
            }
        }
        finally { _dialogOpen = false; }
        TakeShortcut(); // closed in the middle of picking one: the old one is back
    }

    /// <summary>"Show hidden games", like "Show hidden files": hidden games join the grid, veiled and marked HIDDEN.</summary>
    internal bool ShowHidden
    {
        get => _showHidden;
        set
        {
            _showHidden = value;
            _hiddenForSearch = false;
            RebuildSourceBar();
            ApplyFilter(keepSelection: true);
        }
    }

    internal bool HasHidden => _games.Any(g => g.Hidden);

    private void SourceBar_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_rebuildingSources) return;
        // Ctrl+click can unpick the only picked segment: one is always picked, so put it back.
        if (SourceBar.SelectedItem is not ListViewItem { Tag: string tag })
        {
            _rebuildingSources = true;
            SourceBar.SelectedItem = SourceBar.Items.OfType<ListViewItem>().FirstOrDefault(i => (string)i.Tag == _sourceFilter);
            _rebuildingSources = false;
            return;
        }
        _sourceFilter = tag;
        PlaceThumb(animate: !ByKeyboard()); // a click slides the thumb over; arrow keys move it at once
        ApplyFilter();
    }

    // ---------- Toolbar: never cut off ----------
    // Measured, not fixed breakpoints, so it holds for any number of launchers and any text size. The launcher
    // group is centered on the whole bar while both sides clear it; when they don't, in this order: it is centered
    // between search and the actions instead (names are worth more than exact centering), action names fold away
    // (icons, tooltips and Narrator names stay), search narrows, and finally it moves to a row of its own.

    private void Toolbar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width != e.PreviousSize.Width) LayoutToolbar();
    }

    private void LayoutToolbar()
    {
        var width = Toolbar.ActualWidth;
        if (width <= 0) return;
        var room = width - Toolbar.Padding.Left - Toolbar.Padding.Right;
        const double gap = 24; // at least this much air on each side of the group
        var unbounded = new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity);

        double group = 0;
        if (SourceGroup.Visibility == Visibility.Visible)
        {
            SourceGroup.Measure(unbounded);
            group = SourceGroup.DesiredSize.Width;
        }
        double ActionsWidth(bool names)
        {
            ShowActionNames(names);
            Actions.Measure(unbounded);
            return Actions.DesiredSize.Width;
        }
        var named = ActionsWidth(true);
        var icons = ActionsWidth(false);
        var searchScale = Math.Min(_textScale, 1.5);
        double wide = Math.Round(248 * searchScale), narrow = Math.Round(200 * searchScale);

        bool Centered(double search, double actions) =>
            group == 0 ? search + actions + gap <= room : Math.Max(search, actions) + gap <= (room - group) / 2;
        bool Between(double search, double actions) => search + group + actions + 2 * gap <= room;

        // place: 0 centered on the bar, 1 centered between search and actions, 2 on a row of its own
        var (names, search, place) =
              Centered(wide, named) ? (true, wide, 0)
            : Between(wide, named) ? (true, wide, 1)
            : Centered(wide, icons) ? (false, wide, 0)
            : Centered(narrow, icons) ? (false, narrow, 0)
            : Between(wide, icons) ? (false, wide, 1)
            : Between(narrow, icons) ? (false, narrow, 1)
            : wide + named + gap <= room ? (true, wide, 2)
            : (false, wide + icons + gap <= room ? wide : narrow, 2);

        ShowActionNames(names);
        SearchArea.Width = search;
        Grid.SetRow(SourceGroup, place == 2 ? 1 : 0);
        Grid.SetColumn(SourceGroup, place == 1 ? 1 : 0);
        Grid.SetColumnSpan(SourceGroup, place == 1 ? 1 : 3);
        SourceGroup.HorizontalAlignment = place == 2 ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        SourceGroup.Margin = new Thickness(0, place == 2 ? 12 : 0, 0, 0);
    }

    /// <summary>Named, the action buttons are capsules (a little more room after the word than before the icon,
    /// which reads as even); icon only, they are circles. Rescan and Settings always are: their icons say it.</summary>
    private void ShowActionNames(bool names)
    {
        AddGameLabel.Visibility = ConsoleLabel.Visibility = UpdateLabel.Visibility = names ? Visibility.Visible : Visibility.Collapsed;
        AddGameButton.Padding = ConsoleButton.Padding = UpdateButton.Padding = names ? new Thickness(14, 0, 15, 0) : new Thickness(0);
    }

    /// <summary>Text from outside (an exception, a scanner) without a closing period, like the launcher's own.</summary>
    private static string Plain(string text) => text.Trim().TrimEnd('.', '…').TrimEnd();

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        // Spaces alone search for nothing (and a Space that pressed the search circle lands here too).
        if (SearchBox.Text.Length > 0 && string.IsNullOrWhiteSpace(SearchBox.Text)) { SearchBox.Text = ""; return; }
        if (_hiddenForSearch && SearchBox.Text.Length == 0) _showHidden = _hiddenForSearch = false;
        ApplyFilter(keepTiles: true);
        SearchTextChanged();
    }

    /// <summary>The games that match, the way quick launch finds them: "rdr2", "ff7" and "spiderman" work here too.</summary>
    private static List<Game> Matching(IEnumerable<Game> games, string typed) => QuickSearch.Find(games, g => g.Name, typed);

    /// <summary>The game played last, then your favorites, then the others: the same as console mode's row.</summary>
    private static List<Game> FavoritesFirst(List<Game> games)
    {
        var last = games.Find(g => !g.Hidden && g.LastPlayed is not null);
        return games.OrderBy(g => g == last ? 0 : g.Favorite && !g.Hidden ? 1 : 2).ToList(); // stable
    }

    /// <summary>The grid is getting other tiles: what it says about its selection meanwhile is no pick of yours.</summary>
    private bool _swapping;

    /// <param name="keepSelection">Keep the picked game selected (by Id) if it is still shown, and the page where it was
    /// scrolled to, e.g. when a background rescan finishes right after the user clicked a cover.</param>
    /// <param name="keepTiles">When the same games are to be shown in the same order (another letter typed), leave the
    /// tiles alone. Not for a change to what is on them.</param>
    private void ApplyFilter(bool keepSelection = false, bool keepTiles = false)
    {
        ResetTilt(); // tiles are about to be swapped under the mouse
        var keepId = keepSelection ? _selected?.Id : null;
        var q = SearchBox.Text.Trim();
        var list = (_sourceFilter == AllSources ? Shown : Shown.Where(g => g.Source == _sourceFilter)).ToList();
        list = q.Length > 0 ? Matching(list, q) : FavoritesFirst(list);
        var same = keepTiles && list.SequenceEqual(_visible);
        var scrolled = keepSelection ? _gridScroller?.VerticalOffset ?? 0 : 0;
        _visible = list;

        // Searching: the first match is picked, so Enter plays it. At rest nothing is picked until
        // the user clicks a cover (the banner's Play covers the last-played game).
        var index = keepId is null ? -1 : _visible.FindIndex(g => g.Id == keepId);
        if (index < 0 && q.Length > 0 && _visible.Count > 0) index = 0;
        _swapping = true;
        if (!same) GamesGrid.ItemsSource = new GameCollection(_visible);
        GamesGrid.SelectedIndex = index;
        _swapping = false;
        SetSelected(index >= 0 ? _visible[index] : null);

        // Hero only on the resting view: it is the most recently played game, if there is one (never a hidden one).
        var latest = _visible.FirstOrDefault(g => !g.Hidden);
        ShowHero(q.Length == 0 && latest?.LastPlayed is not null ? latest : null);

        SectionTitle.Text = q.Length > 0 ? "Results"
            : _sourceFilter == AllSources ? "All games" : Game.NameOf(_sourceFilter);
        SectionCount.Text = _visible.Count.ToString();
        UpdateEmptyState();
        if (!same && scrolled > 0) ScrollBackTo(scrolled);
    }

    /// <summary>New tiles start at the top: back to where the page was, before any of it is drawn.</summary>
    private void ScrollBackTo(double offset)
    {
        if (_gridScroller is null || GamesGrid.Visibility != Visibility.Visible) return;
        GamesGrid.UpdateLayout(); // the new tiles' height first, or there is nothing to scroll yet
        _gridScroller.ChangeView(null, Math.Min(offset, _gridScroller.ScrollableHeight), null, disableAnimation: true);
    }

    /// <summary>The empty page's button shows the games you hid, not the other launchers.</summary>
    private bool _emptyShowsHidden;

    /// <summary>They are shown for this search only: they go again with it.</summary>
    private bool _hiddenForSearch;

    private void UpdateEmptyState()
    {
        var empty = _visible.Count == 0;
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (!empty) return;

        if (_games.Count == 0)
        {
            EmptyIcon.Glyph = ""; // game controller
            EmptyTitle.Text = _scanning ? "Looking for games on this PC" : "No games found yet";
            EmptyBody.Text = _scanning
                ? "Checking Steam, Epic, GOG, Xbox, Ubisoft, EA and Blizzard"
                : "Install a game from any launcher and rescan, or add one yourself with Add game";
            EmptyRescan.Visibility = _scanning ? Visibility.Collapsed : Visibility.Visible;
        }
        else
        {
            EmptyIcon.Glyph = ""; // search
            var q = SearchBox.Text.Trim();
            EmptyTitle.Text = q.Length > 0 ? $"Nothing matches “{q}”" : "No games here";
            EmptyBody.Text = q.Length > 0 ? "Press Esc to clear the search"
                : "Turn on Show hidden games in Settings to see the ones you hid";
            EmptyRescan.Visibility = Visibility.Collapsed;

            // Filtered to one launcher? Say if other launchers have matches, with a way there.
            var elsewhere = q.Length > 0 && _sourceFilter != AllSources ? Matching(Shown, q).Count : 0;
            // Or if it is a game you hid, which is easily forgotten.
            var hidden = q.Length > 0 && elsewhere == 0 && !_showHidden ? Matching(_games.Where(g => g.Hidden), q).Count : 0;
            _emptyShowsHidden = hidden > 0;
            EmptyShowAll.Visibility = elsewhere + hidden > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (elsewhere > 0)
            {
                EmptyShowAll.Content = $"Show {Game.Plural(elsewhere, "match", "matches")} in all launchers";
                EmptyBody.Text = _sourceFilter == Game.AddedSource ? "No game you added has that name" : $"No {_sourceFilter} game has that name";
            }
            else if (hidden > 0)
            {
                EmptyShowAll.Content = "Show hidden games";
                EmptyBody.Text = hidden == 1 ? "But a game you hid does" : $"But {hidden} games you hid do";
            }
            return;
        }
        EmptyShowAll.Visibility = Visibility.Collapsed;
    }

    private void EmptyShowAll_Click(object sender, RoutedEventArgs e)
    {
        if (_emptyShowsHidden) _showHidden = _hiddenForSearch = true;
        _sourceFilter = AllSources;
        RebuildSourceBar();
        ApplyFilter();
    }

    // ---------- Hero ----------

    private void ShowHero(Game? game)
    {
        Hero.Visibility = game is null ? Visibility.Collapsed : Visibility.Visible;
        if (game is null) return;

        HeroSource.Text = game.SourceLabel;
        ShowHeroMeta(game);
        if (ReferenceEquals(game, _heroGame)) return; // same game: keep the decoded art, no flicker
        _heroGame = game;
        TintHeroPlay(game);

        // No key art: use the game's own tile color, so the banner and its tile match.
        Hero.Background = game.HeroPath is null ? TilePalette.For(game.Id) : TilePalette.Loading;
        HeroArt.Visibility = game.HeroPath is null ? Visibility.Collapsed : Visibility.Visible;
        // A picture that was shown before is still there, decoded, and doesn't report that it opened: shown at once.
        HeroImage.Opacity = Decoded(game.Hero) ? 1 : 0;
        HeroImage.Source = game.Hero;
        FitHeroImage();
        if (game.HeroPath is { } heroPath)
        {
            SetHeroFill(LoadingFill);
            _ = TintHeroFillAsync(game, heroPath);
        }

        ShowHeroLogo(game);
        HeroLogo.Visibility = game.LogoPath is null ? Visibility.Collapsed : Visibility.Visible;
        HeroTitle.Text = game.CoverTitle;
        HeroTitle.Visibility = game.LogoPath is null ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(HeroPlay, $"Play {game.Name}");
    }

    private void ShowHeroLogo(Game game)
    {
        HeroLogo.Opacity = Decoded(game.Logo) ? 1 : 0;
        HeroLogo.Source = game.Logo;
    }

    private static bool Decoded(ImageSource? picture) => picture is Microsoft.UI.Xaml.Media.Imaging.BitmapImage { PixelWidth: > 0 };

    private void HeroArt_ImageOpened(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, HeroImage)) FitHeroImage();
        ((UIElement)sender).Opacity = 1;
    }

    /// <summary>
    /// A banner is taller than there is room for. Taking the middle cut off heads, which are near the top in most of them:
    /// a fifth of what doesn't fit goes off the top, and the rest off the bottom.
    /// </summary>
    private void FitHeroImage()
    {
        if (HeroImage.Source is not Microsoft.UI.Xaml.Media.Imaging.BitmapImage { PixelWidth: > 0 } art) return;
        var tall = Math.Min(Hero.ActualWidth, HeroArtWidth) * art.PixelHeight / art.PixelWidth;
        HeroImage.Margin = new Thickness(0, -Math.Round(Math.Max(0, tall - Hero.Height) * 0.2), 0, 0);
    }

    /// <summary>The widest the banner art gets: about its width in the window's normal size.</summary>
    private const double HeroArtWidth = 1280;

    // ---------- Tile layout ----------
    // Columns always fill the width edge to edge, lined up with the banner: the number of columns is the one
    // that keeps covers closest to their designed 160px, then covers stretch (keeping 2:3) to take up the
    // rest. So there is never an empty strip on the right, at any window size.

    private const double TileCoverWidth = 160;
    private const double TileChrome = 24;   // item margin (4 + 4) + padding (8 + 8), each way
    private double TileCaption => 10 + _captionHeight; // row gap + name (up to two lines) and launcher

    private ItemsWrapGrid? _tilePanel;

    private void TilePanel_Loaded(object sender, RoutedEventArgs e)
    {
        _tilePanel = (ItemsWrapGrid)sender;
        FitTiles(GamesGrid.ActualWidth);
    }

    private void GamesGrid_SizeChanged(object sender, SizeChangedEventArgs e) => FitTiles(e.NewSize.Width);

    /// <summary>
    /// Per tile, each time one is made or reused for a game: the name row's height (it follows Windows'
    /// text size) and the label under the name. A hidden game says HIDDEN and gets a veil; otherwise the
    /// launcher, except while the grid shows a single launcher, where it would repeat on every tile.
    /// </summary>
    private void GamesGrid_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.Phase != 0 || args.Item is not Game game
            || args.ItemContainer.ContentTemplateRoot is not Grid tile) return;
        tile.RowDefinitions[1].Height = new GridLength(_captionHeight);
        if (tile.Children[1] is StackPanel caption && caption.Children[1] is TextBlock label)
        {
            label.Text = game.Hidden ? "HIDDEN" : game.SourceLabel;
            label.Visibility = game.Hidden || (_sourceFilter == AllSources && label.Text.Length > 0) ? Visibility.Visible : Visibility.Collapsed;
        }
        if (tile.Children[0] is Grid frame && frame.Children[0] is Grid cover)
            foreach (var child in cover.Children)
                if (child is FrameworkElement { Tag: "veil" } veil)
                    veil.Visibility = game.Hidden ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- Scroll edge ----------
    // The games scroll under the top bar (blurred by its material). Once something is under it, a soft shadow
    // joins the bar's lower edge, so the bar reads as floating over the page. It comes in with the first 32px of
    // scrolling: one opacity change per scroll step, nothing per tile.

    /// <summary>The version and when this exe was built, for the log: says which build a run was.</summary>
    private static string BuildStamp()
    {
        var version = System.Reflection.CustomAttributeExtensions
            .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(App).Assembly)
            ?.InformationalVersion.Split('+')[0] ?? "unknown";
        try { return $"{version}, {System.IO.File.GetLastWriteTime(Environment.ProcessPath!):yyyy-MM-dd HH:mm}"; }
        catch (Exception) { return version; }
    }

    private ScrollViewer? _gridScroller;

    private void GamesGrid_Loaded(object sender, RoutedEventArgs e)
    {
        if (_gridScroller is not null) return;
        GamesGrid.ApplyTemplate(); // the fast build can reach Loaded before the grid has built its parts
        if (ScrollerOf(GamesGrid) is not { } scroller)
        {
            // Not there yet: try again after the next layout pass.
            void Once(object? s, object a)
            {
                GamesGrid.LayoutUpdated -= Once;
                GamesGrid_Loaded(sender, e);
            }
            GamesGrid.LayoutUpdated += Once;
            return;
        }
        _gridScroller = scroller;
        HookGridUnderBar(scroller);
        scroller.ViewChanged += (_, _) => { FadeScrollEdge(); SwellFollowScroll(); };
        FadeScrollEdge();
    }

    private void FadeScrollEdge() =>
        ScrollEdge.Opacity = Math.Clamp((_gridScroller?.VerticalOffset ?? 0) / 32, 0, 1);

    private void UpdateScrollEdge()
    {
        ScrollEdge.Visibility = _highContrast ? Visibility.Collapsed : Visibility.Visible;
        // Strongest right under the hairline, eased out over 16px so no edge of its own shows.
        (double At, double Alpha)[] stops = [(0, 0.3), (0.2, 0.2), (0.42, 0.1), (0.66, 0.035), (1, 0)];
        var brush = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0.5, 0), EndPoint = new Windows.Foundation.Point(0.5, 1) };
        foreach (var (at, alpha) in stops)
            brush.GradientStops.Add(new GradientStop { Offset = at, Color = Windows.UI.Color.FromArgb((byte)Math.Round(255 * alpha), 0, 0, 0) });
        ScrollEdge.Fill = brush;
    }

    /// <summary>The page's edge left and right of the covers and the banner.</summary>
    private const double GridSide = 20;

    private void FitTiles(double width)
    {
        double room = width - 2 * GridSide;
        if (_tilePanel is null || room <= 0) return;
        int columns = Math.Max(1, (int)Math.Round(room / (TileCoverWidth + TileChrome)));
        // Whole pixels: on a fraction of one, a name was measured a hair narrower than it is drawn, so one that just fits on
        // a line kept the room of two. The few pixels left over go to both sides, for the banner as well, so they stay in line.
        var scale = Root.XamlRoot?.RasterizationScale ?? 1;
        double slot = Math.Floor(room / columns * scale) / scale;
        double spare = room - slot * columns, left = Math.Floor(spare / 2 * scale) / scale;
        var pad = GamesGrid.Padding;
        var (padLeft, padRight) = (GridSide + left, GridSide + Math.Max(0, spare - left - 0.02)); // a hair more room than the columns need
        if (Math.Abs(pad.Left - padLeft) > 0.01 || Math.Abs(pad.Right - padRight) > 0.01) GamesGrid.Padding = new Thickness(padLeft, pad.Top, padRight, pad.Bottom);
        double cover = slot - TileChrome;
        _tilePanel.ItemWidth = slot;
        _tilePanel.ItemHeight = Math.Round(cover * 1.5) + TileChrome + TileCaption;
    }

    private void Hero_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Only once the banner is wider than the art is there an edge to blend; below that the art fills
        // the banner exactly as before. Eases in over the first 160px so the edge never shows as a seam.
        HeroArtFade.Opacity = Math.Clamp((e.NewSize.Width - HeroArtWidth) / 160, 0, 1);
        FitHeroImage();
    }

    // ---------- Banner fill: the art's own edge color ----------
    // In a wide window the space left of the art is filled with the color of the art's left edge, so the
    // picture looks like it continues instead of ending in a gray panel. Read from a tiny decode on a
    // background thread, once per picture.

    private static readonly Windows.UI.Color LoadingFill = Windows.UI.Color.FromArgb(0xFF, 0x2A, 0x2A, 0x2A);
    private readonly Dictionary<string, Windows.UI.Color> _heroEdgeColors = new();

    private async Task TintHeroFillAsync(Game game, string path)
    {
        if (!_heroEdgeColors.TryGetValue(path, out var color))
        {
            try { color = await Task.Run(() => HeroEdgeColorAsync(path)); }
            catch { return; } // unreadable art: the plain dark fill stays
            _heroEdgeColors[path] = color;
        }
        if (ReferenceEquals(game, _heroGame)) SetHeroFill(color);
    }

    private void SetHeroFill(Windows.UI.Color color)
    {
        Hero.Background = new SolidColorBrush(color);
        foreach (var stop in ((LinearGradientBrush)HeroArtFade.Fill).GradientStops)
            stop.Color = Windows.UI.Color.FromArgb(stop.Color.A, color.R, color.G, color.B);
    }

    private static async Task<Windows.UI.Color> HeroEdgeColorAsync(string path)
    {
        const uint W = 48, H = 16;
        var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
        using var stream = await file.OpenReadAsync();
        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
        var data = await decoder.GetPixelDataAsync(
            Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Ignore,
            new Windows.Graphics.Imaging.BitmapTransform
            {
                ScaledWidth = W, ScaledHeight = H,
                InterpolationMode = Windows.Graphics.Imaging.BitmapInterpolationMode.Fant,
            },
            Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation,
            Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage);
        var px = data.DetachPixelData();

        // The edge as the banner shows it: the first few columns, middle rows (the banner crops top and bottom).
        long b = 0, g = 0, r = 0, n = 0;
        for (uint y = H / 4; y < H * 3 / 4; y++)
            for (uint x = 0; x < 3; x++)
            {
                var i = (int)((y * W + x) * 4);
                b += px[i]; g += px[i + 1]; r += px[i + 2]; n++;
            }
        return Windows.UI.Color.FromArgb(0xFF, (byte)(r / n), (byte)(g / n), (byte)(b / n));
    }

    private void HeroLogo_ImageFailed(object sender, ExceptionRoutedEventArgs e)
    {
        HeroLogo.Visibility = Visibility.Collapsed;
        HeroTitle.Visibility = Visibility.Visible;
    }

    private void HeroPlay_Click(object sender, RoutedEventArgs e)
    {
        if (_heroGame is not null) Launch(_heroGame);
    }

    // ---------- Launching ----------

    // A click on a cover only selects it (SelectionMode=Single), which shows its Play button.
    // Starting a game is always a second, deliberate step: Play, Enter, or a double-click.

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is Game g) Launch(g);
    }

    private void Tile_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is Game g) Launch(g);
    }

    private void TilePlay_Loaded(object sender, RoutedEventArgs e)
    {
        // Tiles are recycled while scrolling, so Loaded can fire more than once per button.
        if (sender is FrameworkElement { ScaleTransition: null } button) AddPressFeedback(button);
    }

    private async void Launch(Game game) => await LaunchAsync(game);

    /// <summary>Starts a game. From quick launch (<paramref name="quick"/>), the window may be in the tray and stays as
    /// it is there, and what went wrong is returned for the search box to say.</summary>
    private async Task<string?> LaunchAsync(Game game, bool quick = false)
    {
        var turbo = await BeginTurboAsync(game); // first, so Windows asks for permission before the game takes the screen
        try
        {
            GameLibrary.Launch(game, quiet: _inConsole && !quick);
            Playtime.Follow(game);
            var fps = FrameRate.Follow(game); // shows over the game once it draws, if the FPS counter is on
            var note = turbo?.Note is { } t && fps is not null ? $"{t}\n{fps}" : turbo?.Note ?? fps;
            _consoleWatch?.Cancel();
            if (turbo is { } on && !on.Begun.NoFolder && Turbo.Active) AfterTurboLaunch();
            else if (_inConsole) FollowForConsole(game); // Turbo's watch of the game before this one goes on: it still has things to put back
            _games = GameLibrary.Sort(_games);
            _ = Task.Run(() => GameLibrary.SaveCache(_games));
            // Console mode says so in its own way, and stays where it is behind the game, ready for when it closes.
            if (_inConsole) return null;
            if (AppWindow.IsVisible)
            {
                ShowToast($"Launching {game.Name}", note, InfoBarSeverity.Informational);
                // The window goes out of the way, or the game covers it: what didn't work is said again once you are back.
                SayWhenBack(game, turbo is { Begun.NoFolder: true, Note: { } t2 } ? t2 : null, fps);
                if (WindowSettings.Current.MinimizeAfterLaunch && AppWindow.Presenter is OverlappedPresenter p) p.Minimize();
            }
            SearchBox.Text = "";
            ApplyFilter(keepTiles: true);
            return null;
        }
        catch (Exception ex)
        {
            if (turbo is not null && Turbo.Active) await EndTurboAsync(early: false); // nothing to make room for
            App.Note($"could not launch {game.Id}: {ex.Message}");
            // Windows' own words ("The system cannot find the file specified"), without .NET's paths around them.
            var why = Plain(ex is System.ComponentModel.Win32Exception w ? new System.ComponentModel.Win32Exception(w.NativeErrorCode).Message : ex.Message);
            // What helps: the right program for a game you added, a fresh look for one a launcher moved or removed.
            if (!quick && game.IsAdded) ShowToast($"Could not launch {game.Name}", why, InfoBarSeverity.Error, undo: () => _ = EditGameAsync(Latest(game)), action: "Edit");
            else if (!quick) ShowToast($"Could not launch {game.Name}", why, InfoBarSeverity.Error, undo: () => _ = RescanAsync(quiet: false), action: "Rescan");
            return why;
        }
    }

    private Action? _sayWhenBack;

    /// <summary>What to say about a game that was started, the next time the window comes to the front.</summary>
    private void SayWhenBack(Game game, string? turbo, string? fps)
    {
        _sayWhenBack = null;
        if ((turbo is null ? fps : fps is null ? turbo : $"{turbo}\n{fps}") is not { } text) return;
        var ask = fps is not null && FrameRate.NeedsPermission;
        _sayWhenBack = () => ShowToast(game.Name, text, InfoBarSeverity.Informational,
                                       undo: ask ? () => _ = ShowFrameRateSettingsAsync() : null, action: "Settings");
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is Game g) GameLibrary.OpenFolder(g);
    }


    // ---------- Keyboard: type anywhere to search, Enter to play ----------

    private void Root_CharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs args)
    {
        if (_inConsole || SearchBox.FocusState != FocusState.Unfocused || char.IsControl(args.Character)) return;
        if (char.IsWhiteSpace(args.Character) && SearchBox.Text.Length == 0) return; // a Space pressing a button
        OpenSearch(animate: false); // typed: the field is just there, no motion
        SearchBox.Focus(FocusState.Keyboard);
        SearchBox.Text += args.Character;
        SearchBox.SelectionStart = SearchBox.Text.Length;
        args.Handled = true;
    }

    /// <summary>Down, from wherever you are at the start: into the covers, at the first one.</summary>
    private void Root_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled || e.Key != VirtualKey.Down || _inConsole || _dialogOpen || _visible.Count == 0) return;
        FocusGrid();
        e.Handled = true;
    }

    /// <summary>Ctrl+F: the usual Windows way to search, though typing anywhere already does.</summary>
    private void FindAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_dialogOpen || _inConsole) return;
        OpenSearch(animate: false);
        SearchBox.Focus(FocusState.Keyboard);
        SearchBox.SelectAll();
        args.Handled = true;
    }

    /// <summary>Ctrl+Z: brings back the last game you hid, then the one before. In the search box it stays
    /// the box's own undo while there is typing to undo.</summary>
    private void UndoAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_dialogOpen || _inConsole || (SearchBox.FocusState != FocusState.Unfocused && SearchBox.CanUndo)) return;
        args.Handled = UndoHide();
    }

    // Japanese/Chinese/Korean input methods use Enter to confirm a word: that Enter must not launch.
    private bool _composing;
    private void SearchBox_TextCompositionStarted(TextBox sender, TextCompositionStartedEventArgs args) => _composing = true;
    private void SearchBox_TextCompositionEnded(TextBox sender, TextCompositionEndedEventArgs args) => _composing = false;

    private void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Enter when _visible.Count > 0 && !_composing && !e.KeyStatus.WasKeyDown:
                Launch(GamesGrid.SelectedItem as Game ?? _visible[0]);
                e.Handled = true;
                break;
            case VirtualKey.Down when _visible.Count > 0:
                FocusGrid();
                e.Handled = true;
                break;
            case VirtualKey.Escape:
                // Once clears the search, again puts it away (focus back on the circle, which closes it at once).
                if (SearchBox.Text.Length > 0) SearchBox.Text = "";
                else
                {
                    SearchButton.IsTabStop = true;
                    SearchButton.Focus(FocusState.Keyboard);
                }
                e.Handled = true;
                break;
        }
    }

    private void GamesGrid_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            if (_searchOpen) SearchBox.Focus(FocusState.Keyboard);
            else SearchButton.Focus(FocusState.Keyboard);
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Delete && GamesGrid.SelectedItem is Game { Hidden: false } g)
        {
            SetHidden(g, true); // undone with Undo or Ctrl+Z, so no confirmation
            e.Handled = true;
        }
    }

    /// <summary>Enter on a focused tile plays it (the keyboard's version of pressing its Play button).</summary>
    private void GamesGrid_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Only when the tile itself has focus: Enter on the Play button is that button's own click.
        if (e.Key == VirtualKey.Enter && !e.KeyStatus.WasKeyDown && e.OriginalSource is GridViewItem
            && GamesGrid.SelectedItem is Game g)
        {
            Launch(g);
            e.Handled = true;
        }
    }

    private Game? _selected;

    private void GamesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_swapping) SetSelected(GamesGrid.SelectedItem as Game);
    }

    /// <summary>Moves the Play button to the picked tile. Instant, never animated: arrows and typing move it too.</summary>
    private void SetSelected(Game? game)
    {
        if (ReferenceEquals(game, _selected)) return;
        if (_selected is not null) _selected.IsSelected = false;
        _selected = game;
        if (game is not null) game.IsSelected = true;
        UpdateWash(game);
    }

    private void FocusGrid()
    {
        if (GamesGrid.SelectedIndex < 0) GamesGrid.SelectedIndex = 0;
        if (GamesGrid.ContainerFromIndex(GamesGrid.SelectedIndex) is null)
        {
            GamesGrid.ScrollIntoView(GamesGrid.SelectedItem); // it was scrolled away
            GamesGrid.UpdateLayout();
        }
        if (GamesGrid.ContainerFromIndex(GamesGrid.SelectedIndex) is GridViewItem item)
            item.Focus(FocusState.Keyboard);
    }

    // ---------- Press feedback ----------

    /// <summary>Scales a control to 0.97 while it is held, so a click feels heard before it acts.</summary>
    private static void AddPressFeedback(FrameworkElement el)
    {
        el.ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(120) };
        void Press(object s, PointerRoutedEventArgs e)
        {
            el.CenterPoint = new Vector3((float)el.ActualWidth / 2, (float)el.ActualHeight / 2, 0);
            el.Scale = new Vector3(0.97f, 0.97f, 1);
        }
        void Release(object s, PointerRoutedEventArgs e) => el.Scale = Vector3.One;

        // handledEventsToo: Button marks pointer events handled before they reach us.
        el.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Press), true);
        el.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(Release), true);
        el.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(Release), true);
        el.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(Release), true);
        el.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler(Release), true);
    }

    // ---------- Toast ----------

    // Nothing important leaves before it is read: errors and warnings stay until closed, and the others
    // (which say what just happened) wait while the mouse is over the toast or focus is inside it.
    // Every toast has a close button; one with something to undo has an Undo button too, and the update toast has
    // Restart in the same place.

    private CancellationTokenSource? _toastCts;
    private Action? _toastUndo;
    private bool _toastShown, _toastSticky, _toastPointerOver, _toastFocused;
    private TimeSpan _toastLife;
    private int _toastGeneration;
    /// <summary>Runs once the toast on screen has gone (a toast that waits its turn instead of covering another).</summary>
    private Action? _afterToast;

    private void ShowToast(string title, string? message, InfoBarSeverity severity, Action? undo = null,
                           string action = "Undo", string? glyph = null)
    {
        (ToastIcon.Glyph, var brushKey) = severity switch
        {
            InfoBarSeverity.Success => ("", "ToastSuccessBrush"),
            InfoBarSeverity.Warning => ("", "ToastWarningBrush"),
            InfoBarSeverity.Error => ("", "ToastErrorBrush"),
            _ => ("", "ToastInfoBrush"),
        };
        if (glyph is not null) ToastIcon.Glyph = glyph;
        _toastSticky = severity is InfoBarSeverity.Error or InfoBarSeverity.Warning;
        if (_inConsole && _console is not null)
        {
            // Large enough for the couch, and closed with the controller. What a button here would do waits for the desktop.
            _console.Tell(title, message, ToastIcon.Glyph, (Brush)Root.Resources[brushKey], _toastSticky);
            return;
        }
        // A contrast theme: the theme's text color, like the rest of the toast.
        if (_highContrast) ToastIcon.ClearValue(IconElement.ForegroundProperty);
        else ToastIcon.Foreground = (Brush)Root.Resources[brushKey];
        ToastTitle.Text = title;
        ToastMessage.Text = message ?? "";
        ToastMessage.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        _toastUndo = undo;
        ToastAction.Visibility = undo is null ? Visibility.Collapsed : Visibility.Visible;
        ToastAction.Content = action;
        ToolTipService.SetToolTip(ToastAction, action == "Undo" ? "Undo (Ctrl+Z)" : null);
        _toastLife = TimeSpan.FromMilliseconds(undo is null && message is not { Length: > 60 } ? 4000 : 7000); // time to press it, or to read it

        _toastShown = true;
        _toastGeneration++;
        Toast.Visibility = Visibility.Visible;
        Toast.IsHitTestVisible = true;
        AnimateToast(show: true);
        FrameworkElementAutomationPeer.FromElement(Toast)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        RestartToastTimer();
    }

    private async void RestartToastTimer()
    {
        _toastCts?.Cancel();
        _toastCts = null;
        if (!_toastShown || _toastSticky || _toastPointerOver || _toastFocused) return;
        var cts = _toastCts = new CancellationTokenSource();
        try { await Task.Delay(_toastLife, cts.Token); }
        catch (TaskCanceledException) { return; }
        HideToast();
    }

    private async void HideToast()
    {
        _toastCts?.Cancel();
        _toastCts = null;
        if (!_toastShown) return;
        _toastShown = false;
        _toastUndo = null;
        Toast.IsHitTestVisible = false;
        // Keyboard focus must not stay on a button that is going away.
        if (_toastFocused && !_inConsole) SearchBox.Focus(FocusState.Programmatic);
        _toastFocused = _toastPointerOver = false;
        AnimateToast(show: false);
        // Collapsed once it has faded, so Tab and Narrator don't find an invisible toast.
        var generation = ++_toastGeneration;
        await Task.Delay(250);
        if (generation != _toastGeneration) return;
        Toast.Visibility = Visibility.Collapsed;
        if (_afterToast is null) return;
        await Task.Delay(400); // a beat between two toasts, so the next one reads as new
        if (generation != _toastGeneration || _afterToast is not { } next) return;
        _afterToast = null;
        next();
    }

    private void ToastAction_Click(object sender, RoutedEventArgs e)
    {
        var undo = _toastUndo;
        HideToast();
        undo?.Invoke();
    }

    private void ToastClose_Click(object sender, RoutedEventArgs e) => HideToast();

    private void Toast_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _toastPointerOver = true;
        _toastCts?.Cancel();
    }

    private void Toast_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        // Exits bubble up from the buttons too: only leaving the toast itself counts.
        var p = e.GetCurrentPoint(Toast).Position;
        if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse
            && p.X >= 0 && p.Y >= 0 && p.X < Toast.ActualWidth && p.Y < Toast.ActualHeight) return;
        _toastPointerOver = false;
        RestartToastTimer();
    }

    private void Toast_FocusChanged(object sender, RoutedEventArgs e)
    {
        // Focus moving between Undo and Close raises LostFocus then GotFocus: decide once it has landed.
        DispatcherQueue.TryEnqueue(() =>
        {
            var focused = FocusManager.GetFocusedElement(Root.XamlRoot);
            var inside = ReferenceEquals(focused, ToastAction) || ReferenceEquals(focused, ToastClose);
            if (inside == _toastFocused) return;
            _toastFocused = inside;
            RestartToastTimer();
        });
    }

    private Visual? _toastVisual;
    private ScalarKeyFrameAnimation? _toastFade;
    private Vector3KeyFrameAnimation? _toastMove;

    /// <summary>
    /// The toast moves with implicit composition animations: like CSS transitions, each change starts
    /// from wherever the toast is right now, so a new toast arriving mid-exit turns around smoothly
    /// instead of jumping. They run on the compositor thread, off the UI thread.
    /// </summary>
    private void SetUpToast()
    {
        var visual = ElementCompositionPreview.GetElementVisual(Toast);
        var c = visual.Compositor;
        ElementCompositionPreview.SetIsTranslationEnabled(Toast, true);
        var easeOut = c.CreateCubicBezierEasingFunction(new Vector2(0.23f, 1f), new Vector2(0.32f, 1f));

        _toastFade = c.CreateScalarKeyFrameAnimation();
        _toastFade.Target = "Opacity";
        _toastFade.InsertExpressionKeyFrame(1f, "this.FinalValue", easeOut);

        _toastMove = c.CreateVector3KeyFrameAnimation();
        _toastMove.Target = "Translation";
        _toastMove.InsertExpressionKeyFrame(1f, "this.FinalValue", easeOut);

        // Hidden resting state, set before the implicit animations are attached so it doesn't animate.
        visual.Opacity = 0;
        visual.Properties.InsertVector3("Translation", new Vector3(0, _animate ? 16 : 0, 0));

        var implicitAnimations = c.CreateImplicitAnimationCollection();
        implicitAnimations["Opacity"] = _toastFade;
        implicitAnimations["Translation"] = _toastMove;
        visual.ImplicitAnimations = implicitAnimations;
        _toastVisual = visual;
    }

    private void AnimateToast(bool show)
    {
        if (_toastVisual is null) return;
        // Rise 16px and fade in; leave back downward the way it came, and faster than it arrived.
        _toastFade!.Duration = TimeSpan.FromMilliseconds(show ? 200 : 150);
        _toastMove!.Duration = TimeSpan.FromMilliseconds(show ? 300 : 150);
        _toastVisual.Opacity = show ? 1 : 0;
        // Reduced motion: the fade stays, the movement goes.
        _toastVisual.Properties.InsertVector3("Translation", new Vector3(0, show || !_animate ? 0 : 10, 0));
    }
}
