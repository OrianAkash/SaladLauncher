using System.Globalization;
using System.Text;

namespace GameLauncher.Services;

/// <summary>
/// How quick launch matches what you type to a game, best match first, so a few letters and Enter are enough.
/// Case, accents and punctuation don't count ("spiderman" is Spider-Man), initials work ("rdr2", "gow"), words can
/// come in any order, and a Roman numeral is also its number ("gta5" is Grand Theft Auto V).
/// </summary>
internal static class QuickSearch
{
    /// <summary>The names that match, best first. Equal matches keep the order they came in.</summary>
    public static List<T> Find<T>(IEnumerable<T> items, Func<T, string> name, string query)
    {
        var words = Words(query);
        if (words.Count == 0) return items.ToList();
        return items.Select(item => (Item: item, Rank: Rank(name(item), words)))
                    .Where(x => x.Rank is not null)
                    .OrderBy(x => x.Rank) // stable
                    .Select(x => x.Item).ToList();
    }

    /// <summary>How well a name matches: 0 is best, null is not at all.</summary>
    public static int? Rank(string name, string query) => Rank(name, Words(query));

    private static int? Rank(string name, List<string> query)
    {
        var words = Words(name);
        var rank = RankWords(words, query);
        if (!words.Any(Numerals.ContainsKey)) return rank;
        var numbered = RankWords(words.Select(w => Numerals.GetValueOrDefault(w, w)).ToList(), query);
        return rank is null || numbered < rank ? numbered ?? rank : rank;
    }

    private static int? RankWords(List<string> words, List<string> query)
    {
        if (words.Count == 0 || query.Count == 0) return null;
        var joined = string.Concat(words);
        var typed = string.Concat(query);

        // The name, or one of its words, starts with it. Spaces don't matter: "silenth" and "silent h" are the same.
        if (joined.StartsWith(typed, StringComparison.Ordinal)) return 0;
        for (int i = 1, at = words[0].Length; i < words.Count; at += words[i++].Length)
            if (string.CompareOrdinal(joined, at, typed, 0, typed.Length) == 0) return 1;

        // Initials, with numbers kept whole: Red Dead Redemption 2 is rdr2.
        if (typed.Length >= 2)
        {
            var initials = string.Concat(words.Select(w => char.IsDigit(w[0]) ? w : w[..1]));
            if (initials.StartsWith(typed, StringComparison.Ordinal)) return 2;
            if (initials.Contains(typed, StringComparison.Ordinal)) return 3;
        }

        // Every word typed starts a word of its own in the name, in any order.
        if (query.Count > 1)
        {
            var left = words.ToList();
            if (query.OrderByDescending(q => q.Length).All(q => left.FindIndex(w => w.StartsWith(q, StringComparison.Ordinal)) is >= 0 and var at
                                                                && RemoveAt(left, at))) return 4;
        }

        return joined.Contains(typed, StringComparison.Ordinal) ? 5 : null;
    }

    private static bool RemoveAt(List<string> list, int at)
    {
        list.RemoveAt(at);
        return true;
    }

    /// <summary>Lower case words of letters and digits, without accents. An apostrophe doesn't split a word.</summary>
    private static List<string> Words(string text)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(c)) word.Append(char.ToLowerInvariant(c));
            else if (c is '\'' or '’' or '™' or '®' or '©' || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            else Flush();
        }
        Flush();
        return words;

        void Flush()
        {
            if (word.Length == 0) return;
            words.Add(word.ToString());
            word.Clear();
        }
    }

    /// <summary>A lone "i" is left out: it is usually the word.</summary>
    private static readonly Dictionary<string, string> Numerals = new()
    {
        ["ii"] = "2", ["iii"] = "3", ["iv"] = "4", ["v"] = "5", ["vi"] = "6", ["vii"] = "7", ["viii"] = "8", ["ix"] = "9",
        ["x"] = "10", ["xi"] = "11", ["xii"] = "12", ["xiii"] = "13", ["xiv"] = "14", ["xv"] = "15", ["xvi"] = "16",
    };
}
