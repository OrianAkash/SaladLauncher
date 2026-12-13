using GameLauncher.Services;

namespace GameLauncher;

/// <summary>
/// Art for games that came without any (see ArtLibrary), with nothing to set up. What was found or made
/// before is put back as soon as a scan finishes; anything new is looked for in the background afterwards
/// and swaps into the tiles in place, so neither startup nor the scan waits on it. It stays quiet: art
/// simply appears, and without a connection games keep what they have until the next scan.
/// </summary>
public sealed partial class MainWindow
{
    private bool _fillingArt;

    /// <param name="askAgain">From Rescan: ask Steam again about games it had no art for, without waiting two weeks.</param>
    private async Task FillArtAsync(bool askAgain = false)
    {
        if (_fillingArt) return;
        _fillingArt = true;
        try
        {
            ArtLibrary.Reload();
            var wanted = ArtLibrary.Missing(_games);
            if (wanted.Count == 0) return;
            await Task.Run(async () =>
            {
                int found = 0, made = 0;
                try { found = await ArtLibrary.FindAsync(wanted, askAgain); }
                catch (Exception e) { App.Note($"art: Steam store not reached ({e.GetType().Name}: {e.Message})"); } // tried again after the next scan
                // Games Steam doesn't sell: a tile made from the game's own icon.
                try { made = await ArtLibrary.MakeAsync(wanted, again: false); } catch (Exception) { }
                try { ArtLibrary.Prune(); } catch (Exception) { }
                App.Note($"art: {wanted.Count} games without their own art, found {found}, made {made}");
            });
            ShowNewArt();
        }
        finally { _fillingArt = false; }
    }

    /// <summary>Puts found or made art on the games that need it. Tiles update in place; the banner reloads.</summary>
    private void ShowNewArt()
    {
        var changed = ArtLibrary.Apply(_games);
        if (changed.Count == 0) return;
        if (_heroGame is { } hero && changed.Contains(hero))
        {
            _heroGame = null; // so the banner loads the new art, now or when it next shows
            if (Hero.Visibility == Microsoft.UI.Xaml.Visibility.Visible) ShowHero(hero);
        }
        SaveLibrary();
    }
}
