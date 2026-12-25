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
/// cover from the top left corner to the bottom right one, the way it does over a glossy box you turn in your hand, and again
/// every few seconds while you stay. One soft shine, white in the middle and in a light shade of the cover's color to the sides.
/// The light stays inside the cover. Each pass is handed to the compositor in one go and thrown away after it; in between
/// nothing runs but the wait for the next. None while a menu, a question or a page is open, while the window is behind
/// another or nobody is there, and none at all with Windows animations off.
/// </summary>
public sealed partial class ConsoleView
{
    private const int LightRest = 650;                                   // ms on a game until the first
    private const int LightPass = 2100;                                  // ms from corner to corner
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

        var light = MakeLight(new Vector2((float)cover.ActualWidth, (float)cover.ActualHeight), (float)((cover as Grid)?.CornerRadius.TopLeft ?? 0),
            colors is { Length: > 0 } ? PlayColor.For(colors[0]).Fill : White.Color, LightPass);
        _light = (cover, light);
        ElementCompositionPreview.SetElementChildVisual(cover, light);
        LightIn(LightPass + wait);
        await Task.Delay(LightPass + 60);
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

    /// <summary>One pass of the light over a cover, already on its way: it enters at the top left corner and leaves at the
    /// bottom right one.</summary>
    /// <param name="tint">A light shade of the cover's color, for the soft sides of the shine: it shows where the picture is
    /// white too.</param>
    private ContainerVisual MakeLight(Vector2 size, float corner, Windows.UI.Color tint, int ms)
    {
        var root = _c.CreateContainerVisual();
        root.Size = size;
        var clip = _c.CreateRectangleClip(0, 0, size.X, size.Y);
        clip.TopLeftRadius = clip.TopRightRadius = clip.BottomLeftRadius = clip.BottomRightRadius = new Vector2(corner);
        root.Clip = clip;

        // The rim of a circle far larger than the cover, so the shine is a line with only a hint of a bend. It moves at 45
        // degrees through the cover's middle; "across" is how far it is that way from the one corner to the other.
        var across = (size.X + size.Y) / MathF.Sqrt(2);
        var half = size.X * 0.46f;    // from the middle of the shine to where it is gone
        var bend = across * 1.8f;     // the circle, to the middle of the shine
        var whole = bend + half;
        var brush = _c.CreateRadialGradientBrush();
        (brush.EllipseCenter, brush.EllipseRadius) = (new Vector2(0, 0.5f), new Vector2(1, 0.5f));
        foreach (var (at, part, white) in Shine)
        {
            byte Mix(byte own) => (byte)(own + (255 - own) * white);
            brush.ColorStops.Add(_c.CreateColorGradientStop((bend + at * half) / whole,
                Windows.UI.Color.FromArgb((byte)(255 * ShineStrength * part), Mix(tint.R), Mix(tint.G), Mix(tint.B))));
        }
        var shine = _c.CreateSpriteVisual();
        shine.Brush = brush;
        shine.Size = new Vector2(whole, whole * 2);
        shine.AnchorPoint = new Vector2(0, 0.5f);
        shine.RotationAngleInDegrees = 45;
        root.Children.InsertAtTop(shine);

        var lag = across / 8 / 1.8f; // the ends of the line come after its middle
        var move = _c.CreateVector3KeyFrameAnimation();
        move.InsertKeyFrame(0, At(-half));
        move.InsertKeyFrame(1, At(across + half + lag), _c.CreateCubicBezierEasingFunction(new(0.36f, 0.2f), new(0.64f, 0.8f)));
        move.Duration = TimeSpan.FromMilliseconds(ms);
        shine.StartAnimation("Offset", move);
        return root;

        // Where the circle's middle is when the shine is this far from the top left corner.
        Vector3 At(float way) => new(size / 2 + new Vector2((way - across / 2 - bend) / MathF.Sqrt(2)), 0);
    }

    private const float ShineStrength = 0.5f;

    /// <summary>The shine from its back to its front (-1 to 1): how bright, and how white rather than the cover's color. The
    /// same soft slope on both sides, so no edge shows.</summary>
    private static readonly (float At, float Part, float White)[] Shine =
    [
        (-1, 0, 0), (-0.82f, 0.05f, 0), (-0.62f, 0.2f, 0.1f), (-0.42f, 0.48f, 0.4f), (-0.22f, 0.82f, 0.8f), (-0.08f, 0.98f, 1), (0, 1, 1),
        (0.08f, 0.98f, 1), (0.22f, 0.82f, 0.8f), (0.42f, 0.48f, 0.4f), (0.62f, 0.2f, 0.1f), (0.82f, 0.05f, 0), (1, 0, 0),
    ];
}
