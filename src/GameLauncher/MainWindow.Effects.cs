using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace GameLauncher;

/// <summary>
/// Pointer effects, used in two places only:
/// - Game covers tilt toward the mouse with a soft spotlight (glare) under it, so the thing you are about
///   to pick feels like a physical box you are handling.
/// - The big Play button in "Jump back in" is magnetic: it leans toward the mouse as you approach, which
///   makes the screen's main action easier to hit.
/// Mouse only: touch and pen have no hover, and a finger would hide the effect anyway. Keyboard changes
/// never trigger them. With Windows animations off, nothing moves: tilt and pull are skipped, and only the
/// spotlight (light, not movement) remains.
/// </summary>
public sealed partial class MainWindow
{
    private const float MaxTiltDegrees = 4f; // a hint of depth: covers are hovered often
    private const float PerspectiveDepth = 700f;
    private const float SpotlightRadius = 150f;

    private Grid? _tiltFrame;

    /// <summary>Per cover: a "Hover" amount (0 flat and dark, 1 tilted and lit) that the compositor animates.</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Grid, TiltRig> _tiltRigs = new();

    private static bool IsMouse(PointerRoutedEventArgs e) => e.Pointer.PointerDeviceType == PointerDeviceType.Mouse;

    // ---------- Tilt + spotlight on covers ----------
    // Everything that follows the mouse runs on the compositor thread: the compositor reads the pointer
    // position itself, every frame, and expressions turn it into the cover's angle and the light's position.
    // The UI thread only says "the mouse came in" and "the mouse left" (which fade the effect in and out),
    // so the cover tracks the mouse 1:1 and never waits on the app.

    private void CoverFrame_Loaded(object sender, RoutedEventArgs e)
    {
        // Containers are recycled and Loaded can fire again: attach once. handledEventsToo so entering
        // straight onto the Play button still counts.
        if (sender is not Grid { Tag: null } frame) return;
        frame.Tag = this;
        if (frame.Parent is FrameworkElement tile) WatchTilePresses(tile);
        frame.AddHandler(UIElement.PointerEnteredEvent, new PointerEventHandler(CoverFrame_PointerEntered), true);
        frame.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler(CoverFrame_PointerExited), true);
        frame.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(CoverFrame_PointerExited), true);
        frame.SizeChanged += CoverFrame_SizeChanged;
    }

    private void CoverFrame_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (!IsMouse(e) || sender is not Grid frame || ReferenceEquals(frame, _tiltFrame)) return;
        if (Rig(frame) is not { } rig) return;
        ResetTilt();
        _tiltFrame = frame;
        AnimateHover(rig.Props, on: true);
    }

    private void CoverFrame_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Grid frame || !ReferenceEquals(frame, _tiltFrame)) return;
        // Exits bubble up from children too (leaving the Play button onto the cover): only a real exit counts.
        var p = e.GetCurrentPoint(frame).Position;
        if (p.X >= 0 && p.Y >= 0 && p.X < frame.ActualWidth && p.Y < frame.ActualHeight) return;
        ResetTilt();
    }

    /// <summary>Settles the tilted cover back to flat and fades its light. Also used when the grid scrolls
    /// or refilters under a still mouse, which raises no exit.</summary>
    private void ResetTilt()
    {
        if (_tiltFrame is { } frame && _tiltRigs.TryGetValue(frame, out var rig)) AnimateHover(rig.Props, on: false);
        _tiltFrame = null;
    }

    /// <summary>Eases the effect in when the mouse arrives and back out when it leaves. Starts from the
    /// current amount, so a quick in-out-in never jumps.</summary>
    private static void AnimateHover(CompositionPropertySet rig, bool on)
    {
        var c = rig.Compositor;
        var ease = c.CreateCubicBezierEasingFunction(new Vector2(0.23f, 1f), new Vector2(0.32f, 1f));
        var fade = c.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(1f, on ? 1f : 0f, ease);
        fade.Duration = TimeSpan.FromMilliseconds(on ? 200 : 280);
        rig.StartAnimation("Hover", fade);
    }

    /// <summary>Wires a cover up on its first hover, so tiles that are never hovered cost nothing.</summary>
    private TiltRig? Rig(Grid frame)
    {
        if (_tiltRigs.TryGetValue(frame, out var existing)) return existing;
        if (frame.Children is not [Grid cover, ..]) return null;
        float w = (float)frame.ActualWidth, h = (float)frame.ActualHeight;
        if (w <= 0 || h <= 0) return null;

        var coverVisual = ElementCompositionPreview.GetElementVisual(cover);
        var c = coverVisual.Compositor;
        var props = c.CreatePropertySet();
        props.InsertScalar("Hover", 0f);
        // Tile size lives here too: covers grow and shrink with the window, and the expressions follow.
        props.InsertScalar("FrameWidth", w);
        props.InsertScalar("FrameHeight", h);
        // Where the mouse is over the (flat) frame, kept up to date by the compositor itself.
        var pointer = ElementCompositionPreview.GetPointerPositionPropertySet(frame);
        var rig = new TiltRig(props, ElementCompositionPreview.GetElementVisual(frame), coverVisual, _animate);

        if (_animate)
        {
            // The corner under the mouse lifts toward you, so the cover faces the pointer. Small angles: a lean,
            // not a flip. One rotation about an axis at right angles to the mouse's offset from the centre,
            // by an angle that grows with that offset (up to 4° per side). Both come from the same pointer
            // reading in the same frame, so they always agree. Scaled by Hover, so it eases in on arrival and
            // settles flat on leaving. (The tiny z keeps the axis valid with the mouse dead centre.)
            const string nx = "Clamp(pointer.Position.X / rig.FrameWidth * 2 - 1, -1, 1)";
            const string ny = "Clamp(pointer.Position.Y / rig.FrameHeight * 2 - 1, -1, 1)";
            var axis = c.CreateExpressionAnimation($"Vector3({ny}, -{nx}, 0.0001)");
            var angle = c.CreateExpressionAnimation($"Length(Vector2({nx}, {ny})) * TiltMax * rig.Hover");
            foreach (var expression in new[] { axis, angle })
            {
                expression.SetReferenceParameter("pointer", pointer);
                expression.SetReferenceParameter("rig", props);
                expression.SetScalarParameter("TiltMax", MaxTiltDegrees * MathF.PI / 180);
            }
            coverVisual.StartAnimation("RotationAxis", axis);
            coverVisual.StartAnimation("RotationAngle", angle);
        }

        // Spotlight: a soft white glow centred on the mouse, faded by Hover. Eased stops (white at a low
        // alpha), so it has no visible rim. Hosted in the cover's placeholder, so it tilts and clips with it,
        // and sits under the Play button.
        if (cover.Children.FirstOrDefault(x => x is Rectangle { Tag: "spotlight" }) is { } host)
        {
            var brush = c.CreateRadialGradientBrush();
            brush.MappingMode = CompositionMappingMode.Absolute;
            brush.EllipseRadius = new Vector2(SpotlightRadius);
            brush.ColorStops.Add(c.CreateColorGradientStop(0f, ColorHelper.FromArgb(0x38, 255, 255, 255)));
            brush.ColorStops.Add(c.CreateColorGradientStop(0.35f, ColorHelper.FromArgb(0x1E, 255, 255, 255)));
            brush.ColorStops.Add(c.CreateColorGradientStop(0.7f, ColorHelper.FromArgb(0x08, 255, 255, 255)));
            brush.ColorStops.Add(c.CreateColorGradientStop(1f, ColorHelper.FromArgb(0, 255, 255, 255)));
            var follow = c.CreateExpressionAnimation("Vector2(pointer.Position.X, pointer.Position.Y)");
            follow.SetReferenceParameter("pointer", pointer);
            brush.StartAnimation("EllipseCenter", follow);

            var light = c.CreateSpriteVisual();
            light.Brush = brush;
            var glow = c.CreateExpressionAnimation("rig.Hover");
            glow.SetReferenceParameter("rig", props);
            light.StartAnimation("Opacity", glow);
            ElementCompositionPreview.SetElementChildVisual(host, light);
            rig.Light = light;
        }

        rig.Resize(w, h);
        _tiltRigs.Add(frame, rig);
        return rig;
    }

    /// <summary>A cover's composition setup: what has to change when the tile changes size.</summary>
    private sealed class TiltRig(CompositionPropertySet props, Visual frame, Visual cover, bool tilts)
    {
        public CompositionPropertySet Props { get; } = props;
        public SpriteVisual? Light { get; set; }

        public void Resize(float w, float h)
        {
            Props.InsertScalar("FrameWidth", w);
            Props.InsertScalar("FrameHeight", h);
            if (Light is not null) Light.Size = new Vector2(w, h);
            if (!tilts) return;
            // Perspective lives on the flat frame, centred on the cover: the near edge grows, the far edge shrinks.
            var center = new Vector3(w / 2, h / 2, 0);
            var perspective = Matrix4x4.Identity;
            perspective.M34 = -1 / PerspectiveDepth;
            frame.TransformMatrix = Matrix4x4.CreateTranslation(-center) * perspective * Matrix4x4.CreateTranslation(center);
            cover.CenterPoint = CoverCenter(w, h); // the same point the swell grows about
        }
    }

    private void CoverFrame_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is Grid frame && _tiltRigs.TryGetValue(frame, out var rig))
            rig.Resize((float)e.NewSize.Width, (float)e.NewSize.Height);
    }

    // ---------- Magnetic Play button ----------
    // The button follows a target near the mouse on a spring run by the compositor: every mouse move only
    // moves the target, and the spring carries on from where the button is and how fast it is going, so it
    // glides and settles instead of restarting a fixed slide on every move (which stuttered).

    private const float MagnetReach = 56;
    private Vector3 _magnetTarget;
    private Compositor? _magnetCompositor;

    private void SetUpPointerEffects()
    {
        // A wheel scroll moves tiles under a still mouse without any exit event.
        GamesGrid.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, _) => { ResetTilt(); ReleaseMagnet(); }), true);
        SetUpSwell();

        if (!_animate) return;
        Hero.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(Hero_PointerMoved), true);
        Hero.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler((_, _) => ReleaseMagnet()), true);
    }

    private void Hero_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!IsMouse(e)) return;
        // Distance from where the button rests (its own lean left out, so the target doesn't chase itself).
        var p = e.GetCurrentPoint(HeroPlay).Position;
        float hw = (float)HeroPlay.ActualWidth / 2, hh = (float)HeroPlay.ActualHeight / 2;
        float dx = (float)p.X - hw, dy = (float)p.Y - hh;
        bool near = Math.Abs(dx) < hw + MagnetReach && Math.Abs(dy) < hh + MagnetReach;
        // A few pixels at most: it should feel drawn to you, never chase you. Pulled in smoothly with
        // distance, so crossing into reach doesn't snap.
        var target = Vector3.Zero;
        if (near)
        {
            float edge = MathF.Max(MathF.Max(Math.Abs(dx) - hw, Math.Abs(dy) - hh), 0) / MagnetReach; // 0 on the button, 1 at reach
            float pull = 1 - edge * edge * (3 - 2 * edge); // smoothstep fade out toward the edge of reach
            target = new Vector3(Math.Clamp(dx * 0.2f, -6, 6) * pull, Math.Clamp(dy * 0.25f, -4, 4) * pull, 0);
        }
        MagnetTo(target);
    }

    private void ReleaseMagnet() => MagnetTo(Vector3.Zero);

    private void MagnetTo(Vector3 target)
    {
        if (!_animate || Vector3.DistanceSquared(target, _magnetTarget) < 0.04f) return; // under a fifth of a pixel: no new spring
        _magnetTarget = target;
        _magnetCompositor ??= ElementCompositionPreview.GetElementVisual(Ambient).Compositor;
        var spring = _magnetCompositor.CreateSpringVector3Animation();
        spring.Target = "Translation";
        spring.FinalValue = target;
        spring.DampingRatio = 0.72f;          // a touch of give, no wobble
        spring.Period = TimeSpan.FromMilliseconds(42);
        HeroPlay.StartAnimation(spring);
    }
}
