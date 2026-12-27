using GameLauncher.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace GameLauncher;

/// <summary>
/// The graphics card's memory: as little of it as possible, and the game gets most of that.
/// - Windows counts a picture twice for a program when a second Direct3D device of that program opens it once it is on the
///   card, and takes it off once when it is gone. That is how WinUI's own pictures work: its device makes them, its
///   compositor's draws them. On an NVIDIA card one across a 1440p screen left 45 MB behind that way (15 for the picture and
///   30 for a wider copy the driver keeps), so a minute of moving along the row read as 1.3 GB in Task Manager's "Dedicated
///   GPU memory", most of it long gone. The pictures across the screen are therefore drawn in the computer's own memory
///   (<see cref="ScreenPicture"/>): only the compositor puts them on the card, without the wider copy, and they are counted
///   right.
/// - While a game covers the launcher, nothing of it can be seen but black. What is drawn in the window then shrinks to a
///   fraction of its size, since Windows draws that by turns into three pictures as large as the window. The window itself
///   stays as it is, black, right behind the game, and all is back as soon as the game's window goes, before the black
///   fades.
/// (Swap chains would be counted right too, but the glass of the menus can't see them.)
/// </summary>
public sealed partial class ConsoleView
{
    // ---------- The pictures across the screen ----------

    /// <param name="Foot">How far down the screen it goes: 1 when it fills it.</param>
    private sealed record BigPicture(ScreenPicture Pixels, string Path, double Foot);

    private readonly Dictionary<Grid, BigPicture> _on = [];    // what shows which
    private readonly Dictionary<Grid, SpriteVisual> _drawn = []; // and what draws it there

    private BigPicture? PictureOn(Grid place) => _on.GetValueOrDefault(place);

    /// <summary>Draws a picture file at the screen's size, off this thread. Null when it can't be read, or when by then it isn't
    /// <paramref name="wanted"/> any more.</summary>
    private async Task<BigPicture?> DrawPicture(string path, Kind kind, float bars, Func<bool> wanted)
    {
        var (width, height) = ScreenPixels();
        var pixels = new ScreenPicture(width, height);
        var foot = await SharpPicture.DrawAsync(path, pixels, kind == Kind.Scene, bars, 0xFF08090C, wanted);
        if (foot is { } to && wanted()) return new BigPicture(pixels, path, to);
        pixels.Dispose();
        return null;
    }

    private void Put(Grid place, BigPicture picture)
    {
        var before = PictureOn(place);
        if (before == picture) return;
        if (!_drawn.TryGetValue(place, out var visual))
        {
            visual = _drawn[place] = _c.CreateSpriteVisual();
            var brush = _c.CreateSurfaceBrush();
            brush.Stretch = CompositionStretch.Fill;
            visual.Brush = brush;
            ElementCompositionPreview.SetElementChildVisual(place, visual);
        }
        _on[place] = picture;
        picture.Pixels.ShowWith((CompositionSurfaceBrush)visual.Brush);
        visual.IsVisible = true;
        LeaveBe(before);
    }

    private void TakeOff(Grid place)
    {
        if (!_on.Remove(place, out var before)) return;
        _drawn[place].IsVisible = false;
        ((CompositionSurfaceBrush)_drawn[place].Brush).Surface = null;
        LeaveBe(before);
    }

    private void LeaveBe(BigPicture? picture)
    {
        if (picture is not null && !_on.ContainsValue(picture)) picture.Pixels.Dispose();
    }

    /// <summary>The screen's size in pixels. The view's own isn't enough: as console mode opens, the picture of the game it
    /// opens on is asked for before the view has been laid out, so the display the window fills says how large it will be.</summary>
    private (int Width, int Height) ScreenPixels()
    {
        var scale = XamlRoot?.RasterizationScale ?? 1;
        double width = ActualWidth * scale, height = ActualHeight * scale;
        if (XamlRoot?.ContentIslandEnvironment is { } island
            && DisplayArea.GetFromWindowId(island.AppWindowId, DisplayAreaFallback.Nearest).OuterBounds is var screen && screen.Width > width)
            (width, height) = (screen.Width, screen.Height);
        return width >= 640 && height >= 360 ? ((int)Math.Round(width), (int)Math.Round(height)) : (1920, 1080);
    }

    /// <summary>Console mode closed: it starts afresh the next time.</summary>
    private void LeavePictures()
    {
        _revealTicket++;
        _artPath = null;
        _artFront = null;
        ArtFrameA.OpacityTransition = ArtFrameB.OpacityTransition = null;
        ArtFrameA.Opacity = ArtFrameB.Opacity = 0;
        TakeOff(ArtA);
        TakeOff(ArtB);
    }

    // ---------- While a game runs ----------

    private const int LetGoAfter = 2000; // ms behind the game: not for a glance at it

    private bool _small; // it is let go of
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _letGoWait;

    /// <summary>The game is in front, over all of the launcher.</summary>
    private void LetGoSoon()
    {
        if (_letGoWait is null)
        {
            _letGoWait = DispatcherQueue.CreateTimer();
            _letGoWait.IsRepeating = false;
            _letGoWait.Interval = TimeSpan.FromMilliseconds(LetGoAfter);
            _letGoWait.Tick += (_, _) => { if (_curtain && !_resuming && _follow is { Leaving: false, Back: false }) LetGo(); };
        }
        _letGoWait.Stop();
        _letGoWait.Start();
    }

    private void LetGo()
    {
        if (_small) return;
        _small = true;
        _host.DrawSmall(true);
        // The three pictures of the window only take their new size when their turn to be drawn comes, and nothing changes
        // behind a game. So a few frames are asked for: black, and a black nobody can tell from it.
        var frames = 8;
        CompositionTarget.Rendering += Draw;

        void Draw(object? sender, object e)
        {
            var last = --frames <= 0 || !_small;
            BackBlack.Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 0, (byte)(last ? 0 : frames % 2)));
            if (last) CompositionTarget.Rendering -= Draw;
        }
    }

    /// <summary>All of it as it was, before anything of it is seen.</summary>
    private void TakeBack()
    {
        _letGoWait?.Stop();
        if (!_small) return;
        _small = false;
        _host.DrawSmall(false);
    }
}
