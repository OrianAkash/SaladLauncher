using System.Runtime.InteropServices.WindowsRuntime;
using GameLauncher.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace GameLauncher;

/// <summary>
/// Music from other apps (Services/NowPlaying.cs), Spotify first of all.
/// - At the top of the quick menu, while an app has something: its picture, the song and who it is by. A plays or pauses,
///   left and right go to the song before or after. It follows along while the menu is open.
/// - Console mode's own music makes room while another app plays, and comes back once that has been quiet for a moment
///   (long enough that the pause between two songs doesn't bring it in).
/// </summary>
public sealed partial class ConsoleView
{
    private NowPlaying.Track? _track; // what the menu shows
    private int _trackTicket;
    private bool? _othersPlay;        // another app plays something. Null until Windows said so

    private void FollowMusicApps() => NowPlaying.Changed += () => DispatcherQueue.TryEnqueue(MusicAppsChanged);

    private void MusicAppsChanged()
    {
        if (!_awake) return;
        if (NowPlaying.Playing is { } play && play != _othersPlay)
        {
            var first = _othersPlay is null;
            _othersPlay = play;
            if (play) StopMusic(0.8);
            else if (!first) PickMusicSoon(2500);
            else if (_musicWait is not { IsRunning: true }) PickMusicSoon(50); // it had been waiting for this
        }
        TakeTrack();
    }

    private async void TakeTrack()
    {
        var ticket = ++_trackTicket;
        if (NowPlaying.Now is null && _track is not null && _menuOpen)
        {
            // A browser is gone for a moment between two videos: the lines under it shouldn't move up and down for that.
            await Task.Delay(1500);
            if (ticket != _trackTicket) return;
        }
        if (NowPlaying.Now == _track) return;
        _track = NowPlaying.Now;
        MenuChanged();
    }

    private async void PressMusic(NowPlaying.Press press, UIElement? button = null)
    {
        var can = _track is { } track && press switch
        {
            NowPlaying.Press.Previous => track.CanPrevious,
            NowPlaying.Press.Next => track.CanNext,
            _ => track.CanPlay,
        };
        if (!can) { UiSound.Play(UiSound.Kind.Bump); return; }
        if (button is not null) Pulse(button);
        UiSound.Play(press == NowPlaying.Press.PlayOrPause ? UiSound.Kind.Toggle : UiSound.Kind.Move);
        if (press == NowPlaying.Press.PlayOrPause)
        {
            _track = _track! with { Playing = !_track.Playing }; // at once; what the app makes of it follows
            RefreshMenu();
        }
        if (await NowPlaying.Send(press)) await Task.Delay(700); // it says yes before it has done it
        else UiSound.Play(UiSound.Kind.Bump);
        TakeTrack();
    }

    // ---------- Its line in the menu ----------

    private MenuRow NowRow()
    {
        UIElement? play = null, previous = null, next = null;
        return new MenuRow("\uE8D6", () => _track is { } t ? $"{t.Title} {t.Artist} {(t.Playing ? "playing" : "paused")}" : "")
        {
            Shown = () => _track is not null,
            Height = 124,
            Act = () => PressMusic(NowPlaying.Press.PlayOrPause, play),
            Step = way =>
            {
                // One song a press: holding left would run through all of them.
                if (_keyRepeats || _host.PadRepeats) return;
                PressMusic(way < 0 ? NowPlaying.Press.Previous : NowPlaying.Press.Next, way < 0 ? previous : next);
            },
            Custom = () =>
            {
                var card = NowCard(out previous, out play, out next, out var refresh);
                return (card, refresh);
            },
        };
    }

    private const double PictureSide = 92;

    private Grid NowCard(out UIElement previousButton, out UIElement playButton, out UIElement nextButton, out Action<bool> refresh)
    {
        var note = new FontIcon { Glyph = "\uE8D6", FontSize = 30, Opacity = 0.6, IsTextScaleFactorEnabled = false };
        var image = new ImageBrush { Stretch = Stretch.UniformToFill }; // the middle of a picture that isn't square
        var picture = new Border { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Background = image };
        var plate = new Grid { Width = PictureSide, Height = PictureSide, CornerRadius = new CornerRadius(14), Children = { note, picture } };

        var title = OneLine(24, bold: true);
        var artist = OneLine(19, bold: false);
        artist.Opacity = 0.72;
        var (previous, previousIcon) = Button("\uE892", 17, NowPlaying.Press.Previous, "Previous song");
        var (play, playIcon) = Button("\uF5B0", 20, NowPlaying.Press.PlayOrPause, "Play or pause");
        var (next, nextIcon) = Button("\uE893", 17, NowPlaying.Press.Next, "Next song");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(-14, 6, 0, -4), Children = { previous, play, next } };
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, artist, buttons } };
        Grid.SetColumn(words, 1);

        var card = new Grid
        {
            ColumnSpacing = 20, VerticalAlignment = VerticalAlignment.Center,
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } },
            Children = { plate, words },
        };

        refresh = focused =>
        {
            if (_track is not { } track) return;
            var ink = focused ? Ink : White;
            plate.Background = focused ? TrackOnWhite : Glass;
            note.Foreground = previousIcon.Foreground = playIcon.Foreground = nextIcon.Foreground = ink;
            Put(title, track.Title, ink);
            Put(artist, track.Artist, ink);
            artist.Visibility = track.Artist.Length > 0 || track.Title.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            playIcon.Glyph = track.Playing ? "\uF8AE" : "\uF5B0";
            (previousIcon.Opacity, playIcon.Opacity, nextIcon.Opacity) = (track.CanPrevious ? 1 : 0.35, track.CanPlay ? 1 : 0.35, track.CanNext ? 1 : 0.35);
            var cover = TrackPicture();
            if (!ReferenceEquals(image.ImageSource, cover)) image.ImageSource = cover;
            // Spotify's picture has a frame and its logo around the cover: only the cover shows.
            const double k = PictureSide / NowPlaying.CoverSide;
            (picture.Width, picture.Height) = track.Framed ? (NowPlaying.FramedSide * k, NowPlaying.FramedSide * k) : (PictureSide, PictureSide);
            picture.Margin = track.Framed ? new Thickness(-NowPlaying.CoverLeft * k, 0, -NowPlaying.CoverLeft * k, (NowPlaying.CoverSide - NowPlaying.FramedSide) * k) : default;
        };
        (previousButton, playButton, nextButton) = (previous, play, next);
        return card;

        (Border, FontIcon) Button(string glyph, double size, NowPlaying.Press press, string name)
        {
            var icon = new FontIcon { Glyph = glyph, FontSize = size, IsTextScaleFactorEnabled = false };
            var button = new Border { Width = 46, Height = 32, Background = Clear, Child = icon };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
            Clickable(button, () => PressMusic(press, button));
            return (button, icon);
        }
    }

    private byte[]? _pictureOf;
    private BitmapImage? _picture;

    /// <summary>The song's picture, kept while it is the same one.</summary>
    private BitmapImage? TrackPicture()
    {
        if (ReferenceEquals(_track?.Picture, _pictureOf)) return _picture;
        _pictureOf = _track?.Picture;
        _picture = null;
        if (_pictureOf is null) return null;
        _picture = new BitmapImage { DecodePixelHeight = (int)(PictureSide * 2.6) }; // sharp on a 4K screen, also the framed kind
        Load(_picture, _pictureOf);
        return _picture;

        static async void Load(BitmapImage image, byte[] file)
        {
            try
            {
                using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                await stream.WriteAsync(file.AsBuffer());
                stream.Seek(0);
                await image.SetSourceAsync(stream);
            }
            catch (Exception) { } // not a picture Windows can read: the note shows
        }
    }

    // ---------- One line of text of any length and script ----------

    /// <summary>A line that is as high as ever whatever is in it (some scripts are taller), and fades out where it is too
    /// long instead of being cut.</summary>
    private static TextBlock OneLine(double size, bool bold)
    {
        var line = new TextBlock
        {
            FontSize = size, FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            FontStretch = bold ? Windows.UI.Text.FontStretch.SemiCondensed : Windows.UI.Text.FontStretch.Normal,
            LineHeight = Math.Round(size * 1.25), LineStackingStrategy = LineStackingStrategy.BlockLineHeight, MaxLines = 1,
            TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.Clip, IsTextScaleFactorEnabled = false,
        };
        line.IsTextTrimmedChanged += (_, _) => FadeEnd(line);
        return line;
    }

    private static void Put(TextBlock line, string text, SolidColorBrush ink)
    {
        line.Tag = ink == White;
        if (line.Text != text)
        {
            line.Text = text;
            // Right to left scripts begin at the right, and run out at the left.
            line.FlowDirection = IsRightToLeft(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            line.FontSize = Math.Round(line.LineHeight / 1.25 * (IsTall(text) ? 0.76 : 1));
        }
        FadeEnd(line);
    }

    private static void FadeEnd(TextBlock line)
    {
        var ink = line.Tag is true ? White : Ink;
        if (!line.IsTextTrimmed) { line.Foreground = ink; return; }
        var end = ink.Color;
        end.A = 0;
        line.Foreground = new LinearGradientBrush
        {
            StartPoint = new(0, 0), EndPoint = new(1, 0),
            GradientStops = { new GradientStop { Offset = 0.84, Color = ink.Color }, new GradientStop { Offset = 1, Color = end } },
        };
    }

    /// <summary>Scripts that stack marks above and below their letters (Tibetan, Burmese, Khmer) need more than a line's height
    /// at the usual size, and would run into the line below.</summary>
    private static bool IsTall(string text) => text.Any(c => c is >= '\u0F00' and <= '\u109F' or >= '\u1780' and <= '\u17FF');

    /// <summary>By its first letter: Hebrew, Arabic and the scripts around them.</summary>
    private static bool IsRightToLeft(string text) =>
        text.FirstOrDefault(char.IsLetter) is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFC';
}
