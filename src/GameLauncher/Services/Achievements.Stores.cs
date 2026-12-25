using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml;
using GameLauncher.Scanners;
using Microsoft.Win32;

namespace GameLauncher.Services;

/// <summary>One small reader per store: which files a game's achievements are in, and how they are laid out. None of this is
/// documented by the stores; each says where it was seen.</summary>
internal static partial class Achievements
{
    private static string? _steamStats, _steamAccount, _ubisoftHome;

    /// <summary>Before a refresh: where Steam is and whose stats to read.</summary>
    private static void LookAround()
    {
        _steamStats = TestStores is null
            ? SteamScanner.FindSteamPath() is { } steam ? Path.Combine(steam, "appcache", "stats") : null
            : Path.Combine(TestStores, "steam");
        _ubisoftHome = TestStores is null ? Folder(Environment.SpecialFolder.CommonApplicationData, "Ubisoft", "Ubisoft Game Launcher") : null;
        _steamAccount = null;
        if (_steamStats is null || !Directory.Exists(_steamStats)) { _steamStats = null; return; }
        // The account signed in to Steam now, else the one that last had something written.
        if (TestStores is null
            && Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam\ActiveProcess", "ActiveUser", null) is int user && user != 0)
            _steamAccount = ((uint)user).ToString(CultureInfo.InvariantCulture);
        else if (Newest(Directory.EnumerateFiles(_steamStats, "UserGameStats_*_*.bin")) is { } last)
            _steamAccount = Path.GetFileName(last).Split('_')[1];
    }

    // ---------- Steam ----------

    /// <summary>appcache\stats: UserGameStatsSchema_[game].bin says what there is, UserGameStats_[account]_[game].bin what is
    /// unlocked. Both are Valve's binary KeyValues.</summary>
    private static string[] SteamFiles(string id, string? folder)
    {
        if (_steamStats is null || _steamAccount is null || !uint.TryParse(id, out _)) return [];
        var (schema, mine) = (Path.Combine(_steamStats, $"UserGameStatsSchema_{id}.bin"), Path.Combine(_steamStats, $"UserGameStats_{_steamAccount}_{id}.bin"));
        return File.Exists(schema) && File.Exists(mine) ? [schema, mine] : [];
    }

    /// <summary>
    /// What there is: [game] { stats { [group] { bits { [bit] { name, display { name { [language] … }, desc { … }, hidden, icon,
    /// icon_gray } } } } } }. What is unlocked: cache { [group] { data: one bit for each, AchievementTimes { [bit]: seconds } } }.
    /// </summary>
    private static List<Achievement> ReadSteam(string id, string[] files)
    {
        var unlocked = new Dictionary<string, (int Bits, Dictionary<string, int> Times)>();
        var mine = new KeyValues(ReadAll(files[1]));
        var found = false;
        while (mine.Next())
        {
            if (!mine.IsMap) continue;
            found = true;
            while (mine.Next()) // in "cache"
            {
                if (!mine.IsMap) continue;
                var (group, bits, times) = (mine.Name, 0, new Dictionary<string, int>());
                while (mine.Next())
                {
                    if (mine.Is("data")) bits = mine.Number;
                    else if (mine.IsMap && mine.Is("AchievementTimes"))
                        while (mine.Next()) { if (mine.IsMap) mine.Skip(); else times[mine.Name] = mine.Number; }
                    else if (mine.IsMap) mine.Skip();
                }
                unlocked[group] = (bits, times);
            }
        }

        if (!found) throw new InvalidDataException("empty"); // not known, which isn't the same as nothing unlocked

        var list = new List<Achievement>();
        var all = new KeyValues(ReadAll(files[0]));
        var language = SteamLanguage();
        while (all.Next())
        {
            if (!all.IsMap) continue;
            while (all.Next()) // in the game
            {
                if (!all.IsMap) continue;
                if (!all.Is("stats")) { all.Skip(); continue; }
                while (all.Next())
                {
                    if (!all.IsMap) continue;
                    var group = unlocked.GetValueOrDefault(all.Name);
                    while (all.Next())
                    {
                        if (!all.IsMap) continue;
                        if (!all.Is("bits")) { all.Skip(); continue; }
                        while (all.Next())
                            if (all.IsMap) list.Add(One(ref all, all.Name, group.Bits, group.Times));
                    }
                }
            }
        }
        return list;

        Achievement One(ref KeyValues at, string bit, int bits, Dictionary<string, int>? times)
        {
            string key = "", name = "", description = "", icon = "", grey = "";
            var hidden = false;
            while (at.Next())
            {
                if (at.IsMap && at.Is("display"))
                    while (at.Next())
                    {
                        if (at.Is("name")) name = Words(ref at);
                        else if (at.Is("desc")) description = Words(ref at);
                        else if (at.IsMap) at.Skip();
                        else if (at.Is("hidden")) hidden = at.Text == "1" || at.Number == 1;
                        else if (at.Is("icon")) icon = at.Text;
                        else if (at.Is("icon_gray")) grey = at.Text;
                    }
                else if (at.IsMap) at.Skip();
                else if (at.Is("name")) key = at.Text;
            }
            var got = int.TryParse(bit, out var b) && b is >= 0 and < 32 && (bits >> b & 1) != 0;
            var when = got && times is not null && times.TryGetValue(bit, out var seconds) ? FromSeconds(seconds) : null;
            return new Achievement
            {
                Key = key, Name = name.Length > 0 ? name : key, Description = description, Unlocked = got, When = when, Hidden = hidden,
                Icon = Picture(icon), LockedIcon = Picture(grey),
            };
        }

        // Words in every language the game has, or just words.
        string Words(ref KeyValues at)
        {
            if (!at.IsMap) return at.Text;
            string own = "", english = "", any = "";
            while (at.Next())
            {
                if (at.IsMap) { at.Skip(); continue; }
                if (at.Is(language)) own = at.Text;
                else if (at.Is("english")) english = at.Text;
                else if (any.Length == 0 && !at.Is("token")) any = at.Text;
            }
            return own.Trim() is { Length: > 0 } o ? o : english.Trim() is { Length: > 0 } e ? e : any.Trim();
        }

        string? Picture(string file) =>
            file.Length > 0 && file.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')
                ? $"https://cdn.cloudflare.steamstatic.com/steamcommunity/public/images/apps/{id}/{file}" : null;
    }

    /// <summary>Windows' language the way Steam names it.</summary>
    private static string SteamLanguage()
    {
        var culture = CultureInfo.CurrentUICulture;
        return culture.Name switch
        {
            "pt-BR" => "brazilian",
            "es-ES" => "spanish",
            { } n when n.StartsWith("zh", StringComparison.Ordinal) =>
                n.Contains("Hant", StringComparison.Ordinal) || n.EndsWith("TW", StringComparison.Ordinal) || n.EndsWith("HK", StringComparison.Ordinal)
                || n.EndsWith("MO", StringComparison.Ordinal) ? "tchinese" : "schinese",
            _ => culture.TwoLetterISOLanguageName switch
            {
                "ar" => "arabic", "bg" => "bulgarian", "cs" => "czech", "da" => "danish", "de" => "german", "el" => "greek", "es" => "latam",
                "fi" => "finnish", "fr" => "french", "hu" => "hungarian", "id" => "indonesian", "it" => "italian", "ja" => "japanese",
                "ko" => "koreana", "nb" or "nn" or "no" => "norwegian", "nl" => "dutch", "pl" => "polish", "pt" => "portuguese",
                "ro" => "romanian", "ru" => "russian", "sv" => "swedish", "th" => "thai", "tr" => "turkish", "uk" => "ukrainian",
                "vi" => "vietnamese", _ => "english",
            },
        };
    }

    // ---------- Ubisoft Connect ----------

    /// <summary>
    /// Its own copy of a game's list, a zip in cache\achievements ([game]_[something]), and a small file of what is unlocked,
    /// %LOCALAPPDATA%\Ubisoft Game Launcher\spool\[account]\[game].spool. With two accounts here, the one that wrote last.
    /// </summary>
    private static string[] UbisoftFiles(string id, string? folder)
    {
        if (!uint.TryParse(id, out _)) return [];
        var lists = TestStores is null ? Path.Combine(_ubisoftHome!, "cache", "achievements") : Path.Combine(TestStores, "ubisoft", "achievements");
        var spools = TestStores is null ? Folder(Environment.SpecialFolder.LocalApplicationData, "Ubisoft Game Launcher", "spool") : Path.Combine(TestStores, "ubisoft", "spool");
        if (!Directory.Exists(lists) || !Directory.Exists(spools)) return [];
        return Newest(Directory.EnumerateFiles(lists, id + "_*")) is { } list
            && Newest(Directory.EnumerateDirectories(spools).Select(d => Path.Combine(d, id + ".spool")).Where(File.Exists)) is { } mine ? [list, mine] : [];
    }

    /// <summary>The zip has [language]_loc.txt (number, name and description on a line, tabs between) and [number].png. The
    /// spool is protobuf: an entry for each unlock, with its number and the time.</summary>
    private static List<Achievement> ReadUbisoft(string id, string[] files)
    {
        var unlocked = new Dictionary<ulong, DateTime?>();
        var spool = new Protobuf(ReadAll(files[1]));
        while (spool.Next())
        {
            // { 1: { 1: its number }, 2: seconds }
            ulong number = 0, seconds = 0;
            var unlock = new Protobuf(spool.Bytes);
            while (unlock.Next())
            {
                if (unlock.Field == 2) seconds = unlock.Number;
                if (unlock.Field != 1) continue;
                var which = new Protobuf(unlock.Bytes);
                while (which.Next()) if (which.Field == 1) number = which.Number;
            }
            if (number != 0) unlocked[number] = FromSeconds((long)seconds);
        }
        if (unlocked.Count == 0) throw new InvalidDataException("empty"); // not known, which isn't the same as nothing unlocked

        using var zip = new ZipArchive(new MemoryStream(ReadAll(files[0])), ZipArchiveMode.Read);
        var texts = zip.Entries.Where(e => e.FullName.EndsWith("_loc.txt", StringComparison.OrdinalIgnoreCase)).ToList();
        ZipArchiveEntry? In(string start) => texts.Find(e => e.FullName.StartsWith(start, StringComparison.OrdinalIgnoreCase));
        var culture = CultureInfo.CurrentUICulture;
        var words = In(culture.Name + "_") ?? In(culture.TwoLetterISOLanguageName + "-") ?? In("en-US") ?? In("en") ?? texts.FirstOrDefault();
        if (words is null) return [];
        var list = new List<Achievement>();
        using var reader = new StreamReader(words.Open(), Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            var parts = line.Split('\t');
            if (parts.Length < 2 || !ulong.TryParse(parts[0], out var number)) continue;
            var got = unlocked.TryGetValue(number, out var when);
            list.Add(new Achievement
            {
                Key = parts[0], Name = parts[1].Trim(), Description = parts.Length > 2 ? parts[2].Trim() : "", Unlocked = got, When = when,
                Icon = zip.GetEntry(number + ".png") is null ? null : $"{files[0]}|{number}.png",
            });
        }
        return list;
    }

    // ---------- GOG Galaxy ----------

    /// <summary>Galaxy keeps a small database for each game and account: Applications\[client]\Gameplay\[account]\gameplay.db.
    /// Which client a game is stands in goggame-[game].info in its folder.</summary>
    private static string[] GogFiles(string id, string? folder)
    {
        if (folder is null || !ulong.TryParse(id, out _)) return [];
        var info = Path.Combine(folder, $"goggame-{id}.info");
        if (!File.Exists(info)) return [];
        using var doc = JsonDocument.Parse(ReadAll(info));
        if (Text(doc.RootElement, "clientId") is not { } client || !ulong.TryParse(client, out _)) return [];
        var games = TestStores is null ? Folder(Environment.SpecialFolder.LocalApplicationData, "GOG.com", "Galaxy", "Applications") : Path.Combine(TestStores, "gog");
        var plays = Path.Combine(games, client, "Gameplay");
        if (!Directory.Exists(plays)) return [];
        return Newest(Directory.EnumerateDirectories(plays).Select(d => Path.Combine(d, "gameplay.db")).Where(File.Exists)) is { } db ? [db] : [];
    }

    private static List<Achievement> ReadGog(string id, string[] files) =>
        [.. Sqlite.Query(files[0], "SELECT key, name, description, visible_while_locked, unlock_time, image_url_unlocked, image_url_locked, rarity FROM achievement ORDER BY id")
            .Where(r => !string.IsNullOrWhiteSpace(r[1]))
            .Select(r => new Achievement
            {
                Key = r[0] ?? "", Name = r[1]!.Trim(), Description = r[2]?.Trim() ?? "", Hidden = r[3] == "0", Unlocked = !string.IsNullOrEmpty(r[4]),
                When = FromText(r[4]), Icon = r[5]?.Replace("_gac_60", ""), LockedIcon = r[6]?.Replace("_gac_60", ""), // as large as they come
                Rate = double.TryParse(r[7], NumberStyles.Float, CultureInfo.InvariantCulture, out var rate) && rate > 0 ? rate : null,
            })];

    // ---------- EA app ----------

    private static string _eaStamp = "";
    private static Dictionary<string, EaList> _eaLists = [];

    /// <summary>Its log, and the one before it. Once those are gone, what was kept of them here.</summary>
    private static string[] EaFiles(string id, string? folder)
    {
        var logs = TestStores is null ? Folder(Environment.SpecialFolder.LocalApplicationData, "Electronic Arts", "EA Desktop", "Logs") : Path.Combine(TestStores, "ea");
        string[] files = [.. new[] { "EADesktopVerbose.bak", "EADesktopVerbose.log" }.Select(f => Path.Combine(logs, f)).Where(File.Exists)];
        return files.Length > 0 ? files : EaKept(id) is { } kept && File.Exists(kept) ? [kept] : [];
    }

    private static string? EaKept(string id) =>
        id.Split(',').FirstOrDefault(c => c.Length > 0 && c.All(char.IsAsciiLetterOrDigit)) is { } first ? Path.Combine(Dir, $"ea-{first}.json") : null;

    private static List<Achievement> ReadEa(string id, string[] files)
    {
        var kept = EaKept(id);
        EaList? list = null;
        if (kept is not null && File.Exists(kept))
            try { list = JsonSerializer.Deserialize(ReadAll(kept), AchievementJsonContext.Default.EaList); }
            catch (JsonException) { }
        if (files[0] != kept)
        {
            var stamp = string.Join('|', files.Select(Stamp));
            if (stamp != _eaStamp) (_eaLists, _eaStamp) = (ReadEaLogs(files), stamp); // once for all of EA's games
            var ids = id.Split(',');
            // A list is named after the game's content: 180915_16426301_50844 is content 16426301.
            foreach (var (name, found) in _eaLists)
                if (name.Split('_') is [_, var content, ..] && ids.Contains(content) && (list is null || found.At > list.At))
                {
                    list = found;
                    if (kept is null) continue;
                    Directory.CreateDirectory(Dir);
                    using var file = File.Create(kept);
                    JsonSerializer.Serialize(file, found, AchievementJsonContext.Default.EaList);
                }
        }
        return list is null ? [] : [.. list.Items.Select(i => new Achievement
        {
            Key = i.Id, Name = i.Name, Description = i.Description, Unlocked = i.Unlocked, When = i.When,
            Icon = i.Picture.Length > 0 ? $"https://achievements.gameservices.ea.com/achievements/icons/{Uri.EscapeDataString(i.Picture)}-208.png" : null,
        })];
    }

    /// <summary>
    /// Goes through the logs line by line, looking only at two kinds of line: the full list EA hands to a game that asks
    /// (AchievementSets, as XML), and an achievement that was just earned (the web address it was reported to, followed by
    /// the notification that it is done). Everything else in there is passed over.
    /// </summary>
    private static Dictionary<string, EaList> ReadEaLogs(string[] files)
    {
        var lists = new Dictionary<string, EaList>();
        (string List, string Id, DateTime At)? earned = null;
        foreach (var file in files)
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
            var buffer = new byte[1 << 20];
            var filled = 0;
            while (true)
            {
                var read = stream.Read(buffer, filled, buffer.Length - filled);
                filled += read;
                var data = buffer.AsSpan(0, filled);
                var end = data.LastIndexOf((byte)'\n') + 1; // a last line that isn't complete waits for the rest
                var lines = data[..end];
                while (!lines.IsEmpty)
                {
                    var length = lines.IndexOf((byte)'\n');
                    var line = lines[..length];
                    lines = lines[(length + 1)..];
                    if (line.IndexOf("<AchievementSets>"u8) is >= 0 and var at) TakeLists(line, at);
                    else if (line.IndexOf("/achievements/personas/"u8) >= 0 && line.IndexOf("status[200/"u8) >= 0) earned = Earned(line);
                    else if (earned is { } e && line.IndexOf("added message [AchievementCompleted]"u8) >= 0)
                    {
                        if (lists.TryGetValue(e.List, out var list) && list.Items.Find(i => i.Id == e.Id) is { Unlocked: false } item)
                            (item.Unlocked, item.When, list.At) = (true, e.At.ToLocalTime(), e.At);
                        earned = null;
                    }
                }
                if (read == 0) break;
                if (end == 0 && filled == buffer.Length) { filled = 0; continue; } // a line of over a megabyte is nothing of ours
                data[end..].CopyTo(buffer);
                filled -= end;
            }
        }
        return lists;

        void TakeLists(ReadOnlySpan<byte> line, int from)
        {
            var to = line.IndexOf("</AchievementSets>"u8);
            if (to < from) return;
            try
            {
                using var xml = XmlReader.Create(new StringReader(Encoding.UTF8.GetString(line[from..(to + "</AchievementSets>".Length)])),
                    new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, CheckCharacters = false });
                EaList? list = null;
                while (xml.Read())
                {
                    if (xml.NodeType != XmlNodeType.Element) continue;
                    if (xml.LocalName == "AchievementSet" && xml.GetAttribute("Name") is { Length: > 0 } name) lists[name] = list = new EaList { At = TimeOf(line) };
                    else if (xml.LocalName == "Achievement" && list is not null && xml.GetAttribute("Name") is { Length: > 0 } title)
                    {
                        int.TryParse(xml.GetAttribute("Count"), out var count);
                        var how = xml.GetAttribute("HowTo")?.Trim();
                        list.Items.Add(new EaItem
                        {
                            Id = xml.GetAttribute("Id") ?? "", Name = title.Trim(), Picture = xml.GetAttribute("ImageId") ?? "",
                            Description = how is { Length: > 0 } ? how : xml.GetAttribute("Description")?.Trim() ?? "",
                            // A locked one has a date too (now), so only the count tells.
                            Unlocked = count > 0, When = count > 0 ? FromText(xml.GetAttribute("GrantDate")) : null,
                        });
                    }
                }
            }
            catch (XmlException) { } // this one is damaged; there is an older one, or will be another
        }

        // …/achievements/personas/[account]/[list]/[id]/progress?…
        static (string, string, DateTime)? Earned(ReadOnlySpan<byte> line)
        {
            var parts = Encoding.UTF8.GetString(line[line.IndexOf("/achievements/personas/"u8)..]).Split('/', 7);
            return parts.Length == 7 && parts[6].StartsWith("progress", StringComparison.Ordinal) ? (parts[4], parts[5], TimeOf(line)) : null;
        }

        // "  2787\t[2026-12-24T08:44:40.825Z]\tPID: …"
        static DateTime TimeOf(ReadOnlySpan<byte> line)
        {
            var open = line.IndexOf((byte)'[') + 1;
            var close = line.IndexOf((byte)']');
            return close > open && close - open < 40 && DateTime.TryParse(Encoding.UTF8.GetString(line[open..close]), CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at) ? at : DateTime.UnixEpoch;
        }
    }

    // ---------- Xbox app ----------

    /// <summary>The Xbox app keeps what it last showed in a database, AsyncCache.db. Which number a game has there stands in the
    /// MicrosoftGame.config in its folder.</summary>
    private static string[] XboxFiles(string id, string? folder)
    {
        if (folder is null) return [];
        var config = Path.Combine(folder, "MicrosoftGame.config");
        var db = TestStores is null
            ? Folder(Environment.SpecialFolder.LocalApplicationData, "Packages", "Microsoft.GamingApp_8wekyb3d8bbwe", "LocalState", "AsyncCache.db")
            : Path.Combine(TestStores, "xbox", "AsyncCache.db");
        return File.Exists(config) && File.Exists(db) ? [config, db] : [];
    }

    private static List<Achievement> ReadXbox(string id, string[] files)
    {
        uint title = 0;
        using (var xml = XmlReader.Create(new MemoryStream(ReadAll(files[0])), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
            while (title == 0 && xml.Read())
                if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "TitleId")
                    uint.TryParse(xml.ReadElementContentAsString().Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out title);
        if (title == 0) return [];

        // One entry for each account that looked at the game here: the one with the latest unlock.
        var best = new List<Achievement>();
        foreach (var row in Sqlite.Query(files[1], $"SELECT value FROM AsyncCache WHERE scope = 'achievements' AND key LIKE 'achievements~_%~_{title}' ESCAPE '~'"))
        {
            using var doc = JsonDocument.Parse(row[0] ?? "null");
            var items = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement
                : Part(doc.RootElement, "data") is { ValueKind: JsonValueKind.Array } data ? data : default;
            if (items.ValueKind != JsonValueKind.Array) continue;
            var list = new List<Achievement>();
            foreach (var item in items.EnumerateArray())
            {
                if (Text(item, "name") is not { Length: > 0 } name) continue;
                var got = Yes(item, "isUnlocked");
                var words = Part(item, "description") is { } d ? Text(d, got ? "unlocked" : "locked") ?? Text(d, "locked") : null;
                list.Add(new Achievement
                {
                    Key = Text(item, "id") ?? name, Name = name.Trim(), Description = words?.Trim() ?? "", Unlocked = got,
                    When = got ? FromText(Text(item, "timeUnlocked")) : null, Hidden = Yes(item, "isSecret"),
                    Icon = Text(item, "imageUrl"), Rate = Part(item, "rarity") is { } r && Number(r, "currentPercentage") is > 0 and var rate ? rate : null,
                });
            }
            if (best.Count == 0 || list.Max(a => a.When) > (best.Max(a => a.When) ?? DateTime.MinValue)) best = list;
        }
        return best;
    }

    // ---------- Times ----------

    /// <summary>Seconds since 1970, in local time. Null for 0 and for nonsense.</summary>
    private static DateTime? FromSeconds(long seconds) =>
        seconds is > 0 and < 32_000_000_000 ? DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime : null;

    /// <summary>A written time (in UTC when it doesn't say), in local time.</summary>
    private static DateTime? FromText(string? text) =>
        DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t) && t.Year > 1990
            ? t.ToLocalTime() : null;
}

/// <summary>
/// Valve's binary KeyValues, one entry after another without copying it (a big game's list is several megabytes, nearly all of
/// it words in other languages). <see cref="Next"/> goes to the next entry of the map it is in; after a map, that is the first
/// one inside it. False at the end of the map. Steam writes these files while they are read, so one that ends too early or
/// isn't one at all is an exception, never an endless loop or a deep one.
/// </summary>
internal ref struct KeyValues(ReadOnlySpan<byte> data)
{
    private readonly ReadOnlySpan<byte> _data = data;
    private int _at, _depth;
    private byte _type;
    private ReadOnlySpan<byte> _name, _text;

    public readonly bool IsMap => _type == 0x00;
    public readonly string Name => Encoding.UTF8.GetString(_name);
    /// <summary>Words, or nothing if this isn't words.</summary>
    public readonly string Text => Encoding.UTF8.GetString(_text);
    public int Number { get; private set; }

    public readonly bool Is(string name)
    {
        if (_name.Length != name.Length) return false;
        for (var i = 0; i < name.Length; i++)
            if ((_name[i] | 0x20) != (name[i] | 0x20)) return false;
        return true;
    }

    public bool Next()
    {
        if (_at >= _data.Length)
        {
            if (_depth > 0) throw new InvalidDataException("cut off");
            return false;
        }
        _type = _data[_at++];
        _name = _text = default;
        Number = 0;
        if (_type == 0x08) // the end of this map
        {
            if (_depth > 0) _depth--;
            else _at = _data.Length; // of the outermost one
            return false;
        }
        _name = Word();
        switch (_type)
        {
            case 0x00: _depth++; break;
            case 0x01: _text = Word(); break;
            case 0x02: Number = BitConverter.ToInt32(Take(4)); break;
            case 0x03 or 0x04 or 0x06: Take(4); break;
            case 0x07 or 0x0A: Take(8); break;
            default: throw new InvalidDataException($"not KeyValues at {_at}");
        }
        return true;
    }

    /// <summary>Past the map just come to, with everything in it.</summary>
    public void Skip()
    {
        var outside = _depth - 1;
        while (_depth > outside) Next();
    }

    private ReadOnlySpan<byte> Word()
    {
        var length = _data[_at..].IndexOf((byte)0);
        if (length < 0) throw new InvalidDataException("cut off");
        var word = _data.Slice(_at, length);
        _at += length + 1;
        return word;
    }

    private ReadOnlySpan<byte> Take(int count)
    {
        if (_at + count > _data.Length) throw new InvalidDataException("cut off");
        _at += count;
        return _data.Slice(_at - count, count);
    }
}

/// <summary>The little of protobuf that Ubisoft's files need: numbers, and entries inside entries.</summary>
internal ref struct Protobuf(ReadOnlySpan<byte> data)
{
    private readonly ReadOnlySpan<byte> _data = data;
    private int _at;

    public int Field { get; private set; }
    public ulong Number { get; private set; }
    public ReadOnlySpan<byte> Bytes { get; private set; }

    public bool Next()
    {
        if (_at >= _data.Length) return false;
        var tag = Varint();
        Field = (int)(tag >> 3);
        Number = 0;
        Bytes = default;
        switch (tag & 7)
        {
            case 0: Number = Varint(); break;
            case 1: Skip(8); break;
            case 2:
                var length = Varint();
                if (length > (ulong)(_data.Length - _at)) throw new InvalidDataException("cut off");
                Bytes = _data.Slice(_at, (int)length);
                _at += (int)length;
                break;
            case 5: Skip(4); break;
            default: throw new InvalidDataException($"not protobuf at {_at}");
        }
        return true;
    }

    private void Skip(int count)
    {
        if (count > _data.Length - _at) throw new InvalidDataException("cut off");
        _at += count;
    }

    private ulong Varint()
    {
        ulong value = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            if (_at >= _data.Length) throw new InvalidDataException("cut off");
            var b = _data[_at++];
            value |= (ulong)(b & 0x7F) << shift;
            if (b < 0x80) return value;
        }
        throw new InvalidDataException("not protobuf");
    }
}
