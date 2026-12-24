using GameLauncher.Services;

namespace GameLauncher;

/// <summary>
/// Art for games that came without any (see ArtLibrary), with nothing to set up. What was found or made
/// before is put back as soon as a scan finishes; anything new is looked for in the background afterwards
/// and swaps into the tiles in place, so neither startup nor the scan waits on it. It stays quiet: art
/// simply appears. When Steam can't be reached (Windows just started, the connection is down), games keep what
/// they have and it is tried again a few times by itself.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>How long after a try that Steam didn't fully answer the next one comes. After the last, the next scan tries.</summary>
    private static readonly TimeSpan[] ArtRetries = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(3)];

    // All only touched on the UI thread.
    private bool _fillingArt, _fillArtNext, _askAgainNext;
    private CancellationTokenSource? _artRetryWait;

    /// <param name="askAgain">From Rescan: ask Steam again about games it had no art for, without waiting two weeks.</param>
    private async Task FillArtAsync(bool askAgain = false)
    {
        if (_fillingArt)
        {
            // Not dropped: it runs right after the one going on, or at once if that is waiting to try again.
            _fillArtNext = true;
            _askAgainNext |= askAgain;
            _artRetryWait?.Cancel();
            return;
        }
        _fillingArt = true;
        try
        {
            for (var tries = 0; ;)
            {
                (_fillArtNext, _askAgainNext) = (false, false);
                var answered = await FillArtOnceAsync(askAgain);
                if (!_fillArtNext)
                {
                    if (answered || tries == ArtRetries.Length) return;
                    using var wait = _artRetryWait = new CancellationTokenSource();
                    try { await Task.Delay(ArtRetries[tries++], wait.Token); }
                    catch (OperationCanceledException) { }
                    _artRetryWait = null;
                }
                if (_fillArtNext) tries = 0;
                askAgain = _askAgainNext; // what Steam didn't answer is asked again without it
            }
        }
        finally { _fillingArt = false; }
    }

    /// <summary>One look for everything that is missing. False when Steam didn't answer all of it.</summary>
    private async Task<bool> FillArtOnceAsync(bool askAgain)
    {
        var wanted = ArtLibrary.Missing(_games);
        if (wanted.Count == 0) return true;
        var answered = await Task.Run(async () =>
        {
            int found = 0, made = 0;
            string? failed;
            ArtLibrary.Reload();
            try { (found, failed) = await ArtLibrary.FindAsync(wanted, askAgain, onFound: () => DispatcherQueue.TryEnqueue(ShowNewArt)); }
            catch (Exception e) { failed = $"{e.GetType().Name}: {e.Message}"; }
            // Games Steam doesn't sell: a tile made from the game's own icon.
            try { made = await ArtLibrary.MakeAsync(wanted); } catch (Exception) { }
            App.Note($"art: {wanted.Count} games without their own art, found {found}, made {made}{(failed is null ? "" : $", Steam didn't answer everything ({failed})")}");
            return failed is null;
        });
        ShowNewArt();
        return answered;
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
        ConsoleGamesChanged();
        SaveLibrary();
    }
}
