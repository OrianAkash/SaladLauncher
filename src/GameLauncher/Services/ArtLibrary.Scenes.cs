using System.Runtime.CompilerServices;
using System.Text.Json;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace GameLauncher.Services;

/// <summary>
/// Console mode's full screen pictures for a game ("scenes"): its Steam store screenshots, the ones fit for all
/// ages, in the store's own order. Store banners are three times wider than a screen, so they can't fill one
/// sharply; screenshots are the screen's own shape, at 1920 by 1080 for screens up to that wide and at their
/// full size (usually 4K) for wider ones. Some games letterbox theirs inside the 16:9 frame; how much of each picture is black film bar is measured once, as it arrives, so console mode can fill the screen with the picture and not the bars. Only asked for when console mode rests on a game, downloaded one by
/// one (the first shows as soon as it is here), and kept in the art folder like the rest of the art, so a game
/// is only ever fetched once. Games Steam doesn't sell get none and keep their banner.
/// </summary>
public static partial class ArtLibrary
{
    /// <summary>How many pictures a game gets.</summary>
    public const int SceneCount = 4;

    /// <summary>A picture, and how much of its height is a black film bar at the top and again at the bottom (0 for none).</summary>
    public readonly record struct Scene(string File, float Bars);

    /// <summary>The pictures already here for a game, and whether that is all of them (else the rest are still to come).
    /// Null when none were fetched yet. Quick: no disk or network beyond the records.</summary>
    public static (IReadOnlyList<Scene> Scenes, bool Complete)? KnownScenes(string gameId)
    {
        lock (Gate)
        {
            if (!Records().TryGetValue(gameId, out var r) || r.Scenes is null) return null;
            var files = r.Scenes.Where(File.Exists).ToList();
            if (files.Count < r.Scenes.Length) return null; // some were deleted: fetch them again
            if (files.Count == 0 && r.ScenesOn is null) return null;
            if (files.Count == 0 && r.ScenesOn < DateTime.UtcNow - AskAgainAfter) return null; // ask the store again
            return (files.Select(f => new Scene(f, BarsOf(r, f))).ToList(), r.ScenesOn is not null);
        }
    }

    /// <summary>
    /// Fetches the pictures a game doesn't have yet, giving each as soon as it is saved. Nothing when the store
    /// doesn't sell the game or has no pictures for it (asked again after two weeks). Throws
    /// HttpRequestException or TaskCanceledException when Steam can't be reached; what was saved so far stays,
    /// and the rest are fetched next time.
    /// </summary>
    /// <param name="large">The screen is wider than 1920 pixels: the full size pictures, so they stay sharp.</param>
    public static async IAsyncEnumerable<Scene> ScenesAsync(string gameId, string name, bool large,
                                                             [EnumeratorCancellation] CancellationToken cancel = default)
    {
        uint? appId;
        int have;
        bool done;
        lock (Gate)
        {
            var r = Record(gameId);
            var kept = r.Scenes?.Where(File.Exists).ToArray() ?? [];
            if (kept.Length != (r.Scenes?.Length ?? 0)) { r.Scenes = kept; r.ScenesOn = null; } // some were deleted
            r.SceneBars?.Keys.Where(k => !kept.Contains(k)).ToList().ForEach(k => r.SceneBars.Remove(k));
            done = (r.ScenesOn > DateTime.UtcNow - AskAgainAfter && kept.Length == 0) // the store has none
                   || (r.ScenesOn is not null && kept.Length > 0);            // all here
            appId = r.SteamAppId ?? SteamAppId(gameId);
            have = kept.Length;
        }
        if (done) yield break;

        appId ??= await SearchAsync(name).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
        if (appId is null)
        {
            lock (Gate) { var r = Record(gameId); r.Scenes = []; r.ScenesOn = DateTime.UtcNow; SaveRecords(); }
            yield break;
        }

        var urls = await ScreenshotsAsync(appId.Value, large).ConfigureAwait(false);
        if (urls is null) yield break; // no clear answer: asked again next time
        lock (Gate)
        {
            var r = Record(gameId);
            r.SteamAppId ??= appId; // found by name: the name search runs once
            if (urls.Count == 0) { r.Scenes = []; r.ScenesOn = DateTime.UtcNow; }
            SaveRecords();
        }

        for (var i = have; i < urls.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var path = await DownloadAsync(gameId, $"scene{i}", urls[i], ScenesDir, cancel).ConfigureAwait(false);
            var bars = path is null ? 0 : await FilmBarsAsync(path).ConfigureAwait(false);
            lock (Gate)
            {
                var r = Record(gameId);
                if (path is not null) r.Scenes = [.. r.Scenes ?? [], path];
                if (path is not null && bars > 0) (r.SceneBars ??= [])[path] = bars;
                if (i == urls.Count - 1) r.ScenesOn = DateTime.UtcNow; // the last one: all here (a missing one is skipped)
                SaveRecords();
            }
            if (path is not null) yield return new Scene(path, bars);
        }
    }

    /// <summary>The game's screenshots fit for all ages, in the store's order, at most <paramref name="most"/>.
    /// Null when Steam gave no clear answer.</summary>
    private static async Task<List<string>?> ScreenshotsAsync(uint appId, bool large, int most = SceneCount)
    {
        var request = "{\"ids\":[{\"appid\":" + appId + "}],\"context\":{\"language\":\"english\",\"country_code\":\"US\"},"
                      + "\"data_request\":{\"include_screenshots\":true}}";
        if (await GetJsonAsync(Items + Uri.EscapeDataString(request)).ConfigureAwait(false) is not { } answer
            || !answer.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Object
            || !response.TryGetProperty("store_items", out var items) || items.ValueKind != JsonValueKind.Array)
            return null;
        var shots = new List<(uint Order, string File)>();
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("screenshots", out var screenshots)
                || screenshots.ValueKind != JsonValueKind.Object
                || !screenshots.TryGetProperty("all_ages_screenshots", out var all) || all.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var shot in all.EnumerateArray())
                if (Str(shot, "filename") is { } file && file.StartsWith("steam/", StringComparison.Ordinal))
                    shots.Add((Num(shot, "ordinal") ?? uint.MaxValue, file));
        }
        return shots.OrderBy(s => s.Order).Take(most)
                    .Select(s => Images + (large ? s.File : Sized(s.File, "1920x1080"))).ToList();
    }

    private static float BarsOf(ArtRecord r, string file) => r.SceneBars?.GetValueOrDefault(file) ?? 0;

    /// <summary>
    /// How much of a picture's height is a black film bar, at the top and again at the bottom, from a small copy
    /// (a few milliseconds). Only bars like a film's count: pure black, across the whole width, about as deep at
    /// the top as at the bottom, and between a twenty fifth and a fifth of the height each; a dark sky or a black
    /// screen isn't one. 0 when there are none or the picture can't be read.
    /// </summary>
    private static async Task<float> FilmBarsAsync(string path)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var stream = await file.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(stream);
            if (decoder.PixelWidth < 64 || decoder.PixelHeight < 64) return 0;
            const int w = 48;
            var h = (int)Math.Min(decoder.PixelHeight, 360);
            var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
                new BitmapTransform { ScaledWidth = w, ScaledHeight = (uint)h, InterpolationMode = BitmapInterpolationMode.Fant },
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            var px = data.DetachPixelData();
            bool Black(int row)
            {
                for (int i = row * w * 4, end = i + w * 4; i < end; i += 4)
                    if (px[i] > 20 || px[i + 1] > 20 || px[i + 2] > 20) return false;
                return true;
            }
            int top = 0, bottom = 0;
            while (top < h / 3 && Black(top)) top++;
            while (bottom < h / 3 && Black(h - 1 - bottom)) bottom++;
            float t = top / (float)h, b = bottom / (float)h;
            if (t < 0.04f || b < 0.04f || t > 0.2f || b > 0.2f || Math.Abs(t - b) > 0.03f) return 0;
            return Math.Max(t, b) + 0.005f; // a touch more, past the soft edge where the bar meets the picture
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return 0;
        }
    }

    /// <summary>"ss_ab12.jpg?t=1" at a size the image servers keep: "ss_ab12.1920x1080.jpg?t=1".</summary>
    private static string Sized(string file, string size)
    {
        var query = file.IndexOf('?');
        var path = query < 0 ? file : file[..query];
        var dot = path.LastIndexOf('.');
        if (dot <= path.LastIndexOf('/')) return file;
        return path[..dot] + "." + size + path[dot..] + (query < 0 ? "" : file[query..]);
    }
}
