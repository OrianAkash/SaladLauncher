using GameLauncher.Models;
using GameLauncher.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GameLauncher;

/// <summary>What a game's page in console mode changes. Each is saved the way the desktop saves it.</summary>
internal partial interface IConsoleHost
{
    /// <summary>The games taken out of the library with Hide, by name.</summary>
    IReadOnlyList<Game> HiddenGames { get; }
    void SetHidden(Game game, bool hidden);
    void SetFavorite(Game game, bool favorite);
    /// <summary>Turbo always (true) or never (false) for this game, or null for Default.</summary>
    void SetTurboFor(Game game, bool? on);
    /// <summary>The FPS counter always (true) or never (false) for this game, or null for Default.</summary>
    void SetFpsFor(Game game, bool? on);
    /// <summary>Another cover or banner: a file that is in the launcher's art folder already, or null for the automatic one.
    /// The picture it had stays on the disk, in case you change your mind (GameLibrary.DeleteArt once you didn't).</summary>
    void SetPicture(Game game, bool banner, string? file);
}

/// <summary>
/// A game's page in console mode (ConsoleView.GamePage.cs) from the window's side, and favorites. The same fields as Edit
/// and Game settings on the desktop, saved the same way, so what is set in one place shows in the other.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The game as it is now: a scan meanwhile made a new copy of it.</summary>
    private Game Latest(Game game) => _games.Find(g => g.Id == game.Id) ?? game;

    IReadOnlyList<Game> IConsoleHost.HiddenGames =>
        _games.Where(g => g.Hidden).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    void IConsoleHost.SetHidden(Game game, bool hidden) => SetHidden(Latest(game), hidden);

    public void SetFavorite(Game game, bool favorite)
    {
        Latest(game).Favorite = favorite;
        SaveLibrary();
        if (!_inConsole) ApplyFilter(keepSelection: true, keepTiles: true); // to its new place
        ConsoleGamesChanged();
    }

    void IConsoleHost.SetTurboFor(Game game, bool? on)
    {
        game = Latest(game);
        game.UseTurbo = on;
        SaveLibrary();
        if (on == false) _ = EndTurboForAsync(game); // off counts at once, also when the game is running
    }

    private async Task EndTurboForAsync(Game game)
    {
        if (await Task.Run(() => Turbo.IsOnFor(game))) await EndTurboAsync(early: false);
    }

    void IConsoleHost.SetFpsFor(Game game, bool? on)
    {
        game = Latest(game);
        game.ShowFps = on;
        SaveLibrary();
        FrameRate.OwnSettingChanged(game);
    }

    void IConsoleHost.SetPicture(Game game, bool banner, string? file)
    {
        game = Latest(game);
        if (game.IsAdded) { if (banner) game.HeroPath = file; else game.CoverPath = file; }
        else if (banner) (game.UserBanner, game.HeroPath) = (file, file ?? game.ScannedHero);
        else (game.UserCover, game.CoverPath) = (file, file ?? game.ScannedCover);
        ArtLibrary.Apply(new[] { game }); // pictures found or made before, where the launcher has none
        game.ArtChanged();
        if (ReferenceEquals(game, _heroGame)) _heroGame = null; // reload its banner
        SaveLibrary();
        ApplyFilter(keepSelection: true);
        if (ReferenceEquals(game, _selected)) { _washKey = null; UpdateWash(game); }
        ConsoleGamesChanged();
        _ = FillArtAsync(); // none left at all: found on Steam, or made from its icon, in the background
    }

    // ---------- The desktop's own way to it (the tile menu) ----------

    private void Favorite_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not Game g) return;
        var on = !g.Favorite;
        SetFavorite(g, on);
        ShowToast(on ? $"{g.Name} is a favorite" : $"{g.Name} is no longer a favorite",
                  on ? "Favorites come right after the game you played last" : null, InfoBarSeverity.Success);
    }
}
