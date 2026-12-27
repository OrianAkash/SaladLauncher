using System.Numerics;
using GameLauncher.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace GameLauncher;

/// <summary>
/// Something went wrong, or is worth knowing: a plate at the top of the screen, large enough for the couch. On the desktop the
/// window's own toast says it (MainWindow.ShowToast), which is too small here and has buttons a controller can't reach.
/// Any press closes it and still does what it always does; only B is for the message alone. Left alone it goes by itself,
/// counted from when somebody can see it: one that comes up while a game is in front waits for them.
/// </summary>
public sealed partial class ConsoleView
{
    private const int MessageSeconds = 6, ErrorSeconds = 12;
    private const int TooSoon = 500; // ms: a press that was on its way already isn't about the message

    private Viewbox? _message;
    private Grid? _messageDesign;
    private Border? _messagePlate;
    private FontIcon? _messageIcon;
    private TextBlock? _messageTitle, _messageText;
    private DispatcherQueueTimer? _messageTimer;
    private long _messageAt;
    private int _messageTicket;

    /// <summary>A message is on screen, or waits behind a game.</summary>
    internal bool MessageShown { get; private set; }

    internal void Tell(string title, string? text, string glyph, Brush? color, bool error)
    {
        MakeMessage();
        _messageTicket++;
        (_messageTitle!.Text, _messageText!.Text) = (title, text ?? "");
        _messageText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        _messageIcon!.Glyph = glyph;
        _messageIcon.Foreground = color ?? White;
        _messageDesign!.Width = Design.Width;
        _message!.Visibility = Visibility.Visible;
        MessageShown = true;
        Slide(_messagePlate!, from: new Vector3(0, -28, 0), show: true);
        _messageTimer!.Interval = TimeSpan.FromSeconds(error ? ErrorSeconds : MessageSeconds);
        SeeMessage();
        Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(_messageTitle)
            ?.RaiseAutomationEvent(Microsoft.UI.Xaml.Automation.Peers.AutomationEvents.LiveRegionChanged);
    }

    /// <summary>The window is in front, so somebody can read it: from now on it is counted.</summary>
    private void SeeMessage()
    {
        _messageTimer?.Stop();
        if (!MessageShown || !_windowActive && _start is null) return;
        _messageAt = Environment.TickCount64;
        _messageTimer!.Start();
    }

    /// <summary>A press while one is up. True when closing it was all the press was for.</summary>
    private bool MessageTakes(Pad pad)
    {
        if (!MessageShown || !_windowActive && _start is null || _host.PadRepeats || _keyRepeats || Environment.TickCount64 - _messageAt < TooSoon) return false;
        CloseMessage();
        if (pad != Pad.B) return false;
        UiSound.Play(UiSound.Kind.Close);
        return true;
    }

    private async void CloseMessage(bool instant = false)
    {
        if (!MessageShown) return;
        MessageShown = false;
        _messageTimer!.Stop();
        var ticket = ++_messageTicket;
        if (!instant)
        {
            Slide(_messagePlate!, from: new Vector3(0, -20, 0), show: false);
            await Task.Delay(170);
            if (ticket != _messageTicket) return; // the next one is up
        }
        _message!.Visibility = Visibility.Collapsed;
    }

    // ---------- A hint at the bottom ----------

    private Viewbox? _hint;
    private TextBlock? _hintText;
    private int _hintTicket;

    /// <summary>One line at the bottom, for as long as it is of use: behind the window it is about.</summary>
    private void ShowHint(string text)
    {
        if (_hint is null)
        {
            _hintText = new TextBlock { FontSize = 26, Foreground = White, IsTextScaleFactorEnabled = false };
            var plate = Plate(_hintText, new Thickness(30, 16, 30, 18));
            (plate.VerticalAlignment, plate.Margin) = (VerticalAlignment.Bottom, new Thickness(0, 0, 0, 40));
            _hint = new Viewbox { Stretch = Stretch.Uniform, Child = new Grid { Width = 1920, Height = 1080, Children = { plate } }, IsHitTestVisible = false };
            MessageLayer.Children.Add(_hint);
        }
        _hintTicket++;
        _hintText!.Text = text;
        _hint.Visibility = Visibility.Visible;
        FadeTo(_hint, 1, 300, from: 0);
    }

    private async void HideHint()
    {
        if (_hint is not { Visibility: Visibility.Visible }) return;
        var ticket = ++_hintTicket;
        FadeTo(_hint, 0, 160);
        await Task.Delay(180);
        if (ticket == _hintTicket) _hint.Visibility = Visibility.Collapsed;
    }

    /// <summary>Made the first time there is something to say.</summary>
    private void MakeMessage()
    {
        if (_message is not null) return;
        _messageIcon = new FontIcon { FontSize = 32, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 0, 0), IsTextScaleFactorEnabled = false };
        _messageTitle = new TextBlock
        {
            FontSize = 30, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontStretch = Windows.UI.Text.FontStretch.SemiCondensed,
            Foreground = White, TextWrapping = TextWrapping.Wrap, IsTextScaleFactorEnabled = false,
        };
        _messageText = new TextBlock { FontSize = 24, Foreground = White, Opacity = 0.8, TextWrapping = TextWrapping.Wrap, MaxLines = 4, IsTextScaleFactorEnabled = false };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(_messageTitle, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        var words = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { _messageTitle, _messageText } };
        var line = new Grid { ColumnSpacing = 20 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(words, 1);
        words.MaxWidth = 720;
        line.Children.Add(_messageIcon);
        line.Children.Add(words);
        _messagePlate = Plate(line, new Thickness(28, 22, 34, 24));
        // Under the middle of the top bar, where nothing is: the row and Play stay as they are.
        (_messagePlate.VerticalAlignment, _messagePlate.Margin) = (VerticalAlignment.Top, new Thickness(0, 36, 0, 0));
        _messagePlate.Tapped += (_, e) => { e.Handled = true; CloseMessage(); };
        _messageDesign = new Grid { Width = 1920, Height = 1080, Children = { _messagePlate } };
        _message = new Viewbox { Stretch = Stretch.Uniform, Child = _messageDesign, Visibility = Visibility.Collapsed };
        MessageLayer.Children.Add(_message);
        _messageTimer = DispatcherQueue.CreateTimer();
        _messageTimer.IsRepeating = false;
        _messageTimer.Tick += (_, _) => CloseMessage();
    }

    /// <summary>The glass everything that lies over the page is on.</summary>
    private static Border Plate(UIElement content, Thickness padding) => new()
    {
        HorizontalAlignment = HorizontalAlignment.Center, CornerRadius = new CornerRadius(28), Padding = padding, Child = content,
        BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)),
        Background = new AcrylicBrush
        {
            TintColor = Windows.UI.Color.FromArgb(0xFF, 0x10, 0x12, 0x16), TintOpacity = 0.62, TintLuminosityOpacity = 0.9,
            FallbackColor = Windows.UI.Color.FromArgb(0xFF, 0x16, 0x18, 0x1D),
        },
    };
}
