using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameLauncher.Models;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;

namespace GameLauncher.Services;

/// <summary>
/// Art for games that came without any, with nothing for the user to set up. Two sources, best first:
/// 1. The Steam store, which is public: the game is found by its Steam app id, or by a name that really
///    matches, and its library cover, banner and logo come from Steam's image servers. This works for
///    games bought elsewhere too, as long as the game is also sold on Steam.
/// 2. Made here: the game's own program icon on a soft blur of its colors, so a game with nothing still gets
///    a tile that looks intended.
/// Art a launcher or the user provides always wins; this only fills what is missing. Everything runs in the
/// background after a scan and is kept on disk (art.json and the art folder), so startup never waits on it.
/// </summary>
public static partial class ArtLibrary
{
    private static readonly string DataDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameLauncher");
    private static readonly string ArtDir = Path.Combine(DataDir, "art");
    private static readonly string FoundDir = Path.Combine(ArtDir, "store");
    private static readonly string MadeDir = Path.Combine(ArtDir, "made");
    private static readonly string ScenesDir = Path.Combine(ArtDir, "scenes");
    private static readonly string RecordsFile = Path.Combine(DataDir, "art.json");

    private static readonly Lock Gate = new();
    private static Dictionary<string, ArtRecord>? _records;
    /// <summary>art.json is there but couldn't be read (another program has it open): nothing is saved over it.</summary>
    private static bool _recordsUnread;
    /// <summary>The records came from art.json as it is, so files they don't name are really left over.</summary>
    private static bool _recordsTrusted;

    // ---------- Filling games from what was found or made ----------

    /// <summary>What the art sources need to know about one game, copied on the UI thread.</summary>
    public sealed record Wanted(string Id, string Name, string? LaunchTarget, string? InstallDir,
                                bool HasCover, bool HasHero, bool HasLogo);

    /// <summary>Games missing a cover, banner or logo of their own (art from here doesn't count).</summary>
    public static List<Wanted> Missing(IEnumerable<Game> games) =>
        games.Select(g => new Wanted(g.Id, g.Name, g.LaunchTarget, g.InstallDir,
                                     Own(g.CoverPath), Own(g.HeroPath), Own(g.LogoPath)))
             .Where(w => !w.HasCover || !w.HasHero || !w.HasLogo)
             .ToList();

    private static bool Own(string? path) => path is not null && !IsOurs(path);

    private static bool IsOurs(string path) =>
        path.StartsWith(FoundDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(MadeDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(ScenesDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Puts found or made art on games that have none of their own: found first, then made.
    /// Run on the UI thread (it changes bound games). Returns the games that changed.
    /// </summary>
    public static List<Game> Apply(IEnumerable<Game> games)
    {
        var changed = new List<Game>();
        lock (Gate)
        {
            ForgetRecords(); // read again: another launcher window may have found art since
            var records = Records();
            foreach (var game in games)
            {
                if (!records.TryGetValue(game.Id, out var r)) continue;
                var cover = Pick(game.CoverPath, r.Cover, r.MadeCover);
                var hero = Pick(game.HeroPath, r.Hero, r.MadeHero);
                var logo = Pick(game.LogoPath, r.Logo, null);
                if (cover == game.CoverPath && hero == game.HeroPath && logo == game.LogoPath) continue;
                (game.CoverPath, game.HeroPath, game.LogoPath) = (cover, hero, logo);
                game.ArtChanged();
                changed.Add(game);
            }
        }
        return changed;
    }

    private static string? Pick(string? current, string? found, string? made)
    {
        if (current is not null && !IsOurs(current)) return current; // the game's own art
        if (found is not null && File.Exists(found)) return found;
        if (made is not null && File.Exists(made)) return made;
        return current is not null && File.Exists(current) ? current : null;
    }

    // ---------- The Steam store ----------

    private const string Store = "https://store.steampowered.com/api/storesearch/?l=english&cc=US&term=";
    private const string Items = "https://api.steampowered.com/IStoreBrowseService/GetItems/v1?input_json=";
    private const string Images = "https://shared.cloudflare.steamstatic.com/store_item_assets/";

    /// <summary>A game Steam doesn't sell is asked about again after this long, in case it comes to Steam.</summary>
    private static readonly TimeSpan AskAgainAfter = TimeSpan.FromDays(14);

    private static readonly HttpClient Http = MakeClient();

    private static HttpClient MakeClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("GameLauncher/1.0");
        return http;
    }

    /// <summary>
    /// Finds each game on the Steam store and downloads what it is missing. A game Steam doesn't sell is
    /// asked about again only after two weeks, unless <paramref name="askAgain"/> (Rescan). Only a clear answer
    /// from Steam counts as asked: errors and an unreachable store leave the game to try again next time.
    /// Returns how many games got art. Throws HttpRequestException or TaskCanceledException when Steam can't
    /// be reached (what was saved so far stays).
    /// </summary>
    public static async Task<int> FindAsync(IReadOnlyList<Wanted> games, bool askAgain = false)
    {
        // 1. Which Steam game each one is.
        var apps = new List<(Wanted Game, ArtRecord Record, uint AppId)>();
        foreach (var game in games)
        {
            ArtRecord record;
            lock (Gate) record = Record(game.Id);
            var needs = (!game.HasCover && !Exists(record.Cover)) || (!game.HasHero && !Exists(record.Hero))
                        || (!game.HasLogo && !Exists(record.Logo));
            if (!needs || (!askAgain && record.AskedOn > DateTime.UtcNow - AskAgainAfter)) continue;

            var appId = record.SteamAppId ?? SteamAppId(game.Id) ?? await SearchAsync(game.Name).ConfigureAwait(false);
            if (appId is { } id) apps.Add((game, record, id));
            else lock (Gate) { Record(game.Id).AskedOn = DateTime.UtcNow; SaveRecords(); }
        }
        if (apps.Count == 0) return 0;

        // 2. Where their pictures are, for all of them in one request.
        var assets = await AssetsAsync(apps.Select(a => a.AppId).Distinct()).ConfigureAwait(false);
        if (assets is null) return 0; // no clear answer: nothing is marked, so it is all asked again next time

        // 3. The pictures each one is missing.
        var got = 0;
        foreach (var (game, record, appId) in apps)
        {
            string? cover = null, hero = null, logo = null;
            if (assets.TryGetValue(appId, out var a))
            {
                if (!game.HasCover && !Exists(record.Cover))
                    cover = await DownloadAsync(game.Id, "cover", a.Url("library_capsule_2x") ?? a.Url("library_capsule")).ConfigureAwait(false);
                if (!game.HasHero && !Exists(record.Hero))
                    hero = await DownloadAsync(game.Id, "banner", a.Url("library_hero")).ConfigureAwait(false);
                // The title logo isn't in the store's list; older games keep it under a fixed name.
                if (!game.HasLogo && !Exists(record.Logo))
                    logo = await DownloadAsync(game.Id, "logo", $"{Images}steam/apps/{appId}/logo.png").ConfigureAwait(false);
            }
            lock (Gate)
            {
                // Fetched again: the records may have been read afresh while this downloaded.
                var r = Record(game.Id);
                r.SteamAppId = appId;
                r.AskedOn = DateTime.UtcNow;
                r.Cover = cover ?? r.Cover;
                r.Hero = hero ?? r.Hero;
                r.Logo = logo ?? r.Logo;
                SaveRecords();
            }
            if (cover is not null || hero is not null || logo is not null) got++;
        }
        return got;
    }

    private static bool Exists(string? path) => path is not null && File.Exists(path);

    // ---------- Suggestions while typing a name (Add game) ----------

    private const string Suggest =
        "https://store.steampowered.com/search/suggest?f=games&cc=US&realm=1&l=english&use_store_query=1&use_search_spellcheck=1&term=";

    /// <summary>
    /// Steam games whose names are close to what was typed, best first: the store's own search box, which
    /// forgives typos ("sons of the forrest" finds Sons Of The Forest). Its answer is a bit of HTML, so if that
    /// ever changes, the plain store search (exact words only) answers instead. Empty when Steam can't be
    /// reached: suggestions are a help, never in the way.
    /// </summary>
    public static async Task<List<SteamMatch>> SuggestAsync(string typed, CancellationToken cancel)
    {
        var found = new List<SteamMatch>();
        try
        {
            var html = await Http.GetStringAsync(Suggest + Uri.EscapeDataString(typed), cancel).ConfigureAwait(false);
            foreach (System.Text.RegularExpressions.Match m in SuggestRow().Matches(html))
            {
                if (!uint.TryParse(m.Groups["id"].Value, out var id) || found.Any(f => f.AppId == id)) continue;
                found.Add(new SteamMatch(id, WebUtility.HtmlDecode(m.Groups["name"].Value).Trim(), SteamImage(m.Groups["img"].Value)));
                if (found.Count == 6) break;
            }
            if (found.Count > 0) return found;

            if (await GetJsonAsync(Store + Uri.EscapeDataString(typed)).ConfigureAwait(false) is { } answer
                && answer.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                foreach (var item in items.EnumerateArray().Take(6))
                    if (Num(item, "id") is { } id && Str(item, "name") is { } name)
                        found.Add(new SteamMatch(id, name, SteamImage(Str(item, "tiny_image"))));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OperationCanceledException) { }
        return found;
    }

    /// <summary>A picture link only if it is on Steam's image servers.</summary>
    private static string? SteamImage(string? url) =>
        url is not null && Uri.TryCreate(WebUtility.HtmlDecode(url), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.EndsWith(".steamstatic.com", StringComparison.OrdinalIgnoreCase) ? uri.AbsoluteUri : null;

    /// <summary>One game in the store's suggestions: its app id, name and small picture.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(
        """<a[^>]*\bdata-ds-appid="(?<id>\d+)"[^>]*>.*?<div class="match_name[^"]*">(?<name>.*?)</div>(?:(?:(?!</a>).)*?<img src="(?<img>[^"]+)")?""",
        System.Text.RegularExpressions.RegexOptions.Singleline)]
    private static partial System.Text.RegularExpressions.Regex SuggestRow();

    /// <summary>
    /// The Steam game you picked for it (a suggestion in Add game or Edit): from now on its pictures come from
    /// that game by id, whatever the name says. Pictures found for another game are dropped.
    /// </summary>
    public static void Link(Game game, uint appId)
    {
        lock (Gate)
        {
            var r = Record(game.Id);
            if (r.SteamAppId == appId) return;
            foreach (var path in new[] { r.Cover, r.Hero, r.Logo }.Concat(r.Scenes ?? []))
                if (path is not null && IsOurs(path))
                    try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            if (game.CoverPath == r.Cover) game.CoverPath = null;
            if (game.HeroPath == r.Hero) game.HeroPath = null;
            if (game.LogoPath == r.Logo) game.LogoPath = null;
            (r.Cover, r.Hero, r.Logo) = (null, null, null);
            (r.Scenes, r.ScenesOn, r.SceneBars) = (null, null, null);
            r.SteamAppId = appId;
            r.AskedOn = null;
            SaveRecords();
        }
    }

    /// <summary>Steam games carry their app id: "steam:440".</summary>
    private static uint? SteamAppId(string gameId) =>
        gameId.StartsWith("steam:", StringComparison.Ordinal) && uint.TryParse(gameId.AsSpan(6), out var id) ? id : null;

    /// <summary>
    /// The Steam game with the same name, ignoring case, punctuation and marks like ™ ("Onimusha - Way of the
    /// Sword" is "Onimusha: Way of the Sword"). Failing that, the same name plus an edition word ("Death
    /// Stranding Director's Cut"). Anything looser (a sequel, a soundtrack, a demo) risks the wrong game's
    /// cover, so it gets none. Steam lists the best match first.
    /// </summary>
    private static async Task<uint?> SearchAsync(string name)
    {
        // Words only: Steam reads "Onimusha - Way of the Sword" as "Onimusha, without Way", which finds nothing.
        var words = string.Join(' ', new string(name.Where(c => c != '\'' && c != '’')
                                                     .Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray())
                                         .Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (words.Length == 0) return null;
        if (await GetJsonAsync(Store + Uri.EscapeDataString(words)).ConfigureAwait(false) is not { } found
            || !found.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            return null;
        var ours = Plain(name);
        var candidates = new List<(uint Id, string Name)>();
        foreach (var item in items.EnumerateArray().Take(10))
            if (Num(item, "id") is { } id && Str(item, "name") is { } title) candidates.Add((id, Plain(title)));
        foreach (var c in candidates) if (c.Name == ours) return c.Id;
        foreach (var c in candidates)
            if (c.Name.Length >= 4 && ours.StartsWith(c.Name, StringComparison.Ordinal) && EditionWords.Contains(ours[c.Name.Length..]))
                return c.Id;
        return null;
    }

    private static readonly HashSet<string> EditionWords =
    [
        "remastered", "remake", "pc", "goty", "gameoftheyearedition", "definitiveedition", "completeedition",
        "deluxeedition", "enhancededition", "directorscut", "anniversaryedition", "standardedition",
    ];

    /// <summary>Letters and digits only, lower case: "Plants vs. Zombies™: Replanted" is "plantsvszombiesreplanted".</summary>
    private static string Plain(string name) =>
        string.Concat(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant));

    /// <summary>Where a game's store pictures are: file names under its asset folder.</summary>
    private sealed class Assets(string format, Dictionary<string, string> files)
    {
        public string? Url(string kind) =>
            files.TryGetValue(kind, out var file) ? Images + format.Replace("${FILENAME}", file, StringComparison.Ordinal) : null;
    }

    /// <summary>Null when Steam gave no usable answer, so nothing should be marked as asked.</summary>
    private static async Task<Dictionary<uint, Assets>?> AssetsAsync(IEnumerable<uint> appIds)
    {
        var request = "{\"ids\":[" + string.Join(",", appIds.Select(id => $"{{\"appid\":{id}}}"))
                      + "],\"context\":{\"language\":\"english\",\"country_code\":\"US\"},\"data_request\":{\"include_assets\":true}}";
        var result = new Dictionary<uint, Assets>();
        if (await GetJsonAsync(Items + Uri.EscapeDataString(request)).ConfigureAwait(false) is not { } answer
            || !answer.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Object
            || !response.TryGetProperty("store_items", out var storeItems) || storeItems.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var item in storeItems.EnumerateArray())
        {
            if (Num(item, "appid") is not { } appId || item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("assets", out var assets) || Str(assets, "asset_url_format") is not { } format)
                continue;
            var files = new Dictionary<string, string>();
            foreach (var p in assets.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { } v) files[p.Name] = v;
            result[appId] = new Assets(format, files);
        }
        return result;
    }

    private static uint? Num(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
        && v.TryGetUInt32(out var i) ? i : null;

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    /// <summary>
    /// A JSON answer, or null when Steam says there is none (404, not JSON). Throws on anything else that
    /// isn't an answer (busy, down, refused, unreachable), so a game is never marked as asked because of it.
    /// </summary>
    private static async Task<JsonElement?> GetJsonAsync(string url)
    {
        using var response = await Http.GetAsync(url).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"Steam answered {(int)response.StatusCode}");
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(body).ConfigureAwait(false);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Saves one picture into the launcher's art folder. Only from Steam's image servers, only real images
    /// (checked by their first bytes, not the name), at most 20 MB. Missing pictures (404) are skipped.
    /// </summary>
    private static async Task<string?> DownloadAsync(string gameId, string kind, string? url, string? into = null,
                                                   CancellationToken cancel = default)
    {
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || !uri.Host.EndsWith(".steamstatic.com", StringComparison.OrdinalIgnoreCase))
            return null;
        using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 20_000_000) return null;
        var bytes = await response.Content.ReadAsByteArrayAsync(cancel).ConfigureAwait(false);
        if (bytes.Length > 20_000_000 || ImageType(bytes) is not { } ext) return null;
        try
        {
            Directory.CreateDirectory(into ?? FoundDir);
            // A new name each time: pictures are cached by path, so reusing one would show the old picture.
            var path = Path.Combine(into ?? FoundDir, $"{SafeId(gameId)}-{kind}-{DateTime.UtcNow.Ticks}{ext}");
            await File.WriteAllBytesAsync(path, bytes).ConfigureAwait(false);
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static string? ImageType(byte[] b) =>
        b.Length > 12 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 ? ".png"
        : b.Length > 12 && b[0] == 0xFF && b[1] == 0xD8 ? ".jpg"
        : null;

    private static string SafeId(string id) => string.Concat(id.Select(c => char.IsLetterOrDigit(c) ? c : '-'));
    // ---------- Made here: the game's icon on a blur of its colors ----------

    /// <summary>
    /// For games with no cover and no banner at all: finds the game's program, takes its icon, and makes a
    /// cover (the icon on a soft blur of its own colors) and a banner (the blur alone). Each game is tried
    /// once. Returns how many games got art.
    /// </summary>
    public static async Task<int> MakeAsync(IReadOnlyList<Wanted> games, bool again)
    {
        var made = 0;
        foreach (var game in games)
        {
            if (game.HasCover || game.HasHero) continue;
            ArtRecord record;
            lock (Gate)
            {
                record = Record(game.Id);
                if (Exists(record.Cover) || (record.Made && !again)) continue;
            }
            (string Cover, string Hero)? art = null;
            try
            {
                if (FindProgram(game.LaunchTarget, game.InstallDir) is { } program)
                    art = await MakeFromIconAsync(game.Id, program).ConfigureAwait(false);
            }
            catch (Exception) { art = null; } // no readable icon: the colored tile with the name stays
            lock (Gate)
            {
                var r = Record(game.Id); // again: the records may have been read afresh meanwhile
                r.Made = true;
                if (art is { } a) (r.MadeCover, r.MadeHero) = (a.Cover, a.Hero);
                SaveRecords();
            }
            if (art is not null) made++;
        }
        return made;
    }

    private static readonly string[] NotTheGame =
    [
        "unins", "setup", "install", "redist", "crash", "report", "helper", "update", "patch", "prereq",
        "easyanticheat", "eac", "battleye", "beservice", "cleanup", "touchup", "activation", "overlay",
        "cefprocess", "webhelper", "subprocess", "dxsetup", "dotnet", "directx", "vcredist", "server", "editor",
    ];

    /// <summary>
    /// The program whose icon stands for the game: the one it starts, if that is a file, else the largest
    /// program in its folder (two levels down), skipping installers, crash reporters and anti cheat.
    /// </summary>
    private static string? FindProgram(string? launchTarget, string? installDir)
    {
        if (launchTarget is { Length: > 3 } target && Path.IsPathFullyQualified(target) && File.Exists(target)
            && Path.GetExtension(target).ToLowerInvariant() is ".exe" or ".lnk")
            return target;
        if (installDir is null || !Directory.Exists(installDir)) return null;

        string? best = null;
        long bestSize = 0;
        void Look(string dir, int depth)
        {
            try
            {
                foreach (var exe in Directory.EnumerateFiles(dir, "*.exe"))
                {
                    var name = Plain(Path.GetFileNameWithoutExtension(exe));
                    if (NotTheGame.Any(name.Contains)) continue;
                    var size = new FileInfo(exe).Length;
                    if (size > bestSize) (best, bestSize) = (exe, size);
                }
                if (depth < 2)
                    foreach (var sub in Directory.EnumerateDirectories(dir).Take(40)) Look(sub, depth + 1);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        Look(installDir, 0);
        return best;
    }

    private const int CoverW = 400, CoverH = 600, HeroW = 640, HeroH = 200;

    private static async Task<(string Cover, string Hero)?> MakeFromIconAsync(string gameId, string program)
    {
        var file = await StorageFile.GetFileFromPathAsync(program);
        using var thumb = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 256, ThumbnailOptions.ResizeThumbnail);
        if (thumb is null || thumb.Size == 0) return null;
        var decoder = await BitmapDecoder.CreateAsync(thumb);
        int native = (int)Math.Min(decoder.PixelWidth, decoder.PixelHeight);
        if (native < 16) return null;

        // The icon's colors, from a tiny copy: transparent parts take its average color.
        var tiny = await PixelsAsync(decoder, 8, 8);
        var field = Opaque(tiny, 8, 8);
        // Big icons are shown big; small old ones at most twice their size, so they don't turn to mush.
        int iconSize = Math.Min(176, native >= 128 ? 176 : native * 2);
        var icon = await PixelsAsync(decoder, (uint)iconSize, (uint)iconSize);
        RoundSquareCorners(icon, iconSize);

        var cover = Blur(field, 8, 8, CoverW, CoverH, darken: 0.55);
        DropShadow(cover, CoverW, CoverH, icon, iconSize, (CoverW - iconSize) / 2, (int)(CoverH * 0.44) - iconSize / 2);
        Over(cover, CoverW, icon, iconSize, (CoverW - iconSize) / 2, (int)(CoverH * 0.44) - iconSize / 2);
        var hero = Blur(field, 8, 8, HeroW, HeroH, darken: 0.5);

        Directory.CreateDirectory(MadeDir);
        var stamp = DateTime.UtcNow.Ticks;
        var coverPath = Path.Combine(MadeDir, $"{SafeId(gameId)}-cover-{stamp}.png");
        var heroPath = Path.Combine(MadeDir, $"{SafeId(gameId)}-banner-{stamp}.png");
        await SavePngAsync(coverPath, cover, CoverW, CoverH);
        await SavePngAsync(heroPath, hero, HeroW, HeroH);
        return (coverPath, heroPath);
    }

    /// <summary>BGRA, premultiplied alpha.</summary>
    private static async Task<byte[]> PixelsAsync(BitmapDecoder decoder, uint w, uint h)
    {
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            new BitmapTransform { ScaledWidth = w, ScaledHeight = h, InterpolationMode = BitmapInterpolationMode.Fant },
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        return data.DetachPixelData();
    }

    /// <summary>Fills transparent pixels with the image's average color (weighted by how opaque each is).</summary>
    private static float[] Opaque(byte[] px, int w, int h)
    {
        double b = 0, g = 0, r = 0, a = 0;
        for (int i = 0; i < w * h * 4; i += 4) { b += px[i]; g += px[i + 1]; r += px[i + 2]; a += px[i + 3]; }
        if (a < 1) a = 1;
        // Premultiplied sums over total alpha: the average of the visible color.
        float ab = (float)(b / a), ag = (float)(g / a), ar = (float)(r / a);
        var outPx = new float[w * h * 3];
        for (int i = 0, o = 0; i < w * h * 4; i += 4, o += 3)
        {
            float alpha = px[i + 3] / 255f;
            outPx[o] = px[i] / 255f + ab * (1 - alpha);
            outPx[o + 1] = px[i + 1] / 255f + ag * (1 - alpha);
            outPx[o + 2] = px[i + 2] / 255f + ar * (1 - alpha);
        }
        return outPx;
    }

    /// <summary>
    /// Stretches the tiny color field over a w by h picture (filling it, like UniformToFill), smoothly, then
    /// softens it with two box blurs each way (close to a Gaussian), darkens it, and shades the bottom a little.
    /// </summary>
    private static byte[] Blur(float[] field, int fw, int fh, int w, int h, double darken)
    {
        var img = new float[w * h * 3];
        float scale = Math.Max((float)w / fw, (float)h / fh);
        for (int y = 0; y < h; y++)
        {
            float v = (y + 0.5f - h / 2f) / scale + fh / 2f - 0.5f;
            int y0 = Math.Clamp((int)MathF.Floor(v), 0, fh - 1), y1 = Math.Min(y0 + 1, fh - 1);
            float ty = Smooth(Math.Clamp(v - MathF.Floor(v), 0, 1));
            for (int x = 0; x < w; x++)
            {
                float u = (x + 0.5f - w / 2f) / scale + fw / 2f - 0.5f;
                int x0 = Math.Clamp((int)MathF.Floor(u), 0, fw - 1), x1 = Math.Min(x0 + 1, fw - 1);
                float tx = Smooth(Math.Clamp(u - MathF.Floor(u), 0, 1));
                for (int c = 0; c < 3; c++)
                {
                    float top = field[(y0 * fw + x0) * 3 + c] * (1 - tx) + field[(y0 * fw + x1) * 3 + c] * tx;
                    float bottom = field[(y1 * fw + x0) * 3 + c] * (1 - tx) + field[(y1 * fw + x1) * 3 + c] * tx;
                    img[(y * w + x) * 3 + c] = top * (1 - ty) + bottom * ty;
                }
            }
        }
        // Wide enough to melt the stretched cells of the tiny field into one another, so no bands show.
        int radius = Math.Max(4, (int)(scale * 0.7f));
        for (int pass = 0; pass < 2; pass++) { BoxBlur(img, w, h, radius, horizontal: true); BoxBlur(img, w, h, radius, horizontal: false); }

        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            float shade = (float)darken * (1 - 0.3f * y / h);
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 3, o = (y * w + x) * 4;
                // A little more color than the average gives: averages of icons come out muddy.
                float b = img[i], g = img[i + 1], r = img[i + 2];
                float grey = 0.114f * b + 0.587f * g + 0.299f * r;
                px[o] = (byte)Math.Clamp((grey + (b - grey) * 1.35f) * shade * 255, 0, 255);
                px[o + 1] = (byte)Math.Clamp((grey + (g - grey) * 1.35f) * shade * 255, 0, 255);
                px[o + 2] = (byte)Math.Clamp((grey + (r - grey) * 1.35f) * shade * 255, 0, 255);
                px[o + 3] = 255;
            }
        }
        return px;
    }

    private static float Smooth(float t) => t * t * (3 - 2 * t);

    /// <summary>Running sum box blur on 3 channel floats, edges clamped.</summary>
    private static void BoxBlur(float[] img, int w, int h, int radius, bool horizontal)
    {
        int lines = horizontal ? h : w, length = horizontal ? w : h;
        var line = new float[length * 3];
        for (int l = 0; l < lines; l++)
        {
            int Index(int k) => horizontal ? (l * w + k) * 3 : (k * w + l) * 3;
            for (int c = 0; c < 3; c++)
            {
                float sum = 0;
                for (int k = -radius; k <= radius; k++) sum += img[Index(Math.Clamp(k, 0, length - 1)) + c];
                for (int k = 0; k < length; k++)
                {
                    line[k * 3 + c] = sum / (2 * radius + 1);
                    sum += img[Index(Math.Min(k + radius + 1, length - 1)) + c] - img[Index(Math.Max(k - radius, 0)) + c];
                }
            }
            for (int k = 0; k < length; k++)
                for (int c = 0; c < 3; c++) img[Index(k) + c] = line[k * 3 + c];
        }
    }

    /// <summary>
    /// Square icons with no transparency (a picture, like a store tile) get rounded corners, like app icons,
    /// so they sit on the blur as a card rather than a hard cut. Icons with their own shape are left alone.
    /// </summary>
    private static void RoundSquareCorners(byte[] icon, int size)
    {
        int last = size - 1;
        bool Solid(int x, int y) => icon[(y * size + x) * 4 + 3] > 250;
        if (!(Solid(0, 0) && Solid(last, 0) && Solid(0, last) && Solid(last, last))) return;
        float radius = size * 0.12f;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                // Distance past the rounded corner, antialiased over one pixel.
                float dx = Math.Max(0, Math.Max(radius - (x + 0.5f), (x + 0.5f) - (size - radius)));
                float dy = Math.Max(0, Math.Max(radius - (y + 0.5f), (y + 0.5f) - (size - radius)));
                if (dx == 0 || dy == 0) continue;
                float keep = Math.Clamp(radius - MathF.Sqrt(dx * dx + dy * dy) + 0.5f, 0, 1);
                int o = (y * size + x) * 4;
                for (int c = 0; c < 4; c++) icon[o + c] = (byte)(icon[o + c] * keep); // premultiplied: all four
            }
    }

    /// <summary>A soft shadow under the icon: its own shape, blurred, a little lower, half dark.</summary>
    private static void DropShadow(byte[] dst, int dw, int dh, byte[] icon, int size, int left, int top)
    {
        int pad = size / 6, sw = size + pad * 2;
        var mask = new float[sw * sw * 3];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                mask[((y + pad) * sw + x + pad) * 3] = icon[(y * size + x) * 4 + 3] / 255f;
        for (int pass = 0; pass < 2; pass++) { BoxBlur(mask, sw, sw, pad / 2 + 1, true); BoxBlur(mask, sw, sw, pad / 2 + 1, false); }
        int offset = size / 16;
        for (int y = 0; y < sw; y++)
            for (int x = 0; x < sw; x++)
            {
                int dx = left - pad + x, dy = top - pad + offset + y;
                if (dx < 0 || dy < 0 || dx >= dw || dy >= dh) continue;
                float a = mask[(y * sw + x) * 3] * 0.55f;
                int o = (dy * dw + dx) * 4;
                for (int c = 0; c < 3; c++) dst[o + c] = (byte)(dst[o + c] * (1 - a));
            }
    }

    /// <summary>Draws a premultiplied image over an opaque one.</summary>
    private static void Over(byte[] dst, int dw, byte[] src, int size, int left, int top)
    {
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int s = (y * size + x) * 4, d = ((top + y) * dw + left + x) * 4;
                float a = src[s + 3] / 255f;
                for (int c = 0; c < 3; c++) dst[d + c] = (byte)Math.Min(255, src[s + c] + dst[d + c] * (1 - a));
            }
    }

    private static async Task SavePngAsync(string path, byte[] px, int w, int h)
    {
        using var stream = await FileRandomAccessStream.OpenAsync(path, FileAccessMode.ReadWrite,
            StorageOpenOptions.None, FileOpenDisposition.CreateAlways);
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)w, (uint)h, 96, 96, px);
        await encoder.FlushAsync();
    }

    /// <summary>Reads the records again before a fill, in case another launcher window wrote them since.</summary>
    public static void Reload()
    {
        lock (Gate) ForgetRecords();
    }

    /// <summary>Call inside Gate.</summary>
    private static void ForgetRecords()
    {
        _records = null;
        _recordsUnread = _recordsTrusted = false;
    }

    /// <summary>
    /// Deletes pictures in the launcher's own art folders that no record points to any more (left by two
    /// launcher windows filling at once, say). Only files older than an hour, so a download in progress
    /// elsewhere is never caught.
    /// </summary>
    public static void Prune()
    {
        HashSet<string> kept;
        lock (Gate)
        {
            var records = Records();
            if (!_recordsTrusted) return; // an unreadable or damaged list can't tell kept files from left over ones
            kept = records.Values.SelectMany(r => new[] { r.Cover, r.Hero, r.Logo, r.MadeCover, r.MadeHero }.Concat(r.Scenes ?? []))
                          .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        foreach (var dir in new[] { FoundDir, MadeDir, ScenesDir })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir))
                if (!kept.Contains(file) && File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddHours(-1))
                    try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Drops what was found or made for a game, files included, and takes that art off the game (its own
    /// stays). For a game that left the library, or one you added that now has another name or program:
    /// the old match may be wrong, so it is looked up afresh.
    /// </summary>
    public static void Forget(Game game)
    {
        if (game.CoverPath is { } c && IsOurs(c)) game.CoverPath = null;
        if (game.HeroPath is { } h && IsOurs(h)) game.HeroPath = null;
        if (game.LogoPath is { } l && IsOurs(l)) game.LogoPath = null;
        game.ResetArt();
        lock (Gate)
        {
            if (!Records().Remove(game.Id, out var r)) return;
            foreach (var path in new[] { r.Cover, r.Hero, r.Logo, r.MadeCover, r.MadeHero }.Concat(r.Scenes ?? []))
                if (path is not null && IsOurs(path))
                    try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            SaveRecords();
        }
    }

    // ---------- Records ----------

    /// <summary>Call inside Gate.</summary>
    private static Dictionary<string, ArtRecord> Records()
    {
        if (_records is not null) return _records;
        // A few tries: another launcher window may be swapping the file in right now, and reading nothing
        // then would lose every record at the next save.
        var locked = false;
        for (var attempt = 0; attempt < 5 && _records is null; attempt++)
        {
            try
            {
                locked = false;
                if (!File.Exists(RecordsFile)) break;
                using var fs = File.OpenRead(RecordsFile);
                _records = JsonSerializer.Deserialize(fs, ArtJsonContext.Default.DictionaryStringArtRecord);
                _recordsTrusted = _records is not null;
                break;
            }
            catch (IOException) { locked = true; Thread.Sleep(40); }
            catch (JsonException) { App.Note("art: art.json was damaged, starting a new one"); break; }
        }
        if (locked)
        {
            _recordsUnread = true; // kept until the next Reload, which tries again
            App.Note("art: art.json could not be read");
        }
        return _records ??= [];
    }

    /// <summary>Call inside Gate.</summary>
    private static ArtRecord Record(string gameId)
    {
        var records = Records();
        if (!records.TryGetValue(gameId, out var record)) records[gameId] = record = new ArtRecord();
        if (record.Version < ArtRecord.Current)
        {
            // Asked or made by older code, which could mark a game as asked when Steam only failed to
            // answer: try once more, and from then on the two weeks hold.
            record.AskedOn = null;
            if (!Exists(record.MadeCover)) record.Made = false; // made art that is there stays
            record.Version = ArtRecord.Current;
        }
        return record;
    }

    /// <summary>Call inside Gate.</summary>
    private static void SaveRecords()
    {
        if (_recordsUnread) return; // saving now would replace every record with only the new ones
        try
        {
            Directory.CreateDirectory(DataDir);
            var tmp = RecordsFile + ".tmp";
            using (var fs = File.Create(tmp))
                JsonSerializer.Serialize(fs, Records(), ArtJsonContext.Default.DictionaryStringArtRecord);
            File.Move(tmp, RecordsFile, overwrite: true);
        }
        catch (IOException) { }
    }
}

/// <summary>What was found or made for one game, by game id in art.json.</summary>
public sealed class ArtRecord
{
    public string? Cover { get; set; }
    public string? Hero { get; set; }
    public string? Logo { get; set; }
    /// <summary>The Steam game it was matched to, so the name search runs once.</summary>
    public uint? SteamAppId { get; set; }
    /// <summary>When the Steam store was last asked (found or not), so it isn't asked after every scan.</summary>
    public DateTime? AskedOn { get; set; }
    public string? MadeCover { get; set; }
    public string? MadeHero { get; set; }
    /// <summary>Making art from the icon was tried, so it isn't tried again after every scan.</summary>
    public bool Made { get; set; }
    /// <summary>Console mode's full screen pictures (Steam screenshots), in the store's order. While <see cref="ScenesOn"/>
    /// is null they are still coming (the rest follow on); an empty list means the store has none.</summary>
    public string[]? Scenes { get; set; }
    /// <summary>When the pictures were all fetched, or the store said it has none (asked again after two weeks).</summary>
    public DateTime? ScenesOn { get; set; }
    /// <summary>For pictures with black film bars: how much of the height each bar takes (see ArtLibrary.Scene).</summary>
    public Dictionary<string, float>? SceneBars { get; set; }
    /// <summary>Which version of the art code last asked and made; older answers are tried again once.</summary>
    public int Version { get; set; }
    public const int Current = 2;
}

[JsonSourceGenerationOptions(WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault)]
[JsonSerializable(typeof(Dictionary<string, ArtRecord>))]
internal sealed partial class ArtJsonContext : JsonSerializerContext;
