using GameLauncher.Models;
using GameLauncher.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GameLauncher;

/// <summary>
/// What the rest of console mode builds on:
/// - Pages over the page (<see cref="Overlay"/>): one at a time has the controller, B or Home closes it.
/// - The buttons after Play (<see cref="AddInfoAction"/>).
/// - What the buttons of the controller in use look like and are called: letters on an Xbox one, shapes on a PlayStation
///   one, changing at once when the other is picked up.
/// </summary>
public sealed partial class ConsoleView
{
    // ---------- Pages over the page ----------

    /// <summary>A page over Home or the library that has the controller while it is open. <paramref name="Input"/> gets every
    /// press but Home and Menu (the quick menu opens over it); <paramref name="Close"/> takes it off the screen, at once
    /// when it is told so.</summary>
    private sealed record Overlay(string Name, Action<Pad> Input, Action<bool> Close);

    private readonly List<Overlay> _overlays = []; // open ones, the last has the controller

    /// <summary>The overlay has the controller from now on. Showing it is its own business (PageLayer in ConsoleView.xaml
    /// is where it goes).</summary>
    private void OpenOverlay(Overlay overlay)
    {
        if (_keysOpen) CloseKeys();
        _overlays.Remove(overlay);
        _overlays.Add(overlay);
    }

    private void CloseOverlay(Overlay overlay, bool instant = false)
    {
        if (!_overlays.Remove(overlay)) return;
        overlay.Close(instant);
        if (_overlays.Count == 0) RefreshFocus();
    }

    private void CloseOverlays(bool instant)
    {
        while (_overlays.Count > 0) CloseOverlay(_overlays[^1], instant);
    }

    // ---------- The buttons after Play ----------

    /// <summary>A button to the right of Play, for the focused game.</summary>
    private sealed record InfoAction(Border Part, FontIcon? Icon, TextBlock? Label, Func<Game, bool> Shown, Action<Game> Act);

    private readonly List<InfoAction> _infoActions = [];
    private int _playIndex; // 0 is Play itself, then the buttons that show

    private List<InfoAction> ShownInfoActions => _infoActions.Where(a => a.Part.Visibility == Visibility.Visible).ToList();

    /// <summary>Adds a button after Play: with words, or only its icon (then <paramref name="text"/> is for Narrator).</summary>
    private void AddInfoAction(string glyph, string text, bool iconOnly, Func<Game, bool> shown, Action<Game> act)
    {
        var icon = new FontIcon { Glyph = glyph, FontSize = 21, IsTextScaleFactorEnabled = false };
        var label = iconOnly ? null : new TextBlock
        {
            Text = text, FontSize = 23, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontStretch = Windows.UI.Text.FontStretch.SemiCondensed,
            VerticalAlignment = VerticalAlignment.Center, TextLineBounds = TextLineBounds.Tight, IsTextScaleFactorEnabled = false,
        };
        var inside = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center };
        inside.Children.Add(icon);
        if (label is not null) inside.Children.Add(label);
        var part = new Border
        {
            Height = 64, MinWidth = 64, Padding = iconOnly ? default : new Thickness(28, 0, 32, 0), CornerRadius = new CornerRadius(32),
            Child = inside, Background = Glass, Visibility = Visibility.Collapsed,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(part, text);
        var action = new InfoAction(part, icon, label, shown, act);
        Clickable(part, () =>
        {
            _zone = Zone.Play;
            _playIndex = ShownInfoActions.IndexOf(action) + 1;
            RefreshFocus();
            ActivatePlayRow();
        });
        InfoActions.Children.Add(part);
        _infoActions.Add(action);
    }

    /// <summary>The buttons that go with the focused game (none with the library tile).</summary>
    private void RefreshInfoActions()
    {
        var game = FocusedShelfGame;
        foreach (var action in _infoActions)
            action.Part.Visibility = game is not null && action.Shown(game) ? Visibility.Visible : Visibility.Collapsed;
        _playIndex = Math.Min(_playIndex, ShownInfoActions.Count);
        RefreshPlayRow();
    }

    private void RefreshPlayRow()
    {
        PlayRing.Opacity = _zone == Zone.Play && _playIndex == 0 ? 1 : 0;
        var shown = ShownInfoActions;
        for (var i = 0; i < shown.Count; i++)
        {
            var focused = _zone == Zone.Play && _playIndex == i + 1;
            shown[i].Part.Background = focused ? White : Glass;
            if (shown[i].Icon is { } icon) icon.Foreground = focused ? Ink : White;
            if (shown[i].Label is { } label) label.Foreground = focused ? Ink : White;
        }
    }

    private void ActivatePlayRow()
    {
        if (_playIndex == 0) { ActivateShelf(); return; }
        if (FocusedShelfGame is not { } game || ShownInfoActions.ElementAtOrDefault(_playIndex - 1) is not { } action) return;
        Pulse(action.Part);
        action.Act(game);
    }

    // ---------- The controller in use ----------

    private PadKind _padKind;
    private readonly List<(ContentPresenter Face, Pad Pad, Func<Brush> Ink)> _faces = [];

    /// <summary>The other kind of controller was picked up: its buttons' names and shapes from now on.</summary>
    internal void PadIs(PadKind kind)
    {
        if (kind == _padKind) return;
        _padKind = kind;
        foreach (var (face, pad, ink) in _faces) face.Content = Face(pad, ink());
        if (_library && _libraryGames.Count == 0) FillLibrary(keep: true); // "Press B"
    }

    /// <summary>What a button is called on the controller in use, for a sentence.</summary>
    private string NameOf(Pad pad) => (_padKind, pad) switch
    {
        (PadKind.PlayStation, Pad.A) => "Cross",
        (PadKind.PlayStation, Pad.B) => "Circle",
        (PadKind.PlayStation, Pad.X) => "Square",
        (PadKind.PlayStation, Pad.Y) => "Triangle",
        (PadKind.PlayStation, Pad.LB) => "L1",
        (PadKind.PlayStation, Pad.RB) => "R1",
        (PadKind.PlayStation, Pad.LT) => "L2",
        (PadKind.PlayStation, Pad.RT) => "R2",
        (PadKind.PlayStation, Pad.Menu) => "Options",
        (PadKind.PlayStation, Pad.View) => "Create",
        (PadKind.PlayStation, Pad.Home) => "the PS button",
        (_, Pad.Home) => "the Xbox button",
        _ => pad.ToString(),
    };

    /// <summary>A small picture of a button, which changes with the controller in use. Only where a button does something
    /// that isn't plain from where the highlight is.</summary>
    /// <param name="ink">Its color, asked again whenever it is redrawn.</param>
    private ContentPresenter PadFace(Pad pad, Func<Brush> ink)
    {
        var face = new ContentPresenter { VerticalAlignment = VerticalAlignment.Center, Content = Face(pad, ink()) };
        _faces.Add((face, pad, ink));
        return face;
    }

    /// <summary>24 by 24: a ring with the letter or the shape in it, a pill for the shoulder buttons, or the three lines of
    /// Menu and Options.</summary>
    private FrameworkElement Face(Pad pad, Brush ink)
    {
        const double size = 24;
        UIElement inside;
        if (pad is Pad.A or Pad.B or Pad.X or Pad.Y && _padKind == PadKind.PlayStation)
        {
            Geometry shape = pad switch
            {
                Pad.B => new EllipseGeometry { Center = new(6, 6), RadiusX = 5, RadiusY = 5 },
                Pad.X => new RectangleGeometry { Rect = new(1.5, 1.5, 9, 9) },
                Pad.A => Lines((1.5, 1.5, 10.5, 10.5), (10.5, 1.5, 1.5, 10.5)),
                _ => Lines((6, 1, 11.2, 10), (11.2, 10, 0.8, 10), (0.8, 10, 6, 1)),
            };
            inside = new Microsoft.UI.Xaml.Shapes.Path { Data = shape, Stroke = ink, StrokeThickness = 1.8, Width = 12, Height = 12, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        }
        else if (pad is Pad.Menu)
            inside = new FontIcon { Glyph = "\uE700", FontSize = 12, Foreground = ink, IsTextScaleFactorEnabled = false };
        else
            inside = new TextBlock
            {
                Text = NameOf(pad), FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = ink,
                TextLineBounds = TextLineBounds.Tight, IsTextScaleFactorEnabled = false,
            };
        if (inside is FrameworkElement f) (f.HorizontalAlignment, f.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
        var pill = pad is Pad.LB or Pad.RB or Pad.LT or Pad.RT or Pad.View;
        return new Border
        {
            Height = size, MinWidth = size, Padding = pill ? new Thickness(8, 0, 8, 0) : default, CornerRadius = new CornerRadius(pill ? 8 : size / 2),
            BorderThickness = new Thickness(1.5), BorderBrush = ink, Child = inside,
        };

        static GeometryGroup Lines(params (double X1, double Y1, double X2, double Y2)[] lines)
        {
            var group = new GeometryGroup();
            foreach (var (x1, y1, x2, y2) in lines)
                group.Children.Add(new LineGeometry { StartPoint = new(x1, y1), EndPoint = new(x2, y2) });
            return group;
        }
    }
}
