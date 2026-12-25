using System.Numerics;
using GameLauncher.Models;
using GameLauncher.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;

namespace GameLauncher;

/// <summary>
/// Light on the cover under the highlight, in the row and in the library: once you rest on a game, light glides over its
/// cover the way it does over a glossy box you turn in your hand, and again every few seconds while you stay.
/// It is two curved lines of light with soft trails, one running into the other and out of it again, and a glow in a light shade
/// of the cover's own color with them. How they lean and bend, how high they pass, how long they take and how long it is until
/// the next are different every time, so it never reads as a loop.
/// The light stays inside the cover. Each pass is handed to the compositor in one go and thrown away after it; in between
/// nothing runs but the wait for the next. None while a menu, a question or a page is open, while the window is behind
/// another or nobody is there, and none at all with Windows animations off.
/// </summary>
public sealed partial class ConsoleView
{
    private const int LightRest = 650;                                   // ms on a game until the first
    private static readonly (int From, int To) LightWait = (3500, 7000); // ms from one's end to the next

    private DispatcherQueueTimer? _lightTimer;
    private object? _lightFor;                                           // the tile or the library's game it is for
    private (FrameworkElement Cover, ContainerVisual Light)? _light;     // the pass that is on now
    private int _lightTicket;

    /// <summary>What is under the white highlight, when that is a game's cover.</summary>
    private object? LightTarget =>
        !_awake || _idle || _pageGame is not null || !Animate ? null
        : _library ? _zone == Zone.Grid && _gridIndex < _libraryGames.Count ? _libraryGames[_gridIndex] : null
        : _zone == Zone.Shelf && FocusedShelfGame is not null ? _shelf[_shelfIndex] : null;

    /// <summary>The highlight may be somewhere else now: the light leaves the old cover and comes to the new one once you
    /// have rested on it. Nothing happens when it is where it was.</summary>
    private void FollowLight()
    {
        var target = LightTarget;
        if (ReferenceEquals(target, _lightFor)) return;
        _lightFor = target;
        EndLight();
        _lightTimer?.Stop();
        if (target is not null) LightIn(LightRest);
    }

    private void LightIn(int ms)
    {
        if (_lightTimer is null)
        {
            _lightTimer = DispatcherQueue.CreateTimer();
            _lightTimer.IsRepeating = false;
            _lightTimer.Tick += (_, _) => PassLight();
        }
        _lightTimer.Interval = TimeSpan.FromMilliseconds(ms);
        _lightTimer.Start();
    }

    private async void PassLight()
    {
        if (_lightFor is null || !ReferenceEquals(LightTarget, _lightFor)) { FollowLight(); return; }
        var wait = Random.Shared.Next(LightWait.From, LightWait.To);
        var (cover, game) = _lightFor switch
        {
            ShelfTile tile => (tile.Element, tile.Game),
            Game g => ((LibraryGrid.ContainerFromItem(g) as GridViewItem)?.ContentTemplateRoot as FrameworkElement, g),
            _ => (null, null),
        };
        if (cover is not { ActualWidth: > 0 } || game is null || !OnlyThePage || _overlays.Count > 0 || _introOn || _sleepSoon)
        {
            LightIn(wait);
            return;
        }
        var ticket = ++_lightTicket;
        var source = game.CoverPath ?? game.HeroPath;
        var colors = source is null ? TilePalette.Colors(game.Id) : await Palette.ForAsync(source);
        if (ticket != _lightTicket) return; // moved on meanwhile

        var ms = Random.Shared.Next(2700, 3600);
        var light = MakeLight(new Vector2((float)cover.ActualWidth, (float)cover.ActualHeight), (float)((cover as Grid)?.CornerRadius.TopLeft ?? 0),
            colors is { Length: > 0 } ? PlayColor.For(colors[0]).Fill : White.Color, ms);
        _light = (cover, light);
        ElementCompositionPreview.SetElementChildVisual(cover, light);
        LightIn(ms + wait);
        await Task.Delay(ms + 60);
        if (ticket == _lightTicket) DropLight();
    }

    /// <summary>The highlight left, or something came over the page: what is on the cover goes out quickly.</summary>
    private async void EndLight()
    {
        var ticket = ++_lightTicket;
        if (_light is not { } on) return;
        Fade(on.Light, 0, 140);
        await Task.Delay(160);
        if (ticket == _lightTicket) DropLight();
    }

    private void DropLight()
    {
        if (_light is not { } on) return;
        _light = null;
        ElementCompositionPreview.SetElementChildVisual(on.Cover, null);
        on.Light.Dispose();
    }

    /// <summary>One pass of the light over a cover, already on its way.</summary>
    /// <param name="tint">A light shade of the cover's color, which also shows where the picture is white.</param>
    private ContainerVisual MakeLight(Vector2 size, float corner, Windows.UI.Color tint, int ms)
    {
        var root = _c.CreateContainerVisual();
        root.Size = size;
        var clip = _c.CreateRectangleClip(0, 0, size.X, size.Y);
        clip.TopLeftRadius = clip.TopRightRadius = clip.BottomLeftRadius = clip.BottomRightRadius = new Vector2(corner);
        root.Clip = clip;

        var white = Windows.UI.Color.FromArgb(255, 255, 255, 255);
        var strength = Between(0.85f, 1.1f);
        var lean = Between(12, 24);
        var height = Between(0.3f, 0.65f); // where the middle of the wave crosses
        var climb = Between(-0.22f, 0.1f); // and how far up or down it drifts on the way
        // The color goes ahead, the first wave behind it. The second sets off late, bends more and is quicker, so it runs into
        // the first on the way and out of it again: that is the shimmer.
        Wave(LightPool, tint, 0.22f, new(1.5f, 1.3f), lean - 8, new(-1.6f, 0.95f), height, climb * 0.5f, 0, 0.9f);
        Wave(LightWave, white, 0.44f, new(0.95f, 1.25f), lean, new(-1.15f, 0.9f), height, climb, 0.02f, 0.92f);
        Wave(LightWave, white, 0.34f, new(0.62f, 0.95f), lean + Between(9, 20), new(-0.88f, 1.1f), 1 - height, -climb, Between(0.16f, 0.24f), 0.74f);
        return root;

        // The front half of a large ellipse, its light gathered at the edge, so what crosses the cover is a curved line of light
        // with a soft trail. Sizes and places are in cover widths and heights. Sideways and up or down are eased differently, so
        // its path bends, and it turns and swells a little on the way.
        void Wave((float At, float Part)[] fall, Windows.UI.Color color, float alpha, Vector2 radius, float angle, Vector2 way, float y, float drift, float delay, float share)
        {
            var brush = _c.CreateRadialGradientBrush();
            (brush.EllipseCenter, brush.EllipseRadius) = (new Vector2(0, 0.5f), new Vector2(1, 0.5f));
            foreach (var (at, part) in fall)
                brush.ColorStops.Add(_c.CreateColorGradientStop(at, Windows.UI.Color.FromArgb((byte)(255 * alpha * strength * part), color.R, color.G, color.B)));
            var wave = _c.CreateSpriteVisual();
            wave.Brush = brush;
            wave.Size = new Vector2(size.X * radius.X, size.Y * radius.Y * 2);
            wave.AnchorPoint = new Vector2(0, 0.5f);
            wave.Offset = new Vector3(size.X * way.X, size.Y * (y - drift), 0);
            root.Children.InsertAtTop(wave);

            Move("Offset.X", size.X * way.X, size.X * way.Y, new(0.32f, 0.2f), new(0.62f, 0.86f));
            Move("Offset.Y", size.Y * (y - drift), size.Y * (y + drift), new(0.7f, 0f), new(0.4f, 1f));
            Move("RotationAngleInDegrees", angle - 7, angle + 7, new(0.5f, 0f), new(0.5f, 1f));
            var gentle = _c.CreateCubicBezierEasingFunction(new(0.4f, 0f), new(0.6f, 1f));
            var swell = _c.CreateVector3KeyFrameAnimation();
            swell.InsertKeyFrame(0, new Vector3(0.9f, 1.1f, 1));
            swell.InsertKeyFrame(0.5f, new Vector3(1.08f, 0.95f, 1), gentle);
            swell.InsertKeyFrame(1, new Vector3(0.94f, 1.1f, 1), gentle);
            Start("Scale", swell);

            void Move(string property, float first, float last, Vector2 a, Vector2 b)
            {
                var move = _c.CreateScalarKeyFrameAnimation();
                move.InsertKeyFrame(0, first);
                move.InsertKeyFrame(1, last, _c.CreateCubicBezierEasingFunction(a, b));
                Start(property, move);
            }
            void Start(string property, KeyFrameAnimation move)
            {
                (move.Duration, move.DelayTime) = (TimeSpan.FromMilliseconds(ms * share), TimeSpan.FromMilliseconds(ms * delay));
                move.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
                wave.StartAnimation(property, move);
            }
        }
        static float Between(float from, float to) => from + (to - from) * Random.Shared.NextSingle();
    }

    /// <summary>How bright a wave is from its middle to its edge: a long trail, the line itself, and a soft front.</summary>
    private static readonly (float At, float Part)[] LightWave =
        [(0, 0), (0.36f, 0), (0.56f, 0.05f), (0.7f, 0.16f), (0.8f, 0.43f), (0.86f, 0.82f), (0.89f, 1), (0.92f, 0.8f), (0.955f, 0.3f), (0.98f, 0.07f), (1, 0)];

    /// <summary>The color that comes with it: wide, with no line in it.</summary>
    private static readonly (float At, float Part)[] LightPool =
        [(0, 0), (0.25f, 0), (0.42f, 0.2f), (0.58f, 0.7f), (0.68f, 1), (0.78f, 0.72f), (0.9f, 0.2f), (1, 0)];
}
