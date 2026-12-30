using System.Numerics;
using GameLauncher.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace GameLauncher;

/// <summary>
/// The quick menu (the controller's Menu button, or the menu button in the top bar): a glass panel from the
/// right with what you'd otherwise need the desktop for. Switches flip with A, or with left and right like a
/// real switch; volume moves with left and right, and each step clicks at the new loudness, so you hear where
/// it is, and A mutes it. Up from the first line comes to the last one, where Power is. What is changed rarely is one page
/// further in (Settings, Power), and B goes back. Sleep, restart and shut down ask first, the last two with Cancel picked.
/// Every line is a <see cref="MenuRow"/> that says what it shows and does itself; <see cref="BuildMenu"/> lists them.
/// </summary>
public sealed partial class ConsoleView
{
    /// <summary>One line of the menu. What it is follows from what it is given: <see cref="On"/> makes it a switch,
    /// <see cref="Level"/> a bar, <see cref="Checked"/> one of a list, <see cref="Opens"/> the way to another page,
    /// <see cref="Value"/> puts words at its end (before the arrow, if it opens a page).</summary>
    private sealed class MenuRow(string glyph, Func<string> text)
    {
        public MenuRow(string glyph, string text) : this(glyph, () => text) { }

        public string Glyph { get; } = glyph;
        /// <summary>Another icon for how it is now, or null for its own.</summary>
        public Func<string?>? GlyphNow { get; init; }
        public Func<string> Text { get; } = text;
        /// <summary>A switch: whether it is on. <see cref="Act"/> flips it.</summary>
        public Func<bool>? On { get; init; }
        /// <summary>A bar: 0 to 1, or null when there is nothing to set.</summary>
        public Func<float?>? Level { get; init; }
        /// <summary>One of a list: a check at its end while this is true.</summary>
        public Func<bool>? Checked { get; init; }
        /// <summary>A second, quieter line under the words.</summary>
        public string? Under { get; init; }
        /// <summary>A few words at the end of the line.</summary>
        public Func<string>? Value { get; init; }
        /// <summary>A on it, or a click.</summary>
        public Action? Act { get; init; }
        /// <summary>Left (-1) and right (1) on it, for a bar or a list of things to pick from.</summary>
        public Action<int>? Step { get; init; }
        /// <summary>A click on the bar, 0 to 1.</summary>
        public Action<float>? SetLevel { get; init; }
        /// <summary>The page A opens.</summary>
        public MenuPage? Opens { get; init; }
        /// <summary>Left out while this is false (looked at whenever the page is shown, or RebuildMenu is called).</summary>
        public Func<bool>? Shown { get; init; }
        /// <summary>Greyed out: A only gives the thud.</summary>
        public Func<bool>? Blocked { get; init; }
        /// <summary>A hairline above it: another kind of thing starts here.</summary>
        public bool Rule { get; init; }
        /// <summary>Its own content instead of the icon and the words, for a line that shows more (what is playing). It gets
        /// told whether the highlight is on it, to pick its ink, every time the menu is refreshed.</summary>
        public Func<(FrameworkElement Content, Action<bool> Refresh)>? Custom { get; init; }
        public double Height { get; init; } = RowHigh;

        // On screen, while its page is
        public Grid? Row;
        public FrameworkElement? Icon;
        public TextBlock? Label;
        public FrameworkElement? Trailing;
        public Action<bool>? Refresh;
    }

    /// <summary>A page of the menu. The first one has the time and the date over it instead of a title.</summary>
    private sealed class MenuPage(string? title)
    {
        public string? Title { get; } = title;
        public List<MenuRow> Rows { get; } = [];
        /// <summary>The line the highlight starts on, if not the first.</summary>
        public Func<MenuRow?>? Start { get; set; }
        public void Add(params MenuRow[] rows) => Rows.AddRange(rows);
        /// <summary>Before its rows are shown: look up what they need.</summary>
        public Action? Opening { get; set; }
        /// <summary>The line the highlight was on when another page opened over it.</summary>
        public MenuRow? At;
    }

    private readonly MenuPage _mainMenu = new(null), _settingsMenu = new("Settings"), _powerMenu = new("Power");
    private readonly List<MenuPage> _menuPath = []; // the pages open now, the last one on screen
    private readonly List<MenuRow> _menuRows = [];  // the lines on screen
    private int _menuIndex;
    private bool _menuOpen;
    private float _volume;
    private bool _volumeKnown, _muted;
    private PcControls.SignIn _atSignIn;

    /// <summary>A line of the menu, one with a second line under the words, and the bar of a level.</summary>
    private const double RowHigh = 66, RowHighTwo = 88, LevelWide = 190;

    private void TakeVolume((float Level, bool Muted)? volume) =>
        (_volumeKnown, _volume, _muted) = volume is { } v ? (true, v.Level, v.Muted) : (false, 0, false);

    private void BuildMenu()
    {
        _mainMenu.Opening = () => TakeVolume(PcControls.Volume());
        var volumeRow = new MenuRow("\uE767", () => _muted ? "Muted" : "Volume")
        {
            GlyphNow = () => _muted ? "\uE74F" : null,
            Level = () => _volumeKnown ? _volume : null,
            Act = Mute,
            Step = way => StepVolume(way * 0.02f),
            SetLevel = level => SetVolume((float)Math.Round(level * 50) / 50),
            Rule = true,
        };
        // On the volume, also with music playing above it: left and right are the volume the moment the menu opens, and
        // never another song by accident.
        _mainMenu.Start = () => volumeRow;
        _mainMenu.Add(
            NowRow(),
            volumeRow,
            SoundRow(),
            new MenuRow("\uE7FC", "Turbo")
            {
                Rule = true,
                On = () => _host.ConsoleTurbo,
                Act = FlipTurbo,
            },
            new MenuRow("\uEC4A", "FPS counter")
            {
                On = () => FrameRate.Settings.On,
                Act = () => { FrameRate.Settings.On = !FrameRate.Settings.On; FrameRate.SaveSettings(); },
                // It needs a one time permission set up from the desktop (it may need a sign out).
                Blocked = () => !FrameRate.Settings.On && !FrameRate.HasAccess(),
            },
            HdrRow(),
            new MenuRow(TrophyGlyph, "Achievements") { Rule = true, Act = () => { CloseMenu(); OpenAllAchievements(); } },
            new MenuRow("\uE713", "Settings") { Opens = _settingsMenu },
            UpdateRow(),
            new MenuRow("\uE73F", "Desktop mode")
            {
                Act = () =>
                {
                    UiSound.Play(UiSound.Kind.Back);
                    CloseMenu(instant: true);
                    _host.LeaveConsole();
                },
            },
            new MenuRow("\uE7E8", "Power") { Opens = _powerMenu });

        _settingsMenu.Opening = () =>
        {
            _atSignIn = PcControls.AtSignIn;
            if (!_checkingUpdate) _updateSays = "";
            if (!_looking) _lookSays = "";
        };
        _settingsMenu.Add(
            new MenuRow("\uE8D6", "Sounds")
            {
                On = () => UiSound.On,
                Act = () => Keep(s => s.Sounds = UiSound.On = !UiSound.On),
            },
            new MenuRow("\uE7F6", "Music")
            {
                On = () => PcControls.Settings.Music,
                Act = () =>
                {
                    Keep(s => s.Music = !s.Music);
                    if (PcControls.Settings.Music) PickMusicSoon(50);
                    else StopMusic(0.4);
                },
            },
            new MenuRow("\uE877", "Vibration")
            {
                On = () => PcControls.Settings.Vibration,
                Act = () => Keep(s => s.Vibration = !s.Vibration),
            },
            new MenuRow("\uE740", "Start in Console Mode")
            {
                On = () => PcControls.Settings.StartInConsole,
                Act = () => Keep(s => s.StartInConsole = !s.StartInConsole),
            },
            // The same one choice as on the desktop's settings page
            new MenuRow("\uE7F4", "When Windows starts")
            {
                Value = () => _atSignIn switch { PcControls.SignIn.Console => "Console mode", PcControls.SignIn.Tray => "Wait in the tray", _ => "Nothing" },
                Step = way => PickSignIn(Array.IndexOf(SignInChoices, _atSignIn) + way),
                Act = () => PickSignIn((Array.IndexOf(SignInChoices, _atSignIn) + 1) % SignInChoices.Length),
            });
        AddIdleSettings(); // ConsoleView.Idle.cs

        _powerMenu.Add(
            new MenuRow("\uE708", "Sleep") { Act = () => AskPower(PcControls.Power.Sleep) },
            new MenuRow("\uE72C", "Restart") { Act = () => AskPower(PcControls.Power.Restart) },
            new MenuRow("\uE7E8", "Shut down") { Act = () => AskPower(PcControls.Power.ShutDown) });
    }

    private static readonly PcControls.SignIn[] SignInChoices = [PcControls.SignIn.Nothing, PcControls.SignIn.Tray, PcControls.SignIn.Console];

    private void PickSignIn(int choice)
    {
        if (choice < 0 || choice >= SignInChoices.Length) { UiSound.Play(UiSound.Kind.Bump); return; }
        PcControls.AtSignIn = SignInChoices[choice];
        _atSignIn = PcControls.AtSignIn;
        RefreshMenu();
        UiSound.Play(UiSound.Kind.Move);
    }

    /// <summary>Changes one of console mode's own settings, and saves them.</summary>
    private static void Keep(Action<ConsoleSettings> change)
    {
        change(PcControls.Settings);
        PcControls.SaveSettings();
    }

    // ---------- Pages ----------

    /// <summary>Puts a page on screen, the highlight where it was on it.</summary>
    private void ShowMenuPage(MenuPage page)
    {
        page.Opening?.Invoke();
        MenuTitle.Text = page.Title ?? "";
        MenuTitle.Visibility = page.Title is null ? Visibility.Collapsed : Visibility.Visible;
        MenuTime.Visibility = page.Title is null ? Visibility.Visible : Visibility.Collapsed;
        MenuRows.Children.Clear();
        _menuRows.Clear();
        foreach (var row in ShownRows(page))
        {
            if (row.Rule && _menuRows.Count > 0)
                MenuRows.Children.Add(new Border { Height = 1, Margin = new Thickness(22, 10, 22, 10), Background = Glass });
            MakeRow(row, _menuRows.Count);
            MenuRows.Children.Add(row.Row);
            _menuRows.Add(row);
        }
        _menuIndex = Math.Max(0, page.At is { } at ? _menuRows.IndexOf(at) : 0);
        RefreshMenu();
        MenuScroll.ChangeView(null, 0, null, disableAnimation: true);
        if (_menuIndex > 0) DispatcherQueue.TryEnqueue(BringRowIntoView);
    }

    private static List<MenuRow> ShownRows(MenuPage page) => page.Rows.Where(r => r.Shown is not { } shown || shown()).ToList();

    /// <summary>What the menu shows changed, maybe also which lines there are. Nothing to do while it is closed: it looks
    /// afresh when it opens.</summary>
    private void MenuChanged()
    {
        if (!_menuOpen || _menuPath.Count == 0) return;
        var rows = ShownRows(_menuPath[^1]);
        if (rows.SequenceEqual(_menuRows)) RefreshMenu();
        else if (rows.Count > 0) RebuildMenu();
        else if (_menuPath.Count > 1) // nothing left on this page
        {
            _menuPath.RemoveAt(_menuPath.Count - 1);
            ShowMenuPage(_menuPath[^1]);
        }
    }

    /// <summary>A line came or went while the menu is open: the highlight stays on the line it was on.</summary>
    private void RebuildMenu()
    {
        if (!_menuOpen || _menuPath.Count == 0) return;
        var page = _menuPath[^1];
        var on = _menuIndex < _menuRows.Count ? _menuRows[_menuIndex] : null;
        var rows = ShownRows(page);
        page.At = on is not null && rows.Contains(on) ? on : rows.ElementAtOrDefault(Math.Min(_menuIndex, rows.Count - 1));
        ShowMenuPage(page);
    }

    private void MakeRow(MenuRow row, int index)
    {
        var line = new Grid { Height = row.Height, CornerRadius = new CornerRadius(20), Padding = new Thickness(22, 0, 22, 0), ColumnSpacing = 18, Background = Clear };
        (row.Row, row.Icon, row.Label, row.Trailing, row.Refresh) = (line, null, null, null, null);
        if (row.Custom is { } custom)
        {
            (var content, row.Refresh) = custom();
            line.Children.Add(content);
        }
        else
        {
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Icon = MakeIcon(row.Glyph, 24);
            row.Label = new TextBlock
            {
                FontSize = 28, VerticalAlignment = VerticalAlignment.Center, TextLineBounds = TextLineBounds.Tight, IsTextScaleFactorEnabled = false,
                TextTrimming = TextTrimming.Clip,
            };
            FrameworkElement words = row.Label;
            if (row.Under is { } second)
            {
                var under = new TextBlock
                {
                    Text = second, FontSize = 24, Opacity = 0.7, TextLineBounds = TextLineBounds.Tight, IsTextScaleFactorEnabled = false,
                    TextTrimming = TextTrimming.Clip,
                };
                row.Refresh = focused => under.Foreground = focused ? Ink : White;
                words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 15, Children = { row.Label, under } };
            }
            Grid.SetColumn(words, 1);
            line.Children.Add(row.Icon);
            line.Children.Add(words);
            row.Trailing = row.On is not null ? MiniSwitch()
                : row.Level is not null ? LevelBar()
                : row.Checked is not null ? new FontIcon { Glyph = "\uE73E", FontSize = 20, IsTextScaleFactorEnabled = false }
                : row is { Opens: not null, Value: not null } ? new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 14, Children = { ValueText(), new FontIcon { Glyph = "\uE76C", FontSize = 16, IsTextScaleFactorEnabled = false } },
                }
                : row.Opens is not null ? new FontIcon { Glyph = "\uE76C", FontSize = 16, IsTextScaleFactorEnabled = false }
                : row.Value is not null ? ValueText()
                : null;
            if (row.Trailing is { } trailing)
            {
                trailing.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(trailing, 2);
                line.Children.Add(trailing);
            }
        }
        line.Tapped += (_, e) =>
        {
            e.Handled = true;
            _menuIndex = index;
            RefreshMenu();
            if (row.Level is not null) SetLevelFromPointer(row, e);
            else ActivateMenu();
            Focus(FocusState.Programmatic);
        };
    }

    private static TextBlock ValueText() => new()
    {
        FontSize = 24, MaxWidth = 330, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextAlignment = TextAlignment.Right,
        TextLineBounds = TextLineBounds.Tight, VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false,
    };

    /// <summary>The same switch as the top bar's Turbo mark: a capsule with a ball, green when on.</summary>
    private static Grid MiniSwitch()
    {
        var track = new Border { CornerRadius = new CornerRadius(15) };
        var knob = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Left };
        var s = new Grid { Width = 54, Height = 30 };
        s.Children.Add(track);
        s.Children.Add(knob);
        return s;
    }

    private static StackPanel LevelBar()
    {
        var track = new Grid { Width = LevelWide, Height = 8, CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center };
        track.Children.Add(new Border());                                                         // the track
        track.Children.Add(new Border { HorizontalAlignment = HorizontalAlignment.Left, Width = 0 }); // the level
        var number = new TextBlock
        {
            FontSize = 24, Width = 58, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            TextLineBounds = TextLineBounds.Tight, IsTextScaleFactorEnabled = false,
        };
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(number, FontNumeralAlignment.Tabular);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        bar.Children.Add(track);
        bar.Children.Add(number);
        return bar;
    }

    private static readonly SolidColorBrush TrackOnWhite = new(Windows.UI.Color.FromArgb(0x29, 0, 0, 0)), KnobOnWhite = new(Windows.UI.Color.FromArgb(0x8C, 0, 0, 0));

    private void RefreshMenu()
    {
        for (var i = 0; i < _menuRows.Count; i++)
        {
            var row = _menuRows[i];
            var focused = i == _menuIndex;
            row.Row!.Background = focused ? White : Clear;
            row.Row.Opacity = row.Blocked is { } blocked && blocked() ? 0.45 : 1;
            row.Refresh?.Invoke(focused);
            var ink = focused ? Ink : White;
            var text = row.Text();
            var says = text;
            if (row.Icon is not null) Tint(row.Icon, ink);
            if (row.GlyphNow is { } now && row.Icon is FontIcon sign) sign.Glyph = now() ?? row.Glyph;
            if (row.Label is not null) (row.Label.Foreground, row.Label.Text) = (ink, text);
            switch (row.Trailing)
            {
                case Grid { Children: [Border track, Border knob] }:
                    var on = row.On!();
                    track.Background = on ? TurboGreen : focused ? TrackOnWhite : Glass;
                    knob.Background = on ? KnobOn : focused ? KnobOnWhite : KnobOff;
                    knob.Margin = new Thickness(on ? 27 : 3, 0, 0, 0);
                    says = $"{text} {(on ? "on" : "off")}";
                    break;
                case StackPanel { Children: [Grid { Children: [Border back, Border level] }, TextBlock number] }:
                    var at = row.Level!();
                    back.Background = focused ? TrackOnWhite : Glass;
                    level.Background = ink;
                    level.Width = Math.Round(LevelWide * (at ?? 0));
                    level.Opacity = number.Opacity = _muted ? 0.4 : 1; // where it comes back to
                    number.Text = at is { } l ? $"{Math.Round(l * 100)}" : "";
                    number.Foreground = ink;
                    says = $"{text} {number.Text}";
                    break;
                case TextBlock value:
                    value.Text = row.Value!();
                    value.Foreground = ink;
                    says = $"{text} {value.Text}";
                    break;
                case StackPanel { Children: [TextBlock end, FontIcon arrow] }:
                    end.Text = row.Value!();
                    end.Foreground = arrow.Foreground = ink;
                    says = $"{text} {end.Text}";
                    break;
                case FontIcon more:
                    more.Foreground = ink;
                    if (row.Checked is not { } picked) break;
                    more.Opacity = picked() ? 1 : 0;
                    says = $"{text} {row.Under}{(picked() ? ", in use" : "")}";
                    break;
            }
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row.Row, says);
        }
    }

    internal void OpenMenu()
    {
        if (_menuOpen) return;
        _menuOpen = true;
        CloseAsk(instant: true);
        _mainMenu.At = _mainMenu.Start?.Invoke();
        _menuPath.Clear();
        _menuPath.Add(_mainMenu);
        Tick();
        ShowMenuPage(_mainMenu);
        MenuLayer.Visibility = Visibility.Visible;
        Slide(MenuPanel, from: new Vector3(80, 0, 0), show: true);
        FadeElement(MenuDim, show: true);
        UiSound.Play(UiSound.Kind.Open);
        FollowPc();
    }

    private async void CloseMenu(bool instant = false)
    {
        if (!_menuOpen && !instant) return;
        _menuOpen = false;
        FollowPc();
        if (instant) { MenuLayer.Visibility = Visibility.Collapsed; return; }
        Slide(MenuPanel, from: new Vector3(60, 0, 0), show: false);
        FadeElement(MenuDim, show: false);
        UiSound.Play(UiSound.Kind.Close);
        await Task.Delay(170);
        if (!_menuOpen) MenuLayer.Visibility = Visibility.Collapsed;
    }

    private void OpenMenuPage(MenuPage page)
    {
        _menuPath[^1].At = _menuRows[_menuIndex];
        page.At = page.Start?.Invoke();
        _menuPath.Add(page);
        ShowMenuPage(page);
        UiSound.Play(UiSound.Kind.Accept);
    }

    private void MenuDim_Tapped(object sender, TappedRoutedEventArgs e) => CloseMenu();

    private void FadeElement(UIElement element, bool show)
    {
        var fade = _c.CreateScalarKeyFrameAnimation();
        if (show) fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, show ? 1 : 0, EaseOut);
        fade.Duration = TimeSpan.FromMilliseconds(show ? 220 : 150);
        fade.Target = "Opacity";
        element.StartAnimation(fade);
    }

    private void BringRowIntoView()
    {
        if (_menuIndex >= _menuRows.Count || _menuRows[_menuIndex].Row is not { } row || MenuScroll.ScrollableHeight <= 0) return;
        var top = row.TransformToVisual(MenuRows).TransformPoint(default).Y;
        var (from, room) = (MenuScroll.VerticalOffset, MenuScroll.ViewportHeight);
        if (top < from) MenuScroll.ChangeView(null, _menuIndex == 0 ? 0 : top, null, disableAnimation: true);
        else if (top + row.ActualHeight > from + room) MenuScroll.ChangeView(null, top + row.ActualHeight - room, null, disableAnimation: true);
    }

    // ---------- Input ----------

    private void MenuInput(Pad pad)
    {
        var row = _menuRows[_menuIndex];
        switch (pad)
        {
            case Pad.Up or Pad.Down:
                // Over an end it goes on at the other one, so Power is one press away. Held down it stops there.
                var next = _menuIndex + (pad == Pad.Up ? -1 : 1);
                if ((next < 0 || next >= _menuRows.Count) && (Held || _menuRows.Count == 1)) { UiSound.Play(UiSound.Kind.Bump); return; }
                _menuIndex = (next + _menuRows.Count) % _menuRows.Count;
                RefreshMenu();
                BringRowIntoView();
                UiSound.Play(UiSound.Kind.Move);
                break;
            case Pad.Left or Pad.Right when row.Step is { } step:
                step(pad == Pad.Right ? 1 : -1);
                break;
            case Pad.Left or Pad.Right when row.On is { } on:
                // Like a real switch: right is on, left is off.
                if (on() != (pad == Pad.Right)) ActivateMenu();
                else UiSound.Play(UiSound.Kind.Bump);
                break;
            case Pad.A: ActivateMenu(); break;
            case Pad.B when _menuPath.Count > 1:
                _menuPath.RemoveAt(_menuPath.Count - 1);
                ShowMenuPage(_menuPath[^1]);
                UiSound.Play(UiSound.Kind.Back);
                break;
            case Pad.B or Pad.Menu: CloseMenu(); break;
            case Pad.Left or Pad.Right: UiSound.Play(UiSound.Kind.Bump); break;
        }
    }

    private void ActivateMenu()
    {
        var row = _menuRows[_menuIndex];
        if (row.Blocked is { } blocked && blocked()) { UiSound.Play(UiSound.Kind.Bump); return; }
        if (row.Opens is { } page) { OpenMenuPage(page); return; }
        if (row.Act is not { } act) return; // left and right
        act();
        if (row.On is null || !_menuOpen) return; // what it did shows elsewhere
        Pulse(row.Trailing ?? row.Row!);
        UiSound.Play(UiSound.Kind.Toggle);
        RefreshMenu();
    }

    private void StepVolume(float step)
    {
        if (!_volumeKnown) { UiSound.Play(UiSound.Kind.Bump); return; }
        SetVolume((float)Math.Round(Math.Clamp(_volume + step, 0, 1) * 50) / 50);
    }

    private void SetVolume(float next)
    {
        if (!_volumeKnown || next == _volume && !_muted) { UiSound.Play(UiSound.Kind.Bump); return; }
        (_volume, _muted) = (next, false);
        PcControls.SetVolume(next);
        RefreshMenu();
        UiSound.Play(UiSound.Kind.Move); // at the new loudness
    }

    private void Mute()
    {
        if (!_volumeKnown) { UiSound.Play(UiSound.Kind.Bump); return; }
        _muted = !_muted;
        PcControls.SetMuted(_muted);
        RefreshMenu();
        if (!_muted) UiSound.Play(UiSound.Kind.Toggle);
    }

    private static void SetLevelFromPointer(MenuRow row, TappedRoutedEventArgs e)
    {
        if (row.Trailing is not StackPanel { Children: [Grid track, ..] }) return;
        var x = e.GetPosition(track).X;
        if (x < -10 || x > track.ActualWidth + 10) return;
        row.SetLevel?.Invoke((float)Math.Clamp(x / track.ActualWidth, 0, 1));
    }

    // ---------- Asked first ----------

    private bool _askOpen;
    private int _askIndex;
    private Action? _askYes;
    private readonly List<Border> _askButtons = [];

    /// <summary>Restarting and shutting down don't wait for apps that would rather stay open (nobody could answer them from
    /// the couch), so the question says what that means, and the game goes first, the way Close game does it.</summary>
    private void AskPower(PcControls.Power action)
    {
        var open = _running ?? (_follow is { Started: true } ? _pending : null);
        var lost = open is null ? "Every open app closes, and anything not saved is lost"
            : $"{open.Name} and every other open app close, and anything not saved is lost";
        var (title, body, go) = action switch
        {
            PcControls.Power.Sleep => ("Put the PC to sleep", "Your games and apps stay open", "Sleep"),
            PcControls.Power.Restart => ("Restart the PC", lost, "Restart"),
            _ => ("Shut down the PC", lost, "Shut down"),
        };
        Ask(title, body, go, async () =>
        {
            CloseMenu();
            if (action != PcControls.Power.Sleep)
            {
                if (_follow is { } game && (_running is not null || game.Started) && !_closing)
                {
                    _closing = true;
                    RefreshRunning();
                    await game.CloseAsync(); // one that Windows won't let us close goes with the PC
                }
                // Apps aren't told about a shutdown that doesn't wait for them, and the launcher's helpers are apps too.
                await _host.PutBack();
            }
            await Task.Delay(250); // let the sound and the menu finish
            PcControls.Do(action);
        }, pick: action == PcControls.Power.Sleep ? 0 : 1); // nothing is lost by sleeping: A twice does it
    }

    /// <summary>A question over everything, with Cancel picked: a stray press never does it.</summary>
    /// <param name="yes">What happens when <paramref name="go"/> is pressed.</param>
    /// <param name="pick">Which button the highlight starts on: 0 is <paramref name="go"/>, where nothing can be lost by it.</param>
    private void Ask(string title, string body, string go, Action yes, string no = "Cancel", int pick = 1)
    {
        _failed = null;
        (AskTitle.Text, AskBody.Text, _askYes) = (title, body, yes);
        AskButtons.Children.Clear();
        _askButtons.Clear();
        foreach (var (text, index) in new[] { (go, 0), (no, 1) })
        {
            var button = new Border
            {
                Height = 60, MinWidth = 180, Padding = new Thickness(32, 0, 32, 0), CornerRadius = new CornerRadius(30),
                Child = new TextBlock
                {
                    Text = text, FontSize = 26, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center, TextLineBounds = TextLineBounds.Tight, IsTextScaleFactorEnabled = false,
                },
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, text);
            Clickable(button, () => { _askIndex = index; RefreshAsk(); AnswerAsk(); });
            AskButtons.Children.Add(button);
            _askButtons.Add(button);
        }
        _askIndex = pick;
        _askOpen = true;
        _asks++;
        RefreshAsk();
        AskLayer.IsHitTestVisible = true;
        AskLayer.Visibility = Visibility.Visible;
        FadeElement(AskLayer, show: true);
        UiSound.Play(UiSound.Kind.Open);
    }

    private void RefreshAsk()
    {
        for (var i = 0; i < _askButtons.Count; i++)
        {
            var focused = i == _askIndex;
            _askButtons[i].Background = focused ? White : Glass;
            if (_askButtons[i].Child is TextBlock t) t.Foreground = focused ? Ink : White;
        }
    }

    private int _asks; // one that came up while the last one still fades stays

    /// <summary>It fades away; what was picked is done meanwhile.</summary>
    private async void CloseAsk(bool instant = false)
    {
        var open = _askOpen;
        _askOpen = false;
        _failed = null;
        if (!open && !instant) return;
        var ask = ++_asks;
        AskLayer.IsHitTestVisible = false;
        if (!instant)
        {
            FadeElement(AskLayer, show: false);
            await Task.Delay(160);
            if (ask != _asks) return;
        }
        AskLayer.Visibility = Visibility.Collapsed;
    }

    private void AskInput(Pad pad)
    {
        switch (pad)
        {
            case Pad.Left or Pad.Right:
                var next = _askIndex + (pad == Pad.Left ? -1 : 1);
                if (next < 0 || next > 1) { UiSound.Play(UiSound.Kind.Bump); return; }
                _askIndex = next;
                RefreshAsk();
                UiSound.Play(UiSound.Kind.Move);
                break;
            case Pad.A: AnswerAsk(); break;
            case Pad.B: _askIndex = 1; AnswerAsk(); break;
        }
    }

    private void AnswerAsk()
    {
        Pulse(_askButtons[_askIndex]);
        var go = _askIndex == 0;
        CloseAsk();
        if (!go) { UiSound.Play(UiSound.Kind.Back); return; }
        UiSound.Play(UiSound.Kind.Accept);
        _askYes?.Invoke();
    }
}
