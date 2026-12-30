using GameLauncher.Models;
using GameLauncher.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace GameLauncher;

/// <summary>
/// Changing the library by hand: add a game the scanners can't find (like Steam's "Add a Non-Steam
/// Game"), edit or remove games you added, and hide or show any game.
/// Hiding is the way to drop a game a scanner finds (it would come back on the next scan otherwise),
/// so it is instant and undone with Undo (Ctrl+Z) or later with "Show hidden games" in the gear menu.
/// Removing only exists for games you added, and asks first.
/// </summary>
public sealed partial class MainWindow
{
    private bool _dialogOpen;

    // ---------- Tile menu ----------

    /// <summary>One menu serves every tile (TileMenu in the XAML): it learns its game from the tile it opens on.</summary>
    private void TileMenu_Opening(object sender, object e)
    {
        if (sender is not MenuFlyout menu || (menu.Target as FrameworkElement)?.DataContext is not Game g) return;
        foreach (var item in menu.Items)
        {
            item.Tag = g; // what each item's Click acts on
            item.Visibility = AutomationProperties.GetAutomationId(item) switch
            {
                "Folder" => g.InstallDir is { } dir && Directory.Exists(dir),
                "Remove" => g.IsAdded,
                "Hide" => !g.Hidden,
                "Unhide" => g.Hidden,
                "Favorite" => !g.Hidden && !g.Favorite,
                "Unfavorite" => g.Favorite,
                _ => true,
            } ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // ---------- Hide / show ----------

    private void Hide_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is Game g) SetHidden(g, true);
    }

    private void Unhide_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is Game g) SetHidden(g, false);
    }

    /// <summary>Games hidden this session, latest last: what Ctrl+Z brings back, one at a time.</summary>
    private readonly Stack<Game> _hiddenUndo = new();

    private void SetHidden(Game game, bool hidden)
    {
        game.Hidden = hidden;
        if (ReferenceEquals(game, _heroGame)) _heroGame = null;
        SaveLibrary();
        RebuildSourceBar();
        ApplyFilter(keepSelection: true);
        if (hidden) _hiddenUndo.Push(game);
        if (_inConsole) { ConsoleGamesChanged(); return; } // it says so itself
        if (hidden)
        {
            ShowToast($"Hid {game.Name}", "You can bring it back later from Settings", InfoBarSeverity.Informational,
                      undo: () => { if (game.Hidden && _games.Contains(game)) SetHidden(game, false); });
        }
        else ShowToast($"{game.Name} is back in your library", null, InfoBarSeverity.Success);
    }

    /// <summary>Shows the most recently hidden game that is still hidden. False if there is none.</summary>
    private bool UndoHide()
    {
        while (_hiddenUndo.TryPop(out var game))
            if (game.Hidden && _games.Contains(game))
            {
                SetHidden(game, false);
                return true;
            }
        return false;
    }

    // ---------- Add / edit / remove ----------

    private async void AddGame_Click(object sender, RoutedEventArgs e) => await EditGameAsync(null);

    private async void EditGame_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is Game g) await EditGameAsync(g);
    }

    /// <summary>Opens the Add a game window, or edits a game (any game: one a launcher found keeps how it starts,
    /// and gets your name and pictures on top). Null adds a new one.</summary>
    private async Task EditGameAsync(Game? game)
    {
        if (_dialogOpen) return;
        _dialogOpen = true;
        AddGameDialog dialog;
        try
        {
            dialog = new AddGameDialog(AppWindow.Id, _games, game) { XamlRoot = Root.XamlRoot };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        }
        finally { _dialogOpen = false; }

        if (game is { IsAdded: false }) { SaveEdits(game, dialog); return; }
        var isNew = game is null;
        // Another name or program may be another game: art found for the old one is looked up afresh.
        if (game is not null && (game.Name != dialog.GameName || game.LaunchTarget != dialog.Target)) ArtLibrary.Forget(game);
        game ??= new Game { Id = Game.AddedIdPrefix + Guid.NewGuid().ToString("N"), Source = Game.AddedSource };
        game.Name = dialog.GameName;
        game.LaunchTarget = dialog.Target;
        game.Arguments = dialog.Arguments;
        if (dialog.SteamAppId is { } steamId) ArtLibrary.Link(game, steamId); // picked from the suggestions

        // A program file: start it from its own folder (many games need that), and "Open install folder"
        // goes there. Shortcuts carry their own start folder; links (steam://...) have none.
        var ext = Path.GetExtension(dialog.Target);
        var isProgram = File.Exists(dialog.Target) && (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".bat", StringComparison.OrdinalIgnoreCase) || ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase));
        game.InstallDir = game.WorkingDirectory = isProgram ? Path.GetDirectoryName(dialog.Target) : null;

        try
        {
            if (dialog.CoverChanged)
            {
                GameLibrary.DeleteArt(game.CoverPath);
                game.CoverPath = dialog.CoverPath is { } cover ? GameLibrary.CopyArt(cover, game.Id, "cover") : null;
            }
            if (dialog.BannerChanged)
            {
                GameLibrary.DeleteArt(game.HeroPath);
                game.HeroPath = dialog.BannerPath is { } banner ? GameLibrary.CopyArt(banner, game.Id, "banner") : null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowToast("Could not copy the art", Plain(ex.Message), InfoBarSeverity.Warning);
        }
        game.ResetArt();
        if (ReferenceEquals(game, _heroGame)) _heroGame = null; // reload its banner

        if (isNew)
        {
            game.Arrived = DateTime.Now;
            _games.Add(game);
            _sourceFilter = AllSources; // make sure the new game is on screen
        }
        _games = GameLibrary.Sort(_games);
        SaveLibrary();
        RebuildSourceBar();
        SearchBox.Text = "";
        ApplyFilter();
        ShowInGrid(game);
        ShowToast(isNew ? $"Added {game.Name}" : $"Saved {game.Name}", null, InfoBarSeverity.Success);
        _ = FillArtAsync(); // no art chosen: found on Steam, or made from its icon, in the background
    }

    /// <summary>
    /// Your name and pictures for a game a launcher found. Kept apart from what the launcher reports
    /// (Game.UserName, UserCover, UserBanner), so every rescan puts them back on top, and Reset can go back.
    /// </summary>
    private void SaveEdits(Game game, AddGameDialog dialog)
    {
        if (game.Name != dialog.GameName)
        {
            ArtLibrary.Forget(game); // pictures found for the old name are looked up afresh
            game.Name = dialog.GameName;
            game.UserName = dialog.GameName == game.ScannedName ? null : dialog.GameName;
        }
        if (dialog.SteamAppId is { } steamId) ArtLibrary.Link(game, steamId);
        try
        {
            if (dialog.CoverChanged)
            {
                GameLibrary.DeleteArt(game.UserCover);
                game.UserCover = !dialog.CoverReset && dialog.CoverPath is { } cover ? GameLibrary.CopyArt(cover, game.Id, "cover") : null;
                game.CoverPath = game.UserCover ?? game.ScannedCover;
            }
            if (dialog.BannerChanged)
            {
                GameLibrary.DeleteArt(game.UserBanner);
                game.UserBanner = !dialog.BannerReset && dialog.BannerPath is { } banner ? GameLibrary.CopyArt(banner, game.Id, "banner") : null;
                game.HeroPath = game.UserBanner ?? game.ScannedHero;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowToast("Could not copy the picture", Plain(ex.Message), InfoBarSeverity.Warning);
        }
        ArtLibrary.Apply(new[] { game }); // pictures found or made before, where the launcher has none
        game.ArtChanged();
        if (ReferenceEquals(game, _heroGame)) _heroGame = null; // reload its banner

        _games = GameLibrary.Sort(_games);
        SaveLibrary();
        ApplyFilter(keepSelection: true);
        ShowInGrid(game);
        if (ReferenceEquals(game, _selected)) { _washKey = null; UpdateWash(game); } // its colors, from the new picture
        ShowToast($"Saved {game.Name}", null, InfoBarSeverity.Success);
        _ = FillArtAsync(); // a new name or Steam game: its pictures, in the background
    }

    /// <summary>Game settings (GameDialog): Turbo, the FPS counter and launch options for this one game.</summary>
    private async void GameSettings_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not Game game || _dialogOpen) return;
        _dialogOpen = true;
        var dialog = new GameDialog(game, TurboOn) { XamlRoot = Root.XamlRoot };
        try { await dialog.ShowAsync(); }
        finally { _dialogOpen = false; }

        // Turbo closes apps: the first time it's wanted, for one game too, you see what it does and pick first.
        var turbo = dialog.UseTurbo;
        if (turbo == true && !Turbo.Settings.Chosen && !await ShowTurboSettingsAsync(turningOn: true)) turbo = game.UseTurbo;

        game = _games.Find(g => g.Id == game.Id) ?? game; // a rescan meanwhile made a new copy of it
        (game.UseTurbo, game.ShowFps) = (turbo, dialog.ShowFps);
        if (game.IsAdded) game.Arguments = dialog.Options;
        else game.UserArguments = dialog.Options;
        SaveLibrary();

        // Off counts at once, also when the game is running.
        FrameRate.OwnSettingChanged(game);
        if (turbo == false && await Task.Run(() => Turbo.IsOnFor(game))) await EndTurboAsync(early: true);
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not Game { IsAdded: true } g || _dialogOpen) return;
        _dialogOpen = true;
        try
        {
            // Cancel is the default button, so Enter can't remove a game by accident.
            RemoveDialogTitle.Text = $"Remove {g.Name}?";
            if (await RemoveDialog.ShowAsync() != ContentDialogResult.Primary) return;
        }
        finally { _dialogOpen = false; }

        _games.Remove(g);
        GameLibrary.DeleteArt(g.CoverPath);
        GameLibrary.DeleteArt(g.HeroPath);
        ArtLibrary.Forget(g); // art found or made for it
        if (ReferenceEquals(g, _heroGame)) _heroGame = null;
        if (ReferenceEquals(g, _selected)) SetSelected(null);
        SaveLibrary();
        RebuildSourceBar();
        ApplyFilter(keepSelection: true);
        ShowToast($"Removed {g.Name}", null, InfoBarSeverity.Informational);
    }

    private void SaveLibrary()
    {
        var snapshot = _games.ToList();
        _ = Task.Run(() => GameLibrary.SaveCache(snapshot));
    }

    /// <summary>Selects a game and scrolls to it, so you see where it landed.</summary>
    private void ShowInGrid(Game game)
    {
        var index = _visible.IndexOf(game);
        if (index < 0) return;
        GamesGrid.SelectedIndex = index;
        SetSelected(game);
        GamesGrid.ScrollIntoView(game);
    }
}
