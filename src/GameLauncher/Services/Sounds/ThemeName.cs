namespace GameLauncher.Services.Sounds;

/// <summary>
/// Tells from what a game's makers called a sound whether it is the game's theme or title music. Names are all
/// there is to go by, so it only says yes to clear ones: the wrong sound on a game is worse than the launcher's own
/// theme.
/// </summary>
internal static class ThemeName
{
    /// <summary>From here on a name is clear enough.</summary>
    public const int Enough = 55;

    private const double Shortest = 30, Longest = 12 * 60;

    /// <summary>Sounds that aren't music, whatever else their name says.</summary>
    private static readonly HashSet<string> NotMusic =
    [
        "amb", "ambi", "ambience", "ambiance", "ambient", "sfx", "fx", "ui", "fs", "foley", "vo", "vox", "voice", "voices", "dialogue",
        "dialog", "dx", "commentary", "sting", "stinger", "stingers", "click", "hover", "button", "wind", "rain", "noise", "test", "temp",
    ];

    /// <summary>Music, but of another moment than the title screen.</summary>
    private static readonly HashSet<string> OtherMoment =
        ["boss", "battle", "combat", "fight", "chase", "credits", "credit", "end", "ending", "outro", "gameover", "death", "victory", "shop", "stem", "layer", "transition"];

    /// <param name="name">The sound's name.</param>
    /// <param name="file">What the bank or bundle it is in is called.</param>
    /// <param name="game">The game's name, in lower case words.</param>
    public static int Score(string name, string file, IReadOnlyCollection<string> game, double seconds, int channels)
    {
        if (seconds is < Shortest or > Longest || channels is < 1 or > 2) return 0;
        var words = Split(name);
        if (words.Count == 0 || words.Any(NotMusic.Contains)) return 0;
        var flat = string.Concat(words.Where(w => !char.IsDigit(w[0])));
        var music = words.Any(w => w is "mus" or "mx" or "music" or "bgm" or "ost" or "song" or "score") || flat.Contains("music", StringComparison.Ordinal);

        var score = 0;
        bool Has(string part) => flat.Contains(part, StringComparison.Ordinal);
        if (Has("maintheme") || Has("titletheme") || Has("menutheme") || Has("themesong")) score = 100;
        else if (Has("mainmenu") || Has("menumusic") || Has("titlemusic") || Has("musicmenu") || Has("musictitle") || Has("titlescreen") || Has("frontend")) score = 90;
        else if (words.Contains("title")) score = 80;
        else if (words.Contains("menu")) score = 75;
        else if (words.Contains("theme")) score = 65;
        else if (music && game.Any(w => w.Length >= 5 && words.Contains(w))) score = 60; // named after the game itself
        // A bank of nothing but menu music says as much as the name does.
        var bank = string.Concat(Split(file));
        if ((bank.Contains("menu", StringComparison.Ordinal) || bank.Contains("title", StringComparison.Ordinal)) && bank.Contains("mus", StringComparison.Ordinal))
            score = score == 0 ? Enough : score + 10;
        if (score == 0) return 0;
        if (words.Contains("loop") || words.Contains("looped") || words.Contains("full")) score += 5;
        if (words.Contains("intro")) score -= 20;
        if (words.Any(OtherMoment.Contains)) score -= 50;
        return score;
    }

    /// <summary>"mx_mainTheme2_LOOP" is mx, main, theme, 2, loop.</summary>
    public static List<string> Split(string text)
    {
        var words = new List<string>();
        var start = 0;
        void Take(int end)
        {
            if (end > start) words.Add(text[start..end].ToLowerInvariant());
        }
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (!char.IsLetterOrDigit(c))
            {
                Take(i);
                start = i + 1;
            }
            else if (i > start)
            {
                var before = text[i - 1];
                var next = i + 1 < text.Length ? text[i + 1] : ' ';
                if (char.IsDigit(c) != char.IsDigit(before)
                    || (char.IsUpper(c) && (char.IsLower(before) || (char.IsUpper(before) && char.IsLower(next)))))
                {
                    Take(i);
                    start = i;
                }
            }
        }
        Take(text.Length);
        return words;
    }
}
