using GameLauncher.Models;
using GameLauncher.Services;

namespace GameLauncher;

/// <summary>
/// The game you are playing, on the desktop: a small play mark on its cover and "Playing now" on the banner. It is known the
/// way hours played are (Services/Playtime.cs), so nothing more runs for it. And the banner's line itself: when the game was
/// played last, then how long in all, which is read in the background since stores keep that in files.
/// </summary>
public sealed partial class MainWindow
{
    private void SetUpRunning() => Playtime.PlayingChanged += () => DispatcherQueue.TryEnqueue(ShowRunning);

    private void ShowRunning()
    {
        var playing = Playtime.Playing();
        foreach (var game in _games) game.IsRunning = playing.Contains(game.Id);
        if (_heroGame is { } hero && _games.Contains(hero)) ShowHeroMeta(hero);
    }

    /// <summary>Hours played as last read, by game: there at once the next time, and read again behind it.</summary>
    private readonly Dictionary<string, string?> _hoursPlayed = [];

    private void ShowHeroMeta(Game game)
    {
        HeroMeta.Text = Game.PlayedLine(game.IsRunning ? "Playing now" : game.LastPlayedText, _hoursPlayed.GetValueOrDefault(game.Id));
        _ = ReadHoursAsync(game);
    }

    private async Task ReadHoursAsync(Game game)
    {
        var hours = await Task.Run(() => Playtime.Text(Playtime.Of(game)));
        if (_hoursPlayed.TryGetValue(game.Id, out var known) && known == hours) return;
        _hoursPlayed[game.Id] = hours;
        if (ReferenceEquals(game, _heroGame)) HeroMeta.Text = Game.PlayedLine(game.IsRunning ? "Playing now" : game.LastPlayedText, hours);
    }
}
