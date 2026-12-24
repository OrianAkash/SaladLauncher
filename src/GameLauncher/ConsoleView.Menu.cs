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
/// it is. Sleep, restart and shut down ask first, with Cancel picked.
/// </summary>
public sealed partial class ConsoleView
{
    private enum MenuItem { Turbo, Fps, Sounds, Music, Volume, StartWithWindows, Desktop, Sleep, Restart, ShutDown }

    private sealed record MenuRow(MenuItem Item, Grid Row, FontIcon Icon, TextBlock Label, FrameworkElement? Trailing);

    private readonly List<MenuRow> _menuRows = [];
    private int _menuIndex;
    private bool _menuOpen;
    private float _volume;
    private bool _volumeKnown;

    private void BuildMenu()
    {
        (MenuItem Item, string Glyph, string Text)[] rows =
        [
            (MenuItem.Turbo, "", "Turbo"),
            (MenuItem.Fps, "", "FPS counter"),
            (MenuItem.Sounds, "", "Sounds"),
            (MenuItem.Music, "\uE7F6", "Music"),
            (MenuItem.Volume, "", "Volume"),
            (MenuItem.StartWithWindows, "", "Start with Windows"),
            (MenuItem.Desktop, "", "Desktop mode"),
            (MenuItem.Sleep, "", "Sleep"),
            (MenuItem.Restart, "", "Restart"),
            (MenuItem.ShutDown, "", "Shut down"),
        ];
        foreach (var (item, glyph, text) in rows)
        {
            if (item == MenuItem.Desktop)
                MenuRows.Children.Add(new Border { Height = 1, Margin = new Thickness(22, 10, 22, 10), Background = Glass });
            var row = new Grid { Height = 66, CornerRadius = new CornerRadius(20), Padding = new Thickness(22, 0, 22, 0), ColumnSpacing = 18 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = new FontIcon { Glyph = glyph, FontSize = 22, IsTextScaleFactorEnabled = false };
            var label = new TextBlock
            {
                Text = text, FontSize = 23, VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false,
            };
            Grid.SetColumn(label, 1);
            row.Children.Add(icon);
            row.Children.Add(label);
            FrameworkElement? trailing = item switch
            {
                MenuItem.Turbo or MenuItem.Fps or MenuItem.Sounds or MenuItem.Music or MenuItem.StartWithWindows => MiniSwitch(),
                MenuItem.Volume => VolumeBar(),
                _ => null,
            };
            if (trailing is not null)
            {
                trailing.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(trailing, 2);
                row.Children.Add(trailing);
            }
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, text);
            var index = _menuRows.Count;
            row.Background = Clear;
            row.Tapped += (_, e) =>
            {
                e.Handled = true;
                _menuIndex = index;
                RefreshMenu();
                if (item == MenuItem.Volume) SetVolumeFromPointer(e);
                else ActivateMenu();
                Focus(FocusState.Programmatic);
            };
            MenuRows.Children.Add(row);
            _menuRows.Add(new MenuRow(item, row, icon, label, trailing));
        }
    }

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

    private static StackPanel VolumeBar()
    {
        var track = new Grid { Width = 170, Height = 8, CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center };
        track.Children.Add(new Border());                                                         // the track
        track.Children.Add(new Border { HorizontalAlignment = HorizontalAlignment.Left, Width = 0 }); // the level
        var number = new TextBlock
        {
            FontSize = 20, Width = 58, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            IsTextScaleFactorEnabled = false,
        };
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(number, FontNumeralAlignment.Tabular);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        bar.Children.Add(track);
        bar.Children.Add(number);
        return bar;
    }

    private bool MenuSwitchOn(MenuItem item) => item switch
    {
        MenuItem.Turbo => _host.ConsoleTurbo,
        MenuItem.Fps => FrameRate.Settings.On,
        MenuItem.Sounds => UiSound.On,
        MenuItem.Music => PcControls.Settings.Music,
        MenuItem.StartWithWindows => PcControls.AtSignIn == PcControls.SignIn.Console,
        _ => false,
    };

    private bool _startsWithWindows;

    private void RefreshMenu()
    {
        for (var i = 0; i < _menuRows.Count; i++)
        {
            var (item, row, icon, label, trailing) = _menuRows[i];
            var focused = i == _menuIndex;
            row.Background = focused ? White : Clear;
            var ink = focused ? Ink : White;
            icon.Foreground = label.Foreground = ink;
            // The FPS counter needs a one time permission set up from the desktop (it may need a sign out).
            var blocked = item == MenuItem.Fps && !FrameRate.Settings.On && !FrameRate.HasAccess();
            row.Opacity = blocked ? 0.45 : 1;

            if (trailing is Grid { Children: [Border track, Border knob] })
            {
                var on = item == MenuItem.StartWithWindows ? _startsWithWindows : MenuSwitchOn(item);
                track.Background = on ? TurboGreen : focused ? new SolidColorBrush(Windows.UI.Color.FromArgb(0x29, 0, 0, 0)) : Glass;
                knob.Background = on ? KnobOn : focused ? new SolidColorBrush(Windows.UI.Color.FromArgb(0x8C, 0, 0, 0)) : KnobOff;
                knob.Margin = new Thickness(on ? 27 : 3, 0, 0, 0);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, $"{label.Text} {(on ? "on" : "off")}");
            }
            else if (trailing is StackPanel { Children: [Grid { Children: [Border back, Border level] }, TextBlock number] })
            {
                back.Background = focused ? new SolidColorBrush(Windows.UI.Color.FromArgb(0x29, 0, 0, 0)) : Glass;
                level.Background = focused ? Ink : White;
                level.Width = _volumeKnown ? Math.Round(170 * _volume) : 0;
                number.Text = _volumeKnown ? $"{Math.Round(_volume * 100)}" : "";
                number.Foreground = ink;
            }
        }
    }

    internal void OpenMenu()
    {
        if (_menuOpen) return;
        _menuOpen = true;
        CloseAsk();
        var volume = PcControls.Volume();
        (_volumeKnown, _volume) = volume is { } v ? (true, v.Muted ? 0 : v.Level) : (false, 0);
        _startsWithWindows = PcControls.AtSignIn == PcControls.SignIn.Console;
        _menuIndex = 0;
        RefreshMenu();
        Tick();
        MenuLayer.Visibility = Visibility.Visible;
        Slide(MenuPanel, from: new Vector3(80, 0, 0), show: true);
        FadeElement(MenuDim, show: true);
        UiSound.Play(UiSound.Kind.Open);
    }

    private async void CloseMenu(bool instant = false)
    {
        if (!_menuOpen && !instant) return;
        _menuOpen = false;
        if (instant) { MenuLayer.Visibility = Visibility.Collapsed; return; }
        Slide(MenuPanel, from: new Vector3(60, 0, 0), show: false);
        FadeElement(MenuDim, show: false);
        UiSound.Play(UiSound.Kind.Close);
        await Task.Delay(170);
        if (!_menuOpen) MenuLayer.Visibility = Visibility.Collapsed;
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

    private void MenuInput(Pad pad)
    {
        var item = _menuRows[_menuIndex].Item;
        switch (pad)
        {
            case Pad.Up or Pad.Down:
                var next = _menuIndex + (pad == Pad.Up ? -1 : 1);
                if (next < 0 || next >= _menuRows.Count) { UiSound.Play(UiSound.Kind.Bump); return; }
                _menuIndex = next;
                RefreshMenu();
                UiSound.Play(UiSound.Kind.Move);
                break;
            case Pad.Left or Pad.Right when item == MenuItem.Volume:
                StepVolume(pad == Pad.Right ? 0.02f : -0.02f);
                break;
            case Pad.Left or Pad.Right when _menuRows[_menuIndex].Trailing is Grid:
                // Like a real switch: right is on, left is off.
                var on = item == MenuItem.StartWithWindows ? _startsWithWindows : MenuSwitchOn(item);
                if (on != (pad == Pad.Right)) ActivateMenu();
                else UiSound.Play(UiSound.Kind.Bump);
                break;
            case Pad.A: ActivateMenu(); break;
            case Pad.B or Pad.Menu: CloseMenu(); break;
            case Pad.Left or Pad.Right: UiSound.Play(UiSound.Kind.Bump); break;
        }
    }

    private void ActivateMenu()
    {
        var item = _menuRows[_menuIndex].Item;
        switch (item)
        {
            case MenuItem.Turbo:
                _host.ConsoleTurbo = !_host.ConsoleTurbo;
                RefreshStatus();
                break;
            case MenuItem.Fps:
                if (!FrameRate.Settings.On && !FrameRate.HasAccess()) { UiSound.Play(UiSound.Kind.Bump); return; }
                FrameRate.Settings.On = !FrameRate.Settings.On;
                FrameRate.SaveSettings();
                break;
            case MenuItem.Sounds:
                UiSound.On = !UiSound.On;
                PcControls.Settings.Sounds = UiSound.On;
                PcControls.SaveSettings();
                break;
            case MenuItem.Music:
                PcControls.Settings.Music = !PcControls.Settings.Music;
                PcControls.SaveSettings();
                if (PcControls.Settings.Music) PickMusicSoon(50);
                else StopMusic(0.4);
                break;
            case MenuItem.StartWithWindows:
                PcControls.AtSignIn = _startsWithWindows ? PcControls.SignIn.Nothing : PcControls.SignIn.Console;
                _startsWithWindows = PcControls.AtSignIn == PcControls.SignIn.Console;
                break;
            case MenuItem.Volume:
                return; // left and right
            case MenuItem.Desktop:
                UiSound.Play(UiSound.Kind.Back);
                CloseMenu(instant: true);
                _host.LeaveConsole();
                return;
            case MenuItem.Sleep: OpenAsk(PcControls.Power.Sleep); return;
            case MenuItem.Restart: OpenAsk(PcControls.Power.Restart); return;
            case MenuItem.ShutDown: OpenAsk(PcControls.Power.ShutDown); return;
        }
        Pulse(_menuRows[_menuIndex].Trailing ?? _menuRows[_menuIndex].Row);
        UiSound.Play(UiSound.Kind.Toggle);
        RefreshMenu();
    }

    private void StepVolume(float step)
    {
        if (!_volumeKnown) { UiSound.Play(UiSound.Kind.Bump); return; }
        var next = (float)Math.Round(Math.Clamp(_volume + step, 0, 1) * 50) / 50;
        if (next == _volume) { UiSound.Play(UiSound.Kind.Bump); return; }
        _volume = next;
        PcControls.SetVolume(next);
        RefreshMenu();
        UiSound.Play(UiSound.Kind.Move); // at the new loudness
    }

    private void SetVolumeFromPointer(TappedRoutedEventArgs e)
    {
        if (!_volumeKnown || _menuRows[_menuIndex].Trailing is not StackPanel { Children: [Grid track, ..] }) return;
        var x = e.GetPosition(track).X;
        if (x < -10 || x > track.ActualWidth + 10) return;
        _volume = (float)Math.Round(Math.Clamp(x / track.ActualWidth, 0, 1) * 50) / 50;
        PcControls.SetVolume(_volume);
        RefreshMenu();
        UiSound.Play(UiSound.Kind.Move);
    }

    // ---------- Asked first: sleep, restart, shut down ----------

    private bool _askOpen;
    private int _askIndex;
    private PcControls.Power _asking;
    private readonly List<Border> _askButtons = [];

    private void OpenAsk(PcControls.Power action)
    {
        _asking = action;
        (AskTitle.Text, AskBody.Text, var go) = action switch
        {
            PcControls.Power.Sleep => ("Put the PC to sleep", "Your games and apps stay open", "Sleep"),
            PcControls.Power.Restart => ("Restart the PC", "Apps still open will close, so save anything you are working on first", "Restart"),
            _ => ("Shut down the PC", "Apps still open will close, so save anything you are working on first", "Shut down"),
        };
        AskButtons.Children.Clear();
        _askButtons.Clear();
        foreach (var (text, index) in new[] { (go, 0), ("Cancel", 1) })
        {
            var button = new Border
            {
                Height = 60, MinWidth = 180, Padding = new Thickness(32, 0, 32, 0), CornerRadius = new CornerRadius(30),
                Child = new TextBlock
                {
                    Text = text, FontSize = 23, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center, TextLineBounds = TextLineBounds.Tight, IsTextScaleFactorEnabled = false,
                },
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, text);
            Clickable(button, () => { _askIndex = index; RefreshAsk(); AnswerAsk(); });
            AskButtons.Children.Add(button);
            _askButtons.Add(button);
        }
        _askIndex = 1; // Cancel: a stray press never turns the PC off
        _askOpen = true;
        RefreshAsk();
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

    private void CloseAsk()
    {
        if (!_askOpen) { AskLayer.Visibility = Visibility.Collapsed; return; }
        _askOpen = false;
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

    private async void AnswerAsk()
    {
        Pulse(_askButtons[_askIndex]);
        var go = _askIndex == 0;
        CloseAsk();
        if (!go) { UiSound.Play(UiSound.Kind.Back); return; }
        UiSound.Play(UiSound.Kind.Accept);
        CloseMenu();
        await Task.Delay(250); // let the sound and the menu finish
        PcControls.Do(_asking);
    }
}
