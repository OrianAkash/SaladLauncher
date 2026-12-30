using System.Numerics;
using GameLauncher.Models;
using GameLauncher.Services;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI;

namespace GameLauncher;

/// <summary>
/// The picked game's colors in the glass. Click a cover and its main colors spread out from it like dye in
/// water, across the whole window and under everything; the glass stays frosted, only tinted. Picking another
/// game spreads its colors from its own cover over the last ones, which fade as the new ones arrive.
/// - Only a click spreads. Arrows and typing pick games too, and keyboard changes never move things, so the
///   colors then cross-fade in place, quickly. With Windows animations off a click cross-fades as well.
/// - Nothing picked (the resting view): plain glass again.
/// - Contrast themes: no wash, the theme's own window color.
/// Composition only, so the spreading runs on the compositor thread; nothing is made before the first pick,
/// so startup doesn't pay for it. Each cover's colors are read once and kept (Services/Palette.cs).
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>How long a spread takes to settle, per color: the main one first, the others drift further.</summary>
    private static readonly int[] SpreadMs = [2000, 2400, 2700];
    private const int CrossFadeMs = 220;

    private ContainerVisual? _washRoot;
    private readonly List<Wash> _washes = [];
    /// <summary>What the newest wash shows (the picture, or a name-only tile's id), so a repeat pick is a no-op.</summary>
    private string? _washKey;
    private int _washTicket;
    /// <summary>Where and when a cover was last pressed, so a pick can tell a click from the keyboard.</summary>
    private Windows.Foundation.Point _pressAt;
    private long _pressTime = long.MinValue;

    private void SetUpAmbient()
    {
        Ambient.SizeChanged += (_, _) => { foreach (var wash in _washes) wash.Place(AmbientSize); };
    }

    private Vector2 AmbientSize => new((float)Ambient.ActualWidth, (float)Ambient.ActualHeight);

    /// <summary>Called from CoverFrame_Loaded: a press anywhere on a tile, seen before the tile selects itself.</summary>
    private void WatchTilePresses(FrameworkElement tile) =>
        tile.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            _pressAt = e.GetCurrentPoint(Ambient).Position;
            _pressTime = Environment.TickCount64;
        }), true);

    /// <summary>The picked game changed (SetSelected).</summary>
    private async void UpdateWash(Game? game)
    {
        var ticket = ++_washTicket;
        if (game is null || _highContrast)
        {
            _washKey = null;
            ClearWashes(fade: !_highContrast);
            return;
        }

        var cover = CoverOf(game);
        var clicked = cover is { } c0 && Environment.TickCount64 - _pressTime < 1500 && c0.Bounds.Contains(_pressAt);
        _pressTime = long.MinValue; // one press, one spread

        var source = game.CoverPath ?? game.HeroPath;
        var key = source ?? "tile:" + game.Id;
        if (key == _washKey) return;
        _washKey = key;
        var colors = source is null ? TilePalette.Colors(game.Id) : await Palette.ForAsync(source);
        if (ticket != _washTicket) return; // another pick came while the colors were read
        if (colors is null) { ClearWashes(fade: true); return; }

        // From the cover's middle (measured again: picking a half-hidden tile scrolls it into view), or the
        // window's if it isn't on screen.
        var size = AmbientSize;
        if (size.X <= 0 || size.Y <= 0) return;
        try
        {
            cover = CoverOf(game) ?? cover;
            var origin = cover?.Center ?? size / 2;
            ShowWash(colors, origin / size, cover?.Radius ?? 120, spread: clicked && _animate);
        }
        catch (Exception) { } // a tile that left the screen mid-pick: the glass simply stays as it is
    }

    /// <summary>Where a game's cover is in the window, if its tile is on screen.</summary>
    private (Windows.Foundation.Rect Bounds, Vector2 Center, float Radius)? CoverOf(Game game)
    {
        if (GamesGrid.ContainerFromItem(game) is not GridViewItem { ContentTemplateRoot: Grid { Children: [FrameworkElement frame, ..] } tile }
            || frame.ActualWidth <= 0)
            return null;
        var bounds = tile.TransformToVisual(Ambient).TransformBounds(new Windows.Foundation.Rect(0, 0, tile.ActualWidth, tile.ActualHeight));
        var middle = frame.TransformToVisual(Ambient).TransformPoint(new Windows.Foundation.Point(frame.ActualWidth / 2, frame.ActualHeight / 2));
        return (bounds, new Vector2((float)middle.X, (float)middle.Y), (float)Math.Max(frame.ActualWidth, frame.ActualHeight) / 2);
    }

    private ContainerVisual WashRoot()
    {
        if (_washRoot is not null) return _washRoot;
        var c = ElementCompositionPreview.GetElementVisual(Ambient).Compositor;
        _washRoot = c.CreateContainerVisual();
        _washRoot.RelativeSizeAdjustment = Vector2.One;
        ElementCompositionPreview.SetElementChildVisual(Ambient, _washRoot);
        return _washRoot;
    }

    private void ShowWash(uint[] colors, Vector2 origin, float startRadius, bool spread)
    {
        TintPlay(colors[0], spread ? PlaySpreadMs : CrossFadeMs);
        var root = WashRoot();
        var c = root.Compositor;
        var wash = new Wash(c, colors, origin);
        var leaving = _washes.ToList();
        root.Children.InsertAtTop(wash.Visual);
        _washes.Add(wash);

        var batch = c.CreateScopedBatch(CompositionBatchTypes.Animation);
        if (spread)
        {
            // The new colors push the old ones out: the last colors clear from the cover outward, just behind
            // the new ones' edge. Anything older (a pick before that, still settling) just fades.
            var (from, to) = wash.Spread(AmbientSize, startRadius);
            for (var i = 0; i < leaving.Count; i++)
                if (i == leaving.Count - 1) leaving[i].Clear(origin * AmbientSize, from, to);
                else FadeTo(leaving[i].Visual, 0, 300, 0);
        }
        else
        {
            foreach (var old in leaving) FadeTo(old.Visual, 0, CrossFadeMs, 0);
            wash.Place(AmbientSize);
            wash.Visual.Opacity = 0;
            FadeTo(wash.Visual, 1, CrossFadeMs, 0);
        }
        batch.End();
        batch.Completed += (_, _) => { foreach (var old in leaving) RemoveWash(old); };
    }

    private void ClearWashes(bool fade)
    {
        TintPlay(null, fade ? 320 : 0);
        if (_washes.Count == 0) return;
        var leaving = _washes.ToList();
        if (!fade || _washRoot is null) { foreach (var old in leaving) RemoveWash(old); return; }
        var batch = _washRoot.Compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        foreach (var old in leaving) FadeTo(old.Visual, 0, 320, 0);
        batch.End();
        batch.Completed += (_, _) => { foreach (var old in leaving) RemoveWash(old); };
    }

    // ---------- Play takes the game's color ----------

    /// <summary>How long Play takes to turn to a clicked game's color: about when the spreading color reaches it.</summary>
    private const int PlaySpreadMs = 900;

    private SolidColorBrush[]? _playBrushes; // fill, hover, pressed, label
    private Windows.UI.Color[]? _playAccent;  // the same four in Windows' accent, for when no game is picked
    private Storyboard? _playTint;

    /// <summary>
    /// Recolors the picked tile's Play button and its ring to go with the game in the glass, or back to Windows' accent
    /// (null). Blends over <paramref name="ms"/>, at once with Windows animations off. Contrast themes keep their own
    /// colors: these brushes are only in the normal theme.
    /// </summary>
    private void TintPlay(uint? main, int ms)
    {
        if (_playBrushes is null)
        {
            if (Root.Resources.ThemeDictionaries["Default"] is not ResourceDictionary normal) return;
            _playBrushes = [.. new[] { "PlayFill", "PlayFillHover", "PlayFillPressed", "PlayText" }.Select(k => (SolidColorBrush)normal[k])];
            _playAccent = [.. _playBrushes.Select(b => b.Color)];
        }
        Windows.UI.Color[] to = main is { } argb && PlayColor.For(argb) is var set
            ? [set.Fill, set.Hover, set.Pressed, set.Text]
            : _playAccent!;

        var now = _playBrushes.Select(b => b.Color).ToArray(); // mid blend, these are the colors on screen
        _playTint?.Stop();
        _playTint = null;
        if (ms <= 0 || !_animate)
        {
            for (var i = 0; i < 4; i++) _playBrushes[i].Color = to[i];
            return;
        }
        var board = new Storyboard();
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        for (var i = 0; i < 4; i++)
        {
            _playBrushes[i].Color = to[i]; // the base value: where it rests once the blend is done or cut short
            var blend = new ColorAnimation { From = now[i], To = to[i], Duration = TimeSpan.FromMilliseconds(ms), EasingFunction = ease, EnableDependentAnimation = true };
            Storyboard.SetTarget(blend, _playBrushes[i]);
            Storyboard.SetTargetProperty(blend, "Color");
            board.Children.Add(blend);
        }
        _playTint = board;
        board.Begin();
    }

    private SolidColorBrush[]? _heroBrushes; // the banner's Play: fill, hover, pressed, label

    /// <summary>The banner's Play is about the banner's game, so it has that game's color all the time, whichever cover is
    /// picked. A neutral light one until the color is known (the first time only), or when there is none.</summary>
    private async void TintHeroPlay(Game game)
    {
        var source = game.CoverPath ?? game.HeroPath;
        var colors = source is null ? TilePalette.Colors(game.Id) : await Palette.ForAsync(source);
        if (!ReferenceEquals(game, _heroGame)) return; // another game took the banner meanwhile
        if (_heroBrushes is null)
        {
            if (HeroPlay.Resources.ThemeDictionaries["Default"] is not ResourceDictionary normal) return;
            _heroBrushes = [.. new[] { "HeroFill", "HeroFillHover", "HeroFillPressed", "HeroText" }.Select(k => (SolidColorBrush)normal[k])];
        }
        var set = PlayColor.For(colors?[0] ?? 0xFFE6E8EB);
        (_heroBrushes[0].Color, _heroBrushes[1].Color, _heroBrushes[2].Color, _heroBrushes[3].Color) = (set.Fill, set.Hover, set.Pressed, set.Text);
    }

    private void RemoveWash(Wash wash)
    {
        if (!_washes.Remove(wash)) return; // already gone (a later pick or clear took it)
        _washRoot?.Children.Remove(wash.Visual);
        wash.Dispose();
    }

    private static void FadeTo(Visual visual, float opacity, int ms, int delayMs)
    {
        var c = visual.Compositor;
        var fade = c.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(1f, opacity, c.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0f), new Vector2(0.2f, 1f)));
        fade.Duration = TimeSpan.FromMilliseconds(ms);
        fade.DelayTime = TimeSpan.FromMilliseconds(delayMs);
        visual.StartAnimation("Opacity", fade);
    }

    /// <summary>
    /// One game's colors over the whole window: the main color centred on its cover and reaching every edge,
    /// the other two pooled in the far corners, so the window reads as that game's light, strongest at its cover.
    /// Soft radial gradients with eased stops, so no rim ever shows.
    /// </summary>
    private sealed class Wash : IDisposable
    {
        // How strong each color is at its centre, over the dark glass: enough to feel, never enough to
        // compete with the covers or white text.
        private static readonly float[] Strength = [0.44f, 0.38f, 0.32f];
        private static readonly (float At, float Share)[] Falloff =
            [(0f, 1f), (0.35f, 0.95f), (0.55f, 0.8f), (0.72f, 0.52f), (0.86f, 0.22f), (1f, 0f)];

        private readonly Vector2 _origin; // the cover's middle, as a share of the window
        private readonly SpriteVisual[] _sprites = new SpriteVisual[3];
        private readonly CompositionRadialGradientBrush[] _brushes = new CompositionRadialGradientBrush[3];

        public ContainerVisual Visual { get; }

        public Wash(Compositor c, uint[] colors, Vector2 origin)
        {
            _origin = origin;
            Visual = c.CreateContainerVisual();
            Visual.RelativeSizeAdjustment = Vector2.One;
            // The side colors go under, the main one on top: near the cover it's the main color.
            foreach (var i in new[] { 2, 1, 0 })
            {
                var brush = c.CreateRadialGradientBrush();
                brush.MappingMode = CompositionMappingMode.Absolute;
                var color = Tone(colors[Math.Min(i, colors.Length - 1)]);
                foreach (var (at, share) in Falloff)
                    brush.ColorStops.Add(c.CreateColorGradientStop(at,
                        ColorHelper.FromArgb((byte)Math.Round(255 * Strength[i] * share), color.R, color.G, color.B)));
                var sprite = c.CreateSpriteVisual();
                sprite.RelativeSizeAdjustment = Vector2.One;
                sprite.Brush = brush;
                Visual.Children.InsertAtTop(sprite);
                (_sprites[i], _brushes[i]) = (sprite, brush);
            }
        }

        /// <summary>Where each color settles in a window of this size: (centre, radius).</summary>
        private (Vector2 Center, float Radius)[] Targets(Vector2 size)
        {
            var o = _origin * size;
            var corners = new[] { Vector2.Zero, new Vector2(size.X, 0), new Vector2(0, size.Y), size }
                .OrderByDescending(p => Vector2.Distance(p, o)).ToArray();
            var diagonal = size.Length();
            return
            [
                (o, Vector2.Distance(corners[0], o) * 1.3f),
                (Vector2.Lerp(corners[0], o, 0.18f), diagonal * 0.62f),
                (Vector2.Lerp(corners[1], o, 0.18f), diagonal * 0.52f),
            ];
        }

        /// <summary>Straight to where the colors settle (a cross-fade, or the window changed size).</summary>
        public void Place(Vector2 size)
        {
            if (size.X <= 0 || size.Y <= 0) return;
            var targets = Targets(size);
            for (var i = 0; i < 3; i++)
            {
                _brushes[i].StopAnimation("EllipseCenter");
                _brushes[i].StopAnimation("EllipseRadius");
                _sprites[i].StopAnimation("Opacity");
                _brushes[i].EllipseCenter = targets[i].Center;
                _brushes[i].EllipseRadius = new Vector2(targets[i].Radius);
                _sprites[i].Opacity = 1;
            }
        }

        /// <summary>The pace of a spread: it leaves the cover briskly and slows as it reaches the edges, like dye
        /// in water, but not so front loaded that it seems to appear everywhere at once.</summary>
        private static CompositionEasingFunction Flow(Compositor c) =>
            c.CreateCubicBezierEasingFunction(new Vector2(0.3f, 0.3f), new Vector2(0.25f, 1f));

        /// <summary>
        /// Out of the cover: each color starts as a glow just around the cover, centred on its middle, and flows
        /// out to where it settles. The main color fills outward from the cover; the side colors drift further
        /// and take longer, so the three never move as one block. Returns the main color's radius at the start
        /// and the end, which the colors being replaced clear behind (Clear).
        /// </summary>
        public (float From, float To) Spread(Vector2 size, float startRadius)
        {
            var c = Visual.Compositor;
            var o = _origin * size;
            var flow = Flow(c);
            var targets = Targets(size);
            for (var i = 0; i < 3; i++)
            {
                var ms = TimeSpan.FromMilliseconds(SpreadMs[i]);
                var delay = TimeSpan.FromMilliseconds(i * 120);

                var center = c.CreateVector2KeyFrameAnimation();
                center.InsertKeyFrame(0f, o);
                center.InsertKeyFrame(1f, targets[i].Center, flow);
                var radius = c.CreateVector2KeyFrameAnimation();
                radius.InsertKeyFrame(0f, new Vector2(startRadius));
                radius.InsertKeyFrame(1f, new Vector2(targets[i].Radius), flow);
                var appear = c.CreateScalarKeyFrameAnimation();
                appear.InsertKeyFrame(0f, 0f);
                appear.InsertKeyFrame(1f, 1f, c.CreateLinearEasingFunction());
                appear.Duration = TimeSpan.FromMilliseconds(200);
                foreach (var a in new KeyFrameAnimation[] { center, radius, appear })
                {
                    if (a != appear) a.Duration = ms;
                    a.DelayTime = delay;
                    a.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
                }
                _brushes[i].StartAnimation("EllipseCenter", center);
                _brushes[i].StartAnimation("EllipseRadius", radius);
                _sprites[i].StartAnimation("Opacity", appear);
            }
            return (startRadius, targets[0].Radius);
        }

        private CompositionRadialGradientBrush? _hole;
        private readonly CompositionMaskBrush?[] _masks = new CompositionMaskBrush?[3];

        /// <summary>
        /// Being replaced by a spread from <paramref name="center"/>: these colors clear from there outward, a
        /// step behind the new colors' edge (radius <paramref name="from"/> to <paramref name="to"/>, same pace),
        /// so the new colors visibly push the old ones out instead of the two mixing. A soft edged hole through
        /// all three colors; past its edge they stay as they were.
        /// </summary>
        public void Clear(Vector2 center, float from, float to)
        {
            if (_hole is not null) { FadeTo(Visual, 0, 300, 0); return; } // already clearing for an earlier pick
            var c = Visual.Compositor;
            try
            {
                var hole = c.CreateRadialGradientBrush();
                hole.MappingMode = CompositionMappingMode.Absolute;
                hole.EllipseCenter = center;
                hole.ColorStops.Add(c.CreateColorGradientStop(0f, ColorHelper.FromArgb(0, 255, 255, 255)));
                hole.ColorStops.Add(c.CreateColorGradientStop(0.6f, ColorHelper.FromArgb(0, 255, 255, 255)));
                hole.ColorStops.Add(c.CreateColorGradientStop(1f, ColorHelper.FromArgb(255, 255, 255, 255)));
                for (var i = 0; i < 3; i++)
                {
                    var mask = c.CreateMaskBrush();
                    mask.Source = _brushes[i];
                    mask.Mask = hole;
                    _sprites[i].Brush = mask;
                    _masks[i] = mask;
                }
                // In step with the new colors' edge, a little inside it, so no dark gap opens between the two.
                var grow = c.CreateVector2KeyFrameAnimation();
                grow.InsertKeyFrame(0f, new Vector2(from * 0.95f));
                grow.InsertKeyFrame(1f, new Vector2(to * 0.95f), Flow(c));
                grow.Duration = TimeSpan.FromMilliseconds(SpreadMs[0]);
                hole.StartAnimation("EllipseRadius", grow);
                _hole = hole;
                // What is left in the far corners fades as the spread settles, before this wash is taken away.
                FadeTo(Visual, 0, 500, SpreadMs[0] - 500);
            }
            catch (Exception) { FadeTo(Visual, 0, 1000, 150); } // no masks here: fade as the new colors arrive
        }

        /// <summary>
        /// A picture's color as a tint for the dark glass: its hue, kept; its saturation lifted a little so the
        /// mood carries (a grey cover stays grey); its lightness held in a mid band, so a near-black cover still
        /// shows and a white one never glares or fights white text.
        /// </summary>
        private static Color Tone(uint argb)
        {
            double r = (argb >> 16 & 0xFF) / 255.0, g = (argb >> 8 & 0xFF) / 255.0, b = (argb & 0xFF) / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), chroma = max - min;
            double l = (max + min) / 2;
            double s = chroma == 0 ? 0 : chroma / (1 - Math.Abs(2 * l - 1));
            double h = chroma == 0 ? 0
                : max == r ? (g - b) / chroma % 6 : max == g ? (b - r) / chroma + 2 : (r - g) / chroma + 4;
            h = (h * 60 + 360) % 360;

            // A grey picture stays grey, and darker: pale grey over the glass would only look milky.
            var grey = chroma < 0.06;
            s = grey ? Math.Min(s, 0.08) : Math.Clamp(s * 1.1, 0.4, 0.85);
            l = grey ? Math.Clamp(l, 0.16, 0.3) : Math.Clamp(l, 0.26, 0.44);

            // Back from hue, saturation and lightness.
            var cc = (1 - Math.Abs(2 * l - 1)) * s;
            var x = cc * (1 - Math.Abs(h / 60 % 2 - 1));
            var m = l - cc / 2;
            var (r1, g1, b1) = h switch
            {
                < 60 => (cc, x, 0.0),
                < 120 => (x, cc, 0.0),
                < 180 => (0.0, cc, x),
                < 240 => (0.0, x, cc),
                < 300 => (x, 0.0, cc),
                _ => (cc, 0.0, x),
            };
            static byte B(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
            return ColorHelper.FromArgb(0xFF, B(r1 + m), B(g1 + m), B(b1 + m));
        }

        public void Dispose()
        {
            foreach (var mask in _masks) mask?.Dispose();
            _hole?.Dispose();
            foreach (var brush in _brushes) brush.Dispose();
            foreach (var sprite in _sprites) sprite.Dispose();
            Visual.Dispose();
        }
    }
}
