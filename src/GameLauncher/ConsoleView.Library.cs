using System.Numerics;
using GameLauncher.Models;
using GameLauncher.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace GameLauncher;

/// <summary>
/// The Library page: every game as a cover, A to Z, one launcher at a time or all of them (the bumpers step
/// through launchers), and search with an on screen keyboard laid out like a real one. Results come in as you
/// type. The picked cover's name stands at the top right, and its row keeps to the middle of the page.
/// The covers are the desktop's own (same decoded pictures), and the page is laid out once behind Home, so they are
/// there when it opens. It opens where you left it.
/// </summary>
public sealed partial class ConsoleView
{
    private const string AllLaunchers = "All";

    private List<Game> _libraryGames = [];
    private string _filter = AllLaunchers;
    private List<string> _filterNames = [];
    private readonly List<Border> _filterChips = [];
    private int _filterFocus;
    private int _gridIndex;
    private bool _settingGrid;
    private int _columns = 8;
    private ItemsWrapGrid? _libraryPanel;
    private ScrollViewer? _libraryScroller;
    private string? _libraryPlace; // the game you were on, not counting what a search found

    private bool _searching;
    private string _query = "";

    // ---------- Filling the grid ----------

    /// <summary>The game under the highlight, or that was when it left the covers.</summary>
    private string? PickedId => _gridIndex < _libraryGames.Count ? _libraryGames[_gridIndex].Id : null;

    /// <param name="at">The game (its id) the highlight is on, or goes to when it comes back to the covers. Null: the first.</param>
    private void FillLibrary(string? at = null)
    {
        var games = _host.ConsoleGames;
        // Games you added yourself come from no launcher: they go last, as Other.
        var names = games.Select(g => g.Source).Distinct().OrderBy(s => s == Game.AddedSource).ThenBy(s => s, StringComparer.CurrentCultureIgnoreCase)
                         .Prepend(AllLaunchers).ToList();
        if (!names.SequenceEqual(_filterNames)) BuildFilters(names);
        if (!names.Contains(_filter)) _filter = AllLaunchers;

        // Every game to start with (A to Z). Typing narrows it down, the best matches first, the way quick launch finds them.
        List<Game> list = games.Where(g => _searching || _filter == AllLaunchers || g.Source == _filter)
                               .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (_searching && _query.Trim() is { Length: > 0 } q) list = QuickSearch.Find(list, g => g.Name, q);
        if (LibraryGrid.ItemsSource is null || !list.SequenceEqual(_libraryGames)) // the same ones stay as they are, covers and all
        {
            _libraryGames = list;
            _settingGrid = true;
            LibraryGrid.ItemsSource = new GameCollection(_libraryGames);
            _settingGrid = false;
        }
        var kept = at is null ? 0 : _libraryGames.FindIndex(g => g.Id == at); // by id: a scan makes new copies
        _gridIndex = kept >= 0 ? kept : Math.Clamp(_gridIndex, 0, Math.Max(0, _libraryGames.Count - 1));
        if (_zone == Zone.Grid)
        {
            if (_libraryGames.Count == 0) { _zone = _searching ? (_keysOpen ? Zone.Keys : Zone.Bar) : Zone.Filters; RefreshFocus(); }
            else SelectGrid(_gridIndex);
        }

        LibraryCount.Text = (!_searching ? Game.Plural(_libraryGames.Count, "game") : _query.Trim().Length == 0 ? "" : Game.Plural(_libraryGames.Count, "match", "matches"))
            .ToUpper(System.Globalization.CultureInfo.CurrentCulture);
        LibraryCount.Visibility = LibraryCount.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowPickedName();
        SearchText.Text = _query.Length > 0 ? _query : "Search";
        SearchText.Opacity = _query.Length > 0 ? 1 : 0.4;
        // The caret sits after what is typed, or before the word Search while nothing is.
        if (SearchCaret.Parent is StackPanel line)
        {
            var place = _query.Length > 0 ? 2 : 1;
            if (line.Children.IndexOf(SearchCaret) != place) { line.Children.Remove(SearchCaret); line.Children.Insert(place, SearchCaret); }
            SearchCaret.Margin = _query.Length > 0 ? new Thickness(-13, 0, 0, 0) : new Thickness(0, 0, -10, 0);
        }
        Filters.Visibility = _searching ? Visibility.Collapsed : Visibility.Visible;
        SearchLine.Visibility = _searching ? Visibility.Visible : Visibility.Collapsed;

        var empty = _libraryGames.Count == 0;
        LibraryEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (empty)
        {
            LibraryEmptyTitle.Text = _searching ? $"Nothing matches “{_query.Trim()}”" : "No games here";
            LibraryEmptyBody.Text = _searching ? $"Press {NameOf(Pad.B)} to clear the search" : $"Press {NameOf(Pad.Menu)} and open Settings to look for new games";
        }
    }

    /// <summary>What the picked cover is, at the top right: nothing is written under the covers.</summary>
    private void ShowPickedName() =>
        PickedName.Text = _library && _zone == Zone.Grid && _gridIndex < _libraryGames.Count ? _libraryGames[_gridIndex].Name : "";

    private bool _libraryWarm;

    /// <summary>Lays the library out once behind Home, unseen, so its covers are there when it opens.</summary>
    private async void WarmLibrary()
    {
        if (_libraryWarm) return;
        _libraryWarm = true;
        await Task.Delay(2500); // the row has come in by then
        if (_library || !_awake || Visibility != Visibility.Visible) { _libraryWarm = false; return; } // open already, or a game is starting
        var turn = _pageTurns;
        (LibraryPage.OpacityTransition, LibraryPage.Opacity, LibraryPage.IsHitTestVisible) = (null, 0, false);
        LibraryPage.Visibility = Visibility.Visible;
        FillLibrary(at: _libraryPlace);
        await Task.Delay(900); // read and decoded
        if (turn != _pageTurns) return; // opened meanwhile
        LibraryPage.Visibility = Visibility.Collapsed;
        LibraryPage.Opacity = 1;
    }

    private void LibraryPanel_Loaded(object sender, RoutedEventArgs e)
    {
        _libraryPanel = (ItemsWrapGrid)sender;
        _libraryScroller ??= MainWindow.ScrollerOf(LibraryGrid);
        FitLibrary();
    }

    /// <summary>Covers about 200 wide on the 1080 canvas, as many columns as fit, filling the width exactly.</summary>
    private void FitLibrary()
    {
        if (_libraryPanel is null) return;
        var room = Design.Width - LibraryGrid.Padding.Left - LibraryGrid.Padding.Right;
        _columns = Math.Max(3, (int)Math.Round(room / 216));
        var slot = Math.Floor(room / _columns * 100) / 100;
        _libraryPanel.ItemWidth = slot;
        _libraryPanel.ItemHeight = Math.Round((slot - 16) * 1.5) + 16;
    }

    /// <param name="instant">The page is only now coming on screen: it is there already.</param>
    private void SelectGrid(int index, bool instant = false)
    {
        if (_libraryGames.Count == 0) return;
        _gridIndex = Math.Clamp(index, 0, _libraryGames.Count - 1);
        if (!_searching) _libraryPlace = PickedId;
        _settingGrid = true;
        LibraryGrid.SelectedIndex = _gridIndex;
        _settingGrid = false;
        ShowRow(_gridIndex / _columns, instant);
        ShowPickedName();
        FollowLight();
    }

    /// <summary>Glides the covers so that this row is in the middle, as far as there are rows above and below it.</summary>
    private void ShowRow(int row, bool instant)
    {
        if (instant) LibraryGrid.UpdateLayout(); // how far it can go
        if (_libraryPanel is null || _libraryScroller is not { } scroller) { LibraryGrid.ScrollIntoView(_libraryGames[_gridIndex]); return; }
        var middle = LibraryGrid.Padding.Top + (row + 0.5) * _libraryPanel.ItemHeight;
        scroller.ChangeView(null, Math.Clamp(middle - LibraryGrid.ActualHeight / 2, 0, scroller.ScrollableHeight), null, disableAnimation: instant || !Animate);
    }

    private void LibraryGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_settingGrid || LibraryGrid.SelectedIndex < 0) return;
        // A click: the highlight goes where the mouse picked.
        _gridIndex = LibraryGrid.SelectedIndex;
        if (_keysOpen) CloseKeys();
        _zone = Zone.Grid;
        RefreshFocus();
        Focus(FocusState.Programmatic);
    }

    private void LibraryGrid_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (LibraryGrid.SelectedItem is Game game) PlayFromGrid(game);
    }

    private void PlayFromGrid(Game game) =>
        Play(game, LibraryGrid.ContainerFromItem(game) is GridViewItem { ContentTemplateRoot: UIElement cover } ? cover : null);

    private void GridInput(Pad pad)
    {
        var count = _libraryGames.Count;
        var row = _gridIndex / _columns;
        var col = _gridIndex % _columns;
        switch (pad)
        {
            case Pad.Left when col > 0: MoveGrid(_gridIndex - 1); break;
            case Pad.Right when col < _columns - 1 && _gridIndex + 1 < count: MoveGrid(_gridIndex + 1); break;
            case Pad.Up when row > 0: MoveGrid(_gridIndex - _columns); break;
            case Pad.Up:
                if (_searching) OpenKeys();
                else { _zone = Zone.Filters; _filterFocus = Math.Max(0, _filterNames.IndexOf(_filter)); RefreshFocus(); UiSound.Play(UiSound.Kind.Move); }
                break;
            case Pad.Down when (row + 1) * _columns < count: MoveGrid(Math.Min(_gridIndex + _columns, count - 1)); break;
            case Pad.A when _gridIndex < count: PlayFromGrid(_libraryGames[_gridIndex]); break;
            case Pad.X when _gridIndex < count: OpenGamePage(_libraryGames[_gridIndex]); break;
            case Pad.B when _searching: CloseSearch(); break;
            case Pad.B: GoHome(); break;
            case Pad.Left or Pad.Right or Pad.Down: UiSound.Play(UiSound.Kind.Bump); break;
        }
    }

    private void MoveGrid(int index)
    {
        SelectGrid(index);
        UiSound.Play(UiSound.Kind.Move);
    }

    // ---------- Launcher filters ----------

    private void BuildFilters(List<string> names)
    {
        _filterNames = names;
        Filters.Children.Clear();
        _filterChips.Clear();
        foreach (var name in names)
        {
            var chip = new Border
            {
                Height = 44, Padding = new Thickness(20, 0, 20, 0), CornerRadius = new CornerRadius(22),
                Child = new TextBlock
                {
                    Text = Game.NameOf(name).ToUpper(System.Globalization.CultureInfo.CurrentCulture), FontSize = 20,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, CharacterSpacing = 100,
                    TextLineBounds = TextLineBounds.Tight, VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false,
                },
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, Game.NameOf(name));
            var picked = name;
            Clickable(chip, () => { _zone = Zone.Filters; _filterFocus = _filterNames.IndexOf(picked); PickFilter(picked); });
            Filters.Children.Add(chip);
            _filterChips.Add(chip);
        }
        RefreshFilters();
    }

    private void RefreshFilters()
    {
        for (var i = 0; i < _filterChips.Count; i++)
        {
            var focused = _zone == Zone.Filters && i == _filterFocus;
            var current = _filterNames[i] == _filter;
            _filterChips[i].Background = focused ? White : current ? Glass : Clear;
            if (_filterChips[i].Child is TextBlock t)
            {
                t.Foreground = focused ? Ink : White;
                t.Opacity = focused || current ? 1 : 0.6;
            }
        }
    }

    private void FiltersInput(Pad pad)
    {
        switch (pad)
        {
            case Pad.Left or Pad.Right:
                var next = _filterFocus + (pad == Pad.Left ? -1 : 1);
                if (next < 0 || next >= _filterNames.Count) { UiSound.Play(UiSound.Kind.Bump); return; }
                _filterFocus = next;
                PickFilter(_filterNames[next]); // the covers follow at once, no need to press A
                UiSound.Play(UiSound.Kind.Move);
                break;
            case Pad.Up:
                _zone = Zone.Bar;
                _barIndex = Array.IndexOf(BarOrder, BarItem.Library);
                RefreshFocus();
                UiSound.Play(UiSound.Kind.Move);
                break;
            case Pad.Down or Pad.A when _libraryGames.Count > 0:
                _zone = Zone.Grid;
                RefreshFocus();
                UiSound.Play(UiSound.Kind.Move);
                break;
            case Pad.B: GoHome(); break;
        }
    }

    /// <summary>The bumpers: the next or previous launcher, wherever the highlight is on the page.</summary>
    private void StepFilter(int step)
    {
        var at = _filterNames.IndexOf(_filter);
        var next = at + step;
        if (next < 0 || next >= _filterNames.Count) { UiSound.Play(UiSound.Kind.Bump); return; }
        _filterFocus = next;
        PickFilter(_filterNames[next]);
        UiSound.Play(UiSound.Kind.Move);
    }

    private void PickFilter(string name)
    {
        _filter = name;
        _libraryPlace = null; // from the top
        FillLibrary();
        RefreshFilters();
    }

    // ---------- Search ----------

    /// <summary>Y, the search button, or typing: the library with what you type as the filter.
    /// <paramref name="showKeys"/>: the on screen keyboard too (not when a real keyboard is typing).</summary>
    private void OpenSearch(bool showKeys = true)
    {
        if (!_library) ShowPage(library: true);
        _searching = true;
        FillLibrary();
        if (showKeys) OpenKeys();
        else
        {
            _zone = _libraryGames.Count > 0 ? Zone.Grid : Zone.Bar;
            if (_zone == Zone.Bar) _barIndex = Array.IndexOf(BarOrder, BarItem.Search);
            RefreshFocus();
        }
    }

    private void CloseSearch()
    {
        CloseKeys();
        _searching = false;
        _query = "";
        FillLibrary(at: _libraryPlace); // where it was before the search
        _zone = _libraryGames.Count > 0 ? Zone.Grid : Zone.Filters;
        if (_zone == Zone.Grid) SelectGrid(_gridIndex, instant: true);
        RefreshFocus();
        UiSound.Play(UiSound.Kind.Back);
    }

    /// <summary>A key: a letter or digit, "\b" to delete, or " ".</summary>
    private void TypeKey(string key)
    {
        if (key == "\b")
        {
            if (_query.Length == 0) { UiSound.Play(UiSound.Kind.Bump); return; }
            _query = _query[..^1];
        }
        else
        {
            if (_query.Length >= 40 || (key == " " && (_query.Length == 0 || _query.EndsWith(' ')))) return;
            _query += key;
        }
        var focusWas = _zone;
        FillLibrary();
        if (focusWas == Zone.Grid && _libraryGames.Count > 0) SelectGrid(0);
    }

    // ---------- The on screen keyboard ----------

    private static readonly string[][] KeyLayout =
    [
        ["1", "2", "3", "4", "5", "6", "7", "8", "9", "0"],
        ["Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P"],
        ["A", "S", "D", "F", "G", "H", "J", "K", "L"],
        ["Z", "X", "C", "V", "B", "N", "M", "\b"],
        [" ", "done"],
    ];

    private readonly List<List<(Border Key, string Value)>> _keys = [];
    private int _keyRow, _keyCol;
    private double? _keyAt; // how far across it is, while it goes up and down
    private bool _keysOpen;

    /// <summary>The press is a direction that is being held down.</summary>
    private bool Held => _host.PadRepeats || _keyRepeats;

    private void BuildKeyboard()
    {
        foreach (var row in KeyLayout)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
            var keys = new List<(Border, string)>();
            foreach (var value in row)
            {
                UIElement face = value switch
                {
                    "\b" => new FontIcon { Glyph = "", FontSize = 24, IsTextScaleFactorEnabled = false },
                    "done" => new FontIcon { Glyph = "", FontSize = 24, IsTextScaleFactorEnabled = false },
                    " " => new TextBlock { Text = "SPACE", FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, CharacterSpacing = 100, IsTextScaleFactorEnabled = false },
                    _ => new TextBlock { Text = value, FontSize = 26, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, IsTextScaleFactorEnabled = false },
                };
                if (face is FrameworkElement f) { f.HorizontalAlignment = HorizontalAlignment.Center; f.VerticalAlignment = VerticalAlignment.Center; }
                if (face is TextBlock tb) tb.TextLineBounds = TextLineBounds.Tight;
                // The three keys a button presses from anywhere on the keyboard show which one, like on a console.
                Pad? button = value switch { "\b" => Pad.X, " " => Pad.Y, "done" => Pad.Menu, _ => null };
                var (r, c) = (_keys.Count, keys.Count);
                if (button is { } pad)
                {
                    var both = new Grid();
                    both.Children.Add(face);
                    var mark = PadFace(pad, () => IsKeyFocused(r, c) ? Ink : White);
                    mark.HorizontalAlignment = HorizontalAlignment.Right;
                    mark.Margin = new Thickness(0, 0, 18, 0);
                    mark.Opacity = 0.7;
                    both.Children.Add(mark);
                    face = both;
                }
                var key = new Border
                {
                    Width = value switch { "\b" => 154, " " => 520, "done" => 278, _ => 72 },
                    Height = 64, CornerRadius = new CornerRadius(16), Child = face,
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(key, value switch { "\b" => "Delete", " " => "Space", "done" => "Done", _ => value });
                Clickable(key, () => { _keyRow = r; _keyCol = c; RefreshKeys(); PressKey(); });
                panel.Children.Add(key);
                keys.Add((key, value));
            }
            KeyRows.Children.Add(panel);
            _keys.Add(keys);
        }
        RefreshKeys();
    }

    private void RefreshKeys()
    {
        for (var r = 0; r < _keys.Count; r++)
            for (var c = 0; c < _keys[r].Count; c++)
            {
                var (key, _) = _keys[r][c];
                var focused = IsKeyFocused(r, c);
                key.Background = focused ? White : Glass;
                switch (key.Child is Grid { Children: [var inside, ..] } ? inside : key.Child)
                {
                    case TextBlock t: t.Foreground = focused ? Ink : White; break;
                    case FontIcon i: i.Foreground = focused ? Ink : White; break;
                }
            }
        foreach (var (face, pad, ink) in _faces)
            if (face.Parent is Grid) face.Content = Face(pad, ink());
    }

    private bool IsKeyFocused(int row, int col) => _keysOpen && row == _keyRow && col == _keyCol;

    private void OpenKeys()
    {
        if (!_library) ShowPage(library: true);
        _searching = true;
        if (!_keysOpen)
        {
            _keysOpen = true;
            (_keyRow, _keyCol, _keyAt) = (2, 4, null); // G, in the middle: nothing is far
            Keyboard.Visibility = Visibility.Visible;
            Slide(Keyboard, from: new Vector3(0, 60, 0), show: true);
            UiSound.Play(UiSound.Kind.Open);
        }
        _zone = Zone.Keys;
        SearchCaret.Visibility = Visibility.Visible;
        Blink(SearchCaret, on: true);
        RefreshKeys();
        RefreshFocus();
        // Results stay visible above the keyboard
        LibraryGrid.Padding = new Thickness(88, 30, 88, 520);
    }

    private async void CloseKeys()
    {
        if (!_keysOpen) return;
        _keysOpen = false;
        Blink(SearchCaret, on: false);
        SearchCaret.Visibility = Visibility.Collapsed;
        LibraryGrid.Padding = new Thickness(88, 30, 88, 40);
        RefreshKeys();
        Slide(Keyboard, from: new Vector3(0, 40, 0), show: false);
        await Task.Delay(170);
        if (!_keysOpen) Keyboard.Visibility = Visibility.Collapsed;
    }

    private void KeysInput(Pad pad)
    {
        switch (pad)
        {
            // Over an edge it comes in at the other side, so no key is far. Held down it stops there.
            case Pad.Left or Pad.Right:
                var next = _keyCol + (pad == Pad.Left ? -1 : 1);
                var count = _keys[_keyRow].Count;
                if ((next < 0 || next >= count) && Held) { UiSound.Play(UiSound.Kind.Bump); return; }
                _keyCol = (next + count) % count;
                _keyAt = null;
                RefreshKeys();
                UiSound.Play(UiSound.Kind.Move);
                break;
            case Pad.Up or Pad.Down:
                var row = _keyRow + (pad == Pad.Up ? -1 : 1);
                if ((row < 0 || row >= _keys.Count) && Held) { UiSound.Play(UiSound.Kind.Bump); return; }
                row = (row + _keys.Count) % _keys.Count;
                // The key straight above or below, by where it sits, like a real keyboard. Going on up or down it keeps to
                // where it came from, also past the wide keys.
                var x = _keyAt ??= KeyCenter(_keys[_keyRow][_keyCol].Key);
                _keyCol = _keys[row].Select((k, i) => (Distance: Math.Abs(KeyCenter(k.Key) - x), i)).MinBy(k => k.Distance).i;
                _keyRow = row;
                RefreshKeys();
                UiSound.Play(UiSound.Kind.Move);
                break;
            case Pad.A: PressKey(); break;
            case Pad.X: TypeKey("\b"); Pulse(_keys[3][^1].Key); UiSound.Play(UiSound.Kind.Toggle); break;
            case Pad.Y: TypeKey(" "); Pulse(_keys[4][0].Key); UiSound.Play(UiSound.Kind.Toggle); break;
            case Pad.B or Pad.Menu: KeysDone(back: pad == Pad.B); break;
        }
    }

    private double KeyCenter(Border key) =>
        key.TransformToVisual(KeyRows).TransformPoint(new Windows.Foundation.Point(key.ActualWidth / 2, 0)).X;

    private void PressKey()
    {
        var (key, value) = _keys[_keyRow][_keyCol];
        Pulse(key);
        if (value == "done") { KeysDone(back: false); return; }
        UiSound.Play(UiSound.Kind.Toggle);
        TypeKey(value);
    }

    /// <summary>Done (or B): the keyboard goes and the highlight drops onto the first result. With nothing
    /// typed, B leaves search altogether.</summary>
    private void KeysDone(bool back)
    {
        if (_query.Trim().Length == 0) { CloseSearch(); return; }
        CloseKeys();
        _zone = _libraryGames.Count > 0 ? Zone.Grid : Zone.Bar;
        if (_zone == Zone.Bar) _barIndex = Array.IndexOf(BarOrder, BarItem.Search); // nothing found: A searches again
        _gridIndex = 0;
        RefreshFocus();
        UiSound.Play(back ? UiSound.Kind.Back : UiSound.Kind.Accept);
    }

    /// <summary>A panel comes in from where it lives (the keyboard from below, the menu from the right) and
    /// leaves the same way, faster than it came. Fades only with Windows animations off.</summary>
    private void Slide(UIElement element, Vector3 from, bool show)
    {
        var move = _c.CreateVector3KeyFrameAnimation();
        if (show) move.InsertKeyFrame(0, Animate ? from : Vector3.Zero);
        move.InsertKeyFrame(1, show || !Animate ? Vector3.Zero : from, EaseOut);
        move.Duration = TimeSpan.FromMilliseconds(show ? 340 : 160);
        move.Target = "Translation";
        var fade = _c.CreateScalarKeyFrameAnimation();
        if (show) fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, show ? 1 : 0, EaseOut);
        fade.Duration = TimeSpan.FromMilliseconds(show ? 220 : 150);
        fade.Target = "Opacity";
        element.StartAnimation(move);
        element.StartAnimation(fade);
    }

    /// <summary>The search caret blinks while the keyboard is up, on the compositor (no app code per blink).</summary>
    private void Blink(UIElement caret, bool on)
    {
        if (!on) { caret.StopAnimation(_blink ??= MakeBlink()); return; }
        caret.StartAnimation(_blink ??= MakeBlink());
    }

    private Microsoft.UI.Composition.ScalarKeyFrameAnimation? _blink;

    private Microsoft.UI.Composition.ScalarKeyFrameAnimation MakeBlink()
    {
        var blink = _c.CreateScalarKeyFrameAnimation();
        var step = _c.CreateStepEasingFunction();
        blink.InsertKeyFrame(0, 1);
        blink.InsertKeyFrame(0.5f, 0, step);
        blink.InsertKeyFrame(1, 1, step);
        blink.Duration = TimeSpan.FromMilliseconds(1060);
        blink.IterationBehavior = Microsoft.UI.Composition.AnimationIterationBehavior.Forever;
        blink.Target = "Opacity";
        return blink;
    }
}
