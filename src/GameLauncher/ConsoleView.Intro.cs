using System.Numerics;
using GameLauncher.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace GameLauncher;

/// <summary>
/// The opening, the first time console mode comes on in a run of the launcher: black, then the launcher's own mark, unlit,
/// and a light that rises through it like a screen warming up. As it is full, the light opens from the middle and the home
/// screen comes up out of it, the row rising in last. About two seconds, with a sound of its own (Services/OpeningSound.cs)
/// that melts into the music. Original to Salad Launcher: its mark, its green, its chord.
/// Home is there from the first frame, right behind it, loading as it always does. Everything that moves is handed to the
/// compositor in one go, with its delays, so a busy UI thread can't make it stutter; only the row's rise and the end wait for
/// a timer, where late does no harm. Any button, key or click ends it at once and does nothing else.
/// With Windows animations off it is a fade in and a fade out.
/// </summary>
public sealed partial class ConsoleView
{
    // From the first frame, in milliseconds
    private const int MarkAt = 60, LightAt = 220, LightMs = 1000, OpenAt = 1260, OpenMs = 900;

    private bool _introDue = true; // once in a run of the launcher
    private bool _introOn;
    private int _introTicket;
    private bool _rowWaits; // the row is out of sight until the light opens

    /// <summary>Whether the opening plays now. Asked as console mode opens.</summary>
    private bool TakeIntro()
    {
        var due = _introDue && PcControls.Settings.StartupAnimation;
        _introDue = false;
        return due;
    }

    /// <summary>Covers the screen from the first frame on, and starts.</summary>
    private void PlayIntro()
    {
        _introOn = true;
        SetPointer(visible: false); // back as soon as the mouse is really moved
        if (UiSound.On) OpeningSound.Prepare();

        // The cover: black with a hole that opens from the middle. Then the mark, on the design canvas.
        var cover = new Grid();
        var design = new Grid { Width = 1920, Height = 1080 };
        IntroLayer.Background = Clear; // a click on it is for it
        IntroLayer.Children.Add(cover);
        IntroLayer.Children.Add(new Viewbox { Stretch = Stretch.Uniform, Child = design });
        IntroLayer.Visibility = Visibility.Visible;
        ElementCompositionPreview.GetElementVisual(IntroLayer).Opacity = 1;

        var (mark, light) = MakeMark();
        ElementCompositionPreview.SetElementChildVisual(design, mark);
        if (Animate)
        {
            ElementCompositionPreview.SetElementChildVisual(cover, OpeningCover());
            LightUp(mark);
            foreach (var part in light) part.Rise(LightAt, LightMs);
            IntroLayer.SizeChanged += CenterHome;
            Settle(ArtLayer, 1.09f);
            Settle(Design, 1.04f);
            HideRow();
        }
        else
        {
            cover.Background = new SolidColorBrush(Microsoft.UI.Colors.Black);
            foreach (var part in light) part.Rise(0, 1);
            var show = _c.CreateScalarKeyFrameAnimation();
            show.InsertKeyFrame(0, 0);
            show.InsertKeyFrame(1, 1);
            show.Duration = TimeSpan.FromMilliseconds(400);
            mark.StartAnimation("Opacity", show);
            At(ElementCompositionPreview.GetElementVisual(IntroLayer), "Opacity", OpenAt, 500, 1, 0);
        }
        RunIntro(++_introTicket);

        // Home comes up out of the light: from a touch larger, its picture more than what is on it.
        void Settle(UIElement element, float from)
        {
            var settle = _c.CreateVector3KeyFrameAnimation();
            settle.InsertKeyFrame(0, new Vector3(from, from, 1));
            settle.InsertKeyFrame(1, Vector3.One, EaseOut);
            (settle.Duration, settle.DelayTime) = (TimeSpan.FromMilliseconds(OpenMs + 500), TimeSpan.FromMilliseconds(OpenAt));
            settle.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            settle.Target = "Scale";
            element.StartAnimation(settle);
        }
    }

    private void CenterHome(object sender, SizeChangedEventArgs e)
    {
        Design.CenterPoint = new Vector3((float)Design.Width / 2, 540, 0);
        ArtLayer.CenterPoint = new Vector3((float)e.NewSize.Width / 2, (float)e.NewSize.Height / 2, 0);
    }

    private async void RunIntro(int ticket)
    {
        await FirstFrameAsync(); // what the compositor was given starts with it
        if (ticket != _introTicket) return;
        if (UiSound.On) OpeningSound.Play();
        await Task.Delay(OpenAt);
        if (ticket != _introTicket) return;
        if (_rowWaits) RiseShelf();
        await Task.Delay(OpenMs);
        if (ticket != _introTicket) return;
        PickMusicSoon(1); // comes up under the end of the opening's own sound
        await Task.Delay(260); // the cover is fully open by now, also on a PC that was late with a frame
        if (ticket == _introTicket) EndIntro();
    }

    /// <summary>Until the first frame is on its way to the screen.</summary>
    private static Task FirstFrameAsync()
    {
        var done = new TaskCompletionSource();
        var frames = 0;
        void Frame(object? s, object e)
        {
            if (++frames < 2) return;
            CompositionTarget.Rendering -= Frame;
            done.TrySetResult();
        }
        CompositionTarget.Rendering += Frame;
        return done.Task;
    }

    /// <summary>A button, a key or a click: the home screen, now.</summary>
    private async void SkipIntro()
    {
        if (!_introOn) return;
        var ticket = ++_introTicket;
        _introOn = false;
        OpeningSound.Stop();
        PickMusicSoon(200);
        if (_rowWaits) RiseShelf();
        foreach (var element in new UIElement[] { Design, ArtLayer })
        {
            var land = _c.CreateVector3KeyFrameAnimation();
            land.InsertKeyFrame(1, Vector3.One, EaseOut);
            land.Duration = TimeSpan.FromMilliseconds(Animate ? 260 : 1);
            land.Target = "Scale";
            element.StartAnimation(land);
        }
        FadeTo(IntroLayer, 0, 180);
        await Task.Delay(200);
        if (ticket == _introTicket) EndIntro();
    }

    private void EndIntro()
    {
        _introOn = false;
        IntroLayer.SizeChanged -= CenterHome;
        IntroLayer.Visibility = Visibility.Collapsed;
        foreach (var child in IntroLayer.Children) ElementCompositionPreview.SetElementChildVisual(child, null);
        IntroLayer.Children.Clear();
        SetPointer(visible: !_padInUse);
        PickMusicSoon(1); // nothing changes if it is on
    }

    private void HideRow()
    {
        _rowWaits = true;
        foreach (var tile in _shelf.Take(RowTiles)) tile.O.Snap(0);
    }

    // ---------- What it is made of ----------

    /// <summary>Black over the whole screen, and the hole that opens in it, its wide soft edge in the mark's green.</summary>
    private SpriteVisual OpeningCover()
    {
        var hole = _c.CreateRadialGradientBrush();
        hole.MappingMode = CompositionMappingMode.Relative;
        hole.EllipseCenter = new Vector2(0.5f);
        foreach (var (at, color) in new[] { (0f, Argb(0x0010301A)), (0.16f, Argb(0x0010301A)), (0.34f, Argb(0x34123A1E)), (0.52f, Argb(0x800C2814)), (0.7f, Argb(0xC806160A)), (0.86f, Argb(0xF2020703)), (1f, Argb(0xFF000000)) })
            hole.ColorStops.Add(_c.CreateColorGradientStop(at, color));
        var open = _c.CreateVector2KeyFrameAnimation();
        open.InsertKeyFrame(0, new Vector2(0.0001f));
        open.InsertKeyFrame(1, new Vector2(3.6f, 4.4f), _c.CreateCubicBezierEasingFunction(new(0.5f, 0.05f), new(0.75f, 0.6f)));
        (open.Duration, open.DelayTime) = (TimeSpan.FromMilliseconds(OpenMs), TimeSpan.FromMilliseconds(OpenAt));
        open.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        hole.StartAnimation("EllipseRadius", open);
        var cover = _c.CreateSpriteVisual();
        cover.RelativeSizeAdjustment = Vector2.One;
        cover.Brush = hole;
        return cover;
    }

    // The mark's own measures (the icon at 256 by 256): 40 to 216 across, 84 to 182 down.
    private const float MarkLeft = 40, MarkTop = 84, MarkRight = 216, MarkBottom = 182, MarkScale = 1.9f;
    private const float MarkSharp = 2.4f; // drawn this much larger than the design canvas has it: enough for a 4K TV
    // The light runs up a line from below the mark to above it. Its front is a bright edge; behind it the mark takes on its
    // own colors, ahead of it the mark is dark. All of it is measured in the icon's units.
    private const float Behind = 74, Ahead = 26, LineFrom = MarkBottom + Ahead + Behind, LineTo = MarkTop - Behind - Ahead;
    private const float LineLength = LineFrom - LineTo;

    /// <summary>One stop of the light on its way up the line: where it and its color begin and end. Each has an animation of
    /// its own: stops that follow a shared number (an expression) are drawn once and then stand still.</summary>
    private sealed record LightStop(CompositionColorGradientStop Stop, float From, float To, uint Lit)
    {
        public void Rise(int delay, int ms)
        {
            var c = Stop.Compositor;
            var easing = c.CreateCubicBezierEasingFunction(new(0.35f, 0f), new(0.55f, 1f));
            var up = c.CreateScalarKeyFrameAnimation();
            up.InsertKeyFrame(0, From);
            up.InsertKeyFrame(1, To, easing);
            Start("Offset", up);
            var color = c.CreateColorKeyFrameAnimation();
            color.InsertKeyFrame(0, Stop.Color);
            color.InsertKeyFrame(1, Argb(Lit), easing);
            if (Stop.Color != Argb(Lit)) Start("Color", color);

            void Start(string property, KeyFrameAnimation move)
            {
                (move.Duration, move.DelayTime) = (TimeSpan.FromMilliseconds(ms), TimeSpan.FromMilliseconds(delay));
                move.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
                Stop.StartAnimation(property, move);
            }
        }
    }

    /// <summary>The launcher's mark, the controller from its icon, drawn as shapes so it is sharp at any size, and the stops of
    /// the light in it. Shown as one picture of the shapes, so it fades as a whole: on their own they show through each other.</summary>
    private (SpriteVisual Mark, List<LightStop> Light) MakeMark()
    {
        const uint low = 0xFF44BC53, high = 0xFFB5F27B, front = 0xFFF1FFDF, dark = 0xFF161D1E;
        var light = new List<LightStop>();
        var fill = _c.CreateLinearGradientBrush();
        fill.MappingMode = CompositionMappingMode.Absolute;
        fill.StartPoint = new Vector2(0, LineFrom);
        fill.EndPoint = new Vector2(0, LineTo);
        // At the end the first two are the bottom and the top of the mark, and the light is out of it.
        const float top = 1 - (Ahead + Behind) / LineLength;
        Stop(0, (LineFrom - MarkBottom) / LineLength, low, low);
        Stop(0, top, low, high);
        Stop(Behind / LineLength, top + Behind / LineLength, front, front);
        Stop((Behind + Ahead) / LineLength, 1, dark, dark);
        fill.ColorStops.Add(_c.CreateColorGradientStop(1, Argb(dark)));

        var body = _c.CreateRoundedRectangleGeometry();
        (body.Offset, body.Size, body.CornerRadius) = (new(44, 84.4f), new(168, 69.2f), new(30));
        var shapes = _c.CreateContainerShape();
        (shapes.Offset, shapes.Scale) = (new Vector2(-MarkLeft, -MarkTop) * MarkScale * MarkSharp, new Vector2(MarkScale * MarkSharp));
        Add(body, fill);
        Add(Oval(71.6f, 138.8f, 31.6f, 43), fill);
        Add(Oval(184.4f, 138.8f, 31.6f, 43), fill);
        // The D-pad and the two buttons are holes: what shows in them is the dark behind.
        var hole = _c.CreateColorBrush(Microsoft.UI.Colors.Black);
        Add(Bar(72, 93, 17.2f, 52.2f), hole);
        Add(Bar(54.5f, 110.4f, 52.2f, 17.4f), hole);
        Add(Oval(169.5f, 113.2f, 9.6f, 9.6f), hole);
        Add(Oval(183.7f, 129.9f, 9.6f, 9.6f), hole);

        var drawn = _c.CreateShapeVisual();
        drawn.Size = new Vector2(MarkRight - MarkLeft, MarkBottom - MarkTop) * MarkScale * MarkSharp;
        drawn.Shapes.Add(shapes);
        var picture = _c.CreateVisualSurface();
        (picture.SourceVisual, picture.SourceSize) = (drawn, drawn.Size);
        var mark = _c.CreateSpriteVisual();
        mark.Brush = _c.CreateSurfaceBrush(picture);
        mark.Size = drawn.Size / MarkSharp;
        mark.Offset = new Vector3((1920 - mark.Size.X) / 2, (1080 - mark.Size.Y) / 2, 0);
        mark.CenterPoint = new Vector3(mark.Size / 2, 0);
        return (mark, light);

        void Stop(float from, float to, uint unlit, uint lit)
        {
            var stop = _c.CreateColorGradientStop(from, Argb(unlit));
            fill.ColorStops.Add(stop);
            light.Add(new LightStop(stop, from, to, lit));
        }
        void Add(CompositionGeometry geometry, CompositionBrush brush)
        {
            var shape = _c.CreateSpriteShape(geometry);
            shape.FillBrush = brush;
            shapes.Shapes.Add(shape);
        }
        CompositionEllipseGeometry Oval(float x, float y, float rx, float ry)
        {
            var oval = _c.CreateEllipseGeometry();
            (oval.Center, oval.Radius) = (new(x, y), new(rx, ry));
            return oval;
        }
        CompositionRoundedRectangleGeometry Bar(float x, float y, float width, float height)
        {
            var bar = _c.CreateRoundedRectangleGeometry();
            (bar.Offset, bar.Size, bar.CornerRadius) = (new(x, y), new(width, height), new(3));
            return bar;
        }
    }

    /// <summary>The mark comes out of the dark, the light rises through it, and it goes with the light as the screen opens.</summary>
    private void LightUp(SpriteVisual mark)
    {
        var opacity = _c.CreateScalarKeyFrameAnimation();
        const float whole = OpenAt + 320;
        opacity.InsertKeyFrame(0, 0);
        opacity.InsertKeyFrame(MarkAt / whole, 0);
        opacity.InsertKeyFrame((MarkAt + 420) / whole, 1, EaseOut);
        opacity.InsertKeyFrame(OpenAt / whole, 1);
        opacity.InsertKeyFrame(1, 0, _c.CreateCubicBezierEasingFunction(new(0.3f, 0f), new(0.6f, 1f)));
        opacity.Duration = TimeSpan.FromMilliseconds(whole);
        mark.StartAnimation("Opacity", opacity);

        var size = _c.CreateVector3KeyFrameAnimation();
        size.InsertKeyFrame(0, new Vector3(0.94f, 0.94f, 1));
        size.InsertKeyFrame(OpenAt / whole, Vector3.One, _c.CreateCubicBezierEasingFunction(new(0.2f, 0.7f), new(0.3f, 1f)));
        size.InsertKeyFrame(1, new Vector3(1.24f, 1.24f, 1), _c.CreateCubicBezierEasingFunction(new(0.6f, 0f), new(0.8f, 0.8f)));
        size.Duration = TimeSpan.FromMilliseconds(whole);
        mark.StartAnimation("Scale", size);
    }

    private void At(CompositionObject target, string property, int delay, int ms, float from, float to)
    {
        var move = _c.CreateScalarKeyFrameAnimation();
        move.InsertKeyFrame(0, from);
        move.InsertKeyFrame(1, to, EaseOut);
        (move.Duration, move.DelayTime) = (TimeSpan.FromMilliseconds(ms), TimeSpan.FromMilliseconds(delay));
        move.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        target.StartAnimation(property, move);
    }

    private static Windows.UI.Color Argb(uint argb) =>
        Windows.UI.Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
}
