using GameLauncher.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace GameLauncher;

/// <summary>
/// Where the window is and how big: the way you left it, also when that was maximized. Saved a moment after it was moved or
/// sized (window.json), so it holds when the PC is switched off with the launcher open. On a screen that isn't there any
/// more it opens the way it does the first time.
/// </summary>
public sealed partial class MainWindow
{
    private const int FirstWidth = 1320, FirstHeight = 900;
    /// <summary>The least it can be made: the top bar with everything in it, the banner and the top of a row of covers.</summary>
    private const int LeastWidth = 760, LeastHeight = 560;

    private DispatcherTimer? _placeTimer;
    /// <summary>Where Windows put it, until there is a place to remember: maximized right away the first time, it goes back to this.</summary>
    private WindowPlace? _firstPlace;
    /// <summary>It was left maximized, and hasn't been on screen yet.</summary>
    private bool _opensMaximized;

    private void SetUpPlace()
    {
        if (AppWindow.Presenter is OverlappedPresenter p) (p.PreferredMinimumWidth, p.PreferredMinimumHeight) = (LeastWidth, LeastHeight);
        var place = WindowSettings.Current.Place;
        if (place is not null && IsOnScreen(place))
        {
            var there = new RectInt32(place.Left, place.Top, Math.Max(place.Width, LeastWidth), Math.Max(place.Height, LeastHeight));
            AppWindow.MoveAndResize(there);
            // On a screen with another scale, Windows resized it again as it got there.
            if (AppWindow.Size.Width != there.Width || AppWindow.Size.Height != there.Height) AppWindow.Resize(new SizeInt32(there.Width, there.Height));
        }
        else AppWindow.Resize(new SizeInt32(FirstWidth, FirstHeight));
        _opensMaximized = place is { Maximized: true };
        _firstPlace = PlaceNow();

        AppWindow.Changed += (_, e) =>
        {
            if (!e.DidPositionChange && !e.DidSizeChange && !e.DidPresenterChange) return;
            if (_placeTimer is null)
            {
                _placeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
                _placeTimer.Tick += (_, _) => { _placeTimer.Stop(); SavePlace(); };
            }
            _placeTimer.Stop();
            _placeTimer.Start();
        };
    }

    /// <summary>Enough of its title bar is on a screen to take hold of it.</summary>
    private static bool IsOnScreen(WindowPlace place)
    {
        var bar = new RectInt32(place.Left, place.Top, place.Width, 40);
        if (DisplayArea.GetFromRect(bar, DisplayAreaFallback.None)?.WorkArea is not { } screen) return false;
        var wide = Math.Min(bar.X + bar.Width, screen.X + screen.Width) - Math.Max(bar.X, screen.X);
        return wide >= 200 && bar.Y >= screen.Y - 8 && bar.Y + bar.Height <= screen.Y + screen.Height;
    }

    private void SavePlace()
    {
        if (_inConsole || !AppWindow.IsVisible || AppWindow.Presenter is not OverlappedPresenter { State: var state } || state == OverlappedPresenterState.Minimized) return;
        // Maximized, where it goes back to stays what it was before.
        var now = state == OverlappedPresenterState.Maximized ? (WindowSettings.Current.Place ?? _firstPlace ?? PlaceNow()) with { Maximized = true } : PlaceNow();
        if (now == WindowSettings.Current.Place) return;
        WindowSettings.Current.Place = now;
        WindowSettings.Save();
    }

    private WindowPlace PlaceNow() => new(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height, Maximized: false);

    /// <summary>The first time on screen.</summary>
    public void Open()
    {
        MaximizeAsLeft();
        Activate();
    }

    private void MaximizeAsLeft()
    {
        if (!_opensMaximized || AppWindow.Presenter is not OverlappedPresenter p) return;
        _opensMaximized = false;
        p.Maximize();
    }
}
