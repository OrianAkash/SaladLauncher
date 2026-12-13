using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace GameLauncher;

/// <summary>
/// Covers swell toward the mouse, like the app grid on an Apple Watch: the cover under the mouse grows, the ones
/// around it grow a little by how near the mouse is to them, and moving across the grid carries the swell along
/// with you, one cover easing down as the next comes up. Only the cover grows; names stay where they are.
/// The swell has a centre that follows the mouse on quick springs (so it glides instead of jumping between
/// covers), and every cover's size is worked out from that centre by the compositor, each frame: the motion runs
/// at the display's rate and never waits on the app. When the grid scrolls under a still mouse, the panel's new
/// place is passed on at once, so the swell moves to whatever is under the mouse now. A cover is full size anywhere
/// under the mouse, and the swell fades with the distance past its edge, so there are no steps anywhere.
/// Mouse only, and never with Windows' animations off.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>How much the cover under the mouse grows: about 6 pixels up and down, which stays clear of the
    /// selection ring above it and the name below.</summary>
    private const float SwellLift = 0.05f;
    /// <summary>How far the swell reaches past a cover's edge, in pixels: with the mouse in the middle of a cover,
    /// the ones beside it grow about a third as much, and the ones after that hardly at all.</summary>
    private const float SwellReach = 88f;

    /// <summary>The centre glides after the mouse: quick enough to feel attached, soft enough to flow.</summary>
    private static readonly Spring SwellGlide = new(0.14, 0.86);
    /// <summary>Rises with a little give as the mouse arrives, and settles without any when it leaves.</summary>
    private static readonly Spring SwellRise = new(0.32, 0.72), SwellFall = new(0.36, 1);
    /// <summary>Pressing sinks at once; letting go comes back with a small bounce.</summary>
    private static readonly Spring SwellSink = new(0.12, 1), SwellSpringBack = new(0.34, 0.6);

    /// <summary>X and Y: the swell's centre, in the grid's own space. Hover: how much of the swell shows, 0 with the
    /// mouse away. Press: 1 while the left button is down on the covers. Origin: where the item panel sits in the grid
    /// right now, scrolling included.</summary>
    private CompositionPropertySet? _swell;
    private SpringScalar? _swellX, _swellY, _swellHover, _swellPress;
    private Panel? _swellPanel;
    private Vector2 _swellOrigin;
    private bool _swellOn, _swellBroken;
    private Point? _swellMouse; // where the mouse is over the grid, in its space; null when it is elsewhere

    private void SetUpSwell()
    {
        if (!_animate) return;
        GamesGrid.AddHandler(UIElement.PointerEnteredEvent, new PointerEventHandler(Swell_PointerMoved), true);
        GamesGrid.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(Swell_PointerMoved), true);
        GamesGrid.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler(Swell_PointerExited), true);
        GamesGrid.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((_, _) => { _swellMouse = null; SwellAway(); }), true);
        GamesGrid.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Swell_Pressed), true);
        GamesGrid.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => PressSwell(false)), true);
        GamesGrid.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => PressSwell(false)), true);
    }

    private void Swell_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_animate || _swellBroken || !IsMouse(e)) return;
        if (!ReadySwell()) return;
        _swellMouse = e.GetCurrentPoint(GamesGrid).Position;
        AimSwell(_swellMouse.Value, glide: true);
    }

    /// <summary>Points the swell at the mouse (in the grid's space): rises where it arrives, glides while it moves,
    /// and lets go off the covers.</summary>
    private void AimSwell(Point p, bool glide)
    {
        var panelAt = _swellPanel!.TransformToVisual(GamesGrid).TransformPoint(default);
        PlaceSwellOrigin(panelAt);
        if (!OverCovers(p, panelAt)) { SwellAway(); return; }
        if (!_swellOn)
        {
            // Arriving: the swell starts right where the mouse is (no glide from where it last left), and rises.
            _swellOn = true;
            if (_swellStale) PlaceSwellCovers(); // tiles moved while it rested
            _swellX!.Snap((float)p.X);
            _swellY!.Snap((float)p.Y);
            _swellHover!.Go(1, SwellRise);
            return;
        }
        if (!glide || Math.Abs(_swellX!.Target - p.X) + Math.Abs(_swellY!.Target - p.Y) < 0.5) return;
        _swellX.Go((float)p.X, SwellGlide);
        _swellY.Go((float)p.Y, SwellGlide);
    }

    private void Swell_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_swellOn) return;
        // Exits bubble up from the covers inside: only leaving the grid itself counts.
        var p = e.GetCurrentPoint(GamesGrid).Position;
        if (p.X >= 0 && p.Y >= 0 && p.X < GamesGrid.ActualWidth && p.Y < GamesGrid.ActualHeight && !IsOverTopBar(p)) return;
        _swellMouse = null;
        SwellAway();
    }

    private void SwellAway()
    {
        if (!_swellOn) return;
        _swellOn = false;
        PressSwell(false);
        _swellHover?.Go(0, SwellFall);
    }

    /// <summary>A press sinks the swollen cover back most of the way, the moment the button goes down, and a
    /// release springs it back up with a little bounce: the cover feels pushed, like a key.</summary>
    private void Swell_Pressed(object sender, PointerRoutedEventArgs e)
    {
        if (_swellOn && IsMouse(e) && e.GetCurrentPoint(GamesGrid).Properties.IsLeftButtonPressed) PressSwell(true);
    }

    private bool _swellPressed;

    private void PressSwell(bool down)
    {
        if (_swellPress is null || down == _swellPressed) return;
        _swellPressed = down;
        _swellPress.Go(down ? 1 : 0, down ? SwellSink : SwellSpringBack);
    }

    /// <summary>The top bar lies over the grid: the mouse up there is off the covers.</summary>
    private bool IsOverTopBar(Point inGrid) => inGrid.Y < TopBarPlate.ActualHeight;

    /// <summary>Among the covers: not on the banner or the heading above them, the top bar, or the scroll bar.</summary>
    private bool OverCovers(Point p, Point panelAt)
    {
        if (p.X < panelAt.X || p.Y < panelAt.Y || p.X >= panelAt.X + _swellPanel!.ActualWidth || p.Y >= panelAt.Y + _swellPanel.ActualHeight
            || IsOverTopBar(p)) return false;
        if (_gridScrollBar is { Visibility: Visibility.Visible, ActualWidth: > 0 } bar)
        {
            var at = bar.TransformToVisual(GamesGrid).TransformPoint(default);
            if (p.X >= at.X && p.X < at.X + bar.ActualWidth && p.Y >= at.Y && p.Y < at.Y + bar.ActualHeight) return false;
        }
        return true;
    }

    /// <summary>Made on the first hover. Covers join as layout places them (PlaceSwellCovers).</summary>
    private bool ReadySwell()
    {
        if (_swell is not null) return true;
        if (GamesGrid.ItemsPanelRoot is not { } panel || _gridScroller is null) return false;
        _swellPanel = panel;
        var c = ElementCompositionPreview.GetElementVisual(GamesGrid).Compositor;
        _swell = c.CreatePropertySet();
        _swell.InsertScalar("X", -10000);
        _swell.InsertScalar("Y", -10000);
        _swell.InsertScalar("Hover", 0);
        _swell.InsertScalar("Press", 0);
        _swell.InsertScalar("Lift", SwellLift);
        _swell.InsertScalar("Reach", SwellReach);
        _swell.InsertVector2("Origin", Vector2.Zero);
        _swellX = new SpringScalar(_swell, "X");
        _swellY = new SpringScalar(_swell, "Y");
        _swellHover = new SpringScalar(_swell, "Hover");
        _swellPress = new SpringScalar(_swell, "Press");
        PlaceSwellCovers(atRest: false);
        // Tiles move only by layout (the window resizing, a search, a rescan swapping in new tiles, tiles reused
        // while scrolling): after each layout pass, every cover's place is read again.
        GamesGrid.LayoutUpdated += (_, _) => PlaceSwellCovers();
        App.Note($"swell: on, {_swellJoined} covers");
        return true;
    }

    private int _swellJoined;

    /// <summary>Layout moved tiles while the swell was at rest: their places are read again when the mouse comes back.</summary>
    private bool _swellStale;

    /// <summary>Every tile on the page now, with where its cover is. The tiles are found from the panel each time
    /// and a cover keeps its numbers on itself, with no list or table of tiles kept here: when a rescan swaps in a
    /// whole new set of tiles, or a tile is reused for another game, there is nothing to lose track of.
    /// (Tables keyed by tile don't work: Windows hands out new stand-ins for the same tile after a while.)
    /// With the swell at rest (the mouse elsewhere and the swell settled to nothing), where a cover is changes
    /// nothing on screen, so layout passes then (searching, a rescan, keys) only note that the places are stale.</summary>
    private void PlaceSwellCovers(bool atRest = true)
    {
        if (_swell is null || _swellBroken) return;
        if (atRest && !_swellOn && _swellHover is { Moving: false })
        {
            _swellStale = true;
            return;
        }
        _swellStale = false;
        if (GamesGrid.ItemsPanelRoot is { } panel) _swellPanel = panel;
        if (_swellPanel is null) return;
        foreach (var child in _swellPanel.Children)
            if (child is GridViewItem { ContentTemplateRoot: Grid { Children: [Grid frame, ..] } } item && frame.Children is [Grid cover, ..])
                PlaceSwellCover(item, frame, cover);
    }

    /// <summary>A cover's place as its swell last heard it, kept on the cover itself (its Tag), with its visual:
    /// checking a cover that hasn't moved is then one read, not five.</summary>
    private sealed partial class SwellPlace(Visual visual, Vector4 box)
    {
        public Visual Visual { get; } = visual;
        public Vector4 Box { get; set; } = box;
    }

    /// <summary>Where the cover is in the item panel, and its size, kept on the cover's own visual (SwellX, SwellY,
    /// SwellW, SwellH): sent only when they change. A tile that isn't showing (reused tiles waiting) is put far away.</summary>
    private void PlaceSwellCover(GridViewItem item, Grid frame, Grid cover)
    {
        Vector4 box;
        try
        {
            var at = item.Visibility != Visibility.Visible ? new Point(-10000, -10000) : frame.TransformToVisual(_swellPanel).TransformPoint(default);
            box = new Vector4((float)at.X, (float)at.Y, (float)frame.ActualWidth, (float)frame.ActualHeight);
        }
        catch (ArgumentException) { box = new Vector4(-10000, -10000, 0, 0); } // left the panel during this pass
        if (cover.Tag is not SwellPlace place)
        {
            var joining = ElementCompositionPreview.GetElementVisual(cover);
            if (JoinSwell(joining, box)) cover.Tag = new SwellPlace(joining, box);
            return;
        }
        var was = place.Box;
        if (box == was) return;
        place.Box = box;
        var props = place.Visual.Properties;
        props.InsertScalar("SwellX", box.X);
        props.InsertScalar("SwellY", box.Y);
        props.InsertScalar("SwellW", box.Z);
        props.InsertScalar("SwellH", box.W);
        if (box.Z != was.Z || box.W != was.W) place.Visual.CenterPoint = CoverCenter(box.Z, box.W);
    }

    /// <summary>The grid scrolled (wheel, keys, scroll bar, a jump to a tile): the covers moved under a still mouse.
    /// Called on every step of a scroll, so the swell keeps up with it.</summary>
    private void SwellFollowScroll()
    {
        if (_swell is null || _swellPanel is null) return;
        // With the mouse over the grid, it may have moved onto the covers or off them (onto the banner) without
        // moving at all: check again. The swell's centre stays where the mouse is, the covers move under it.
        if (_swellMouse is { } p) AimSwell(p, glide: false);
        else PlaceSwellOrigin(_swellPanel.TransformToVisual(GamesGrid).TransformPoint(default));
    }

    /// <summary>Where the item panel is in the grid now. (The scroller's composition property set would give the
    /// scroll position on the compositor, but in WinUI 3 its Translation stays at 0, so it comes from here.)</summary>
    private void PlaceSwellOrigin(Point at)
    {
        if (_swell is null) return;
        var origin = new Vector2((float)at.X, (float)at.Y);
        if (Vector2.DistanceSquared(origin, _swellOrigin) < 0.01f) return;
        _swellOrigin = origin;
        _swell.InsertVector2("Origin", origin);
    }

    /// <summary>Makes a cover follow the swell: its size comes from how far the swell's centre is from its edges.
    /// False if Windows won't run it (then no cover swells).</summary>
    private bool JoinSwell(Visual visual, Vector4 box)
    {
        var props = visual.Properties;
        props.InsertScalar("SwellX", box.X);
        props.InsertScalar("SwellY", box.Y);
        props.InsertScalar("SwellW", box.Z);
        props.InsertScalar("SwellH", box.W);
        props.InsertScalar("Swell", 0);
        visual.CenterPoint = CoverCenter(box.Z, box.W);

        // The cover's box in the grid's space: where the panel is now (scrolling included), plus where layout put
        // the cover in the panel.
        const string left = "(s.Origin.X + f.SwellX)";
        const string top = "(s.Origin.Y + f.SwellY)";
        var dx = $"Max(Max({left} - s.X, s.X - ({left} + f.SwellW)), 0)";
        var dy = $"Max(Max({top} - s.Y, s.Y - ({top} + f.SwellH)), 0)";
        // A bell: full under the mouse, about a third at one reach past the edge, next to nothing at two
        // (e to the minus d²/r²; the expression language has Pow but no Exp).
        var c = visual.Compositor;
        var swell = c.CreateExpressionAnimation($"s.Lift * s.Hover * (1 - 0.6 * s.Press) * Pow(2.7182817, -(Square({dx}) + Square({dy})) / Square(s.Reach))");
        swell.SetReferenceParameter("s", _swell);
        swell.SetReferenceParameter("f", props);
        var scale = c.CreateExpressionAnimation("Vector3(1 + f.Swell, 1 + f.Swell, 1)");
        scale.SetReferenceParameter("f", props);
        try
        {
            props.StartAnimation("Swell", swell);
            visual.StartAnimation("Scale", scale);
            _swellJoined++;
            return true;
        }
        catch (ArgumentException ex)
        {
            // A nicety: if Windows won't run it, covers just stay still.
            App.Note($"swell: {ex.Message}");
            _swellBroken = true;
            return false;
        }
    }

    /// <summary>The point a cover grows and tilts about: its middle.</summary>
    private static Vector3 CoverCenter(float w, float h) => new(w / 2, h / 2, 0);
}
