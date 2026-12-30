using System.Text.Json;
using System.Text.Json.Serialization;
using Windows.Graphics.Imaging;

namespace GameLauncher.Services;

/// <summary>
/// Title logos as the launcher draws them. Stores make them for a picture of their own, so some don't work here:
/// - One made in black can't be read on the dark shade it sits on (Bloodborne, Death Stranding 2). Its dark letters are
///   drawn in white, and any color in it stays.
/// - One with empty borders comes out small and not in line with Play (The Witcher 3). The borders are cut off.
/// Most are fine as they are, and shown straight from their own file. The others get a copy in art\logos. Each logo is
/// looked at once, in the background, and what came of it is kept in logos.json by file, size and date.
/// </summary>
internal static class LogoLook
{
    /// <summary>Bumped when the way logos are changed does, so all are looked at again.</summary>
    private const int Version = 1;
    private static readonly string CacheFile = Path.Combine(App.DataDir, "logos.json");
    private static readonly string CopiesDir = Path.Combine(App.DataDir, "art", "logos");
    private static readonly Lock Gate = new();
    /// <summary>The copy to show, or "" for a logo that is fine as it is.</summary>
    private static Dictionary<string, string>? _cache;
    private static bool _dirty;

    /// <summary>The file to show for this logo: its copy if it has one, else the logo itself.</summary>
    public static string? For(string? path)
    {
        if (path is null || Key(path) is not { } key) return path;
        lock (Gate)
            return Cache().TryGetValue(key, out var copy) && copy.Length > 0 && Path.Combine(CopiesDir, copy) is var file && File.Exists(file) ? file : path;
    }

    /// <summary>Looks at every logo not looked at yet, one at a time. Returns the ones that are shown differently from now on.</summary>
    public static Task<HashSet<string>> WarmAsync(IReadOnlyList<string> paths) => Task.Run(async () =>
    {
        var changed = new HashSet<string>();
        foreach (var path in paths)
        {
            if (Key(path) is not { } key) continue;
            lock (Gate)
                if (Cache().TryGetValue(key, out var known) && (known.Length == 0 || File.Exists(Path.Combine(CopiesDir, known)))) continue;
            var copy = "";
            try
            {
                if (await MakeAsync(path).ConfigureAwait(false) is { } made)
                {
                    Directory.CreateDirectory(CopiesDir);
                    copy = $"{Hash(key):x16}.png"; // the file as it is now: another logo at the same path gets another copy
                    await ArtLibrary.SavePngAsync(Path.Combine(CopiesDir, copy), made.Pixels, made.Width, made.Height, BitmapAlphaMode.Premultiplied).ConfigureAwait(false);
                    changed.Add(path);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; } // no room, or no access: tried again next time
            catch (Exception) { copy = ""; } // not a picture Windows can read: nothing to change about it
            lock (Gate) { Cache()[key] = copy; _dirty = true; }
        }
        lock (Gate) if (_dirty) Save();
        return changed;
    });

    // ---------- What is done to one ----------

    private const byte Seen = 24;   // fainter than this is an empty border, or the last of a soft glow
    private const byte Solid = 128; // part of a letter, not of a glow around it
    private const uint MostWide = 1280;

    /// <summary>The logo to show instead, or null when it is fine as it is.</summary>
    private static async Task<(byte[] Pixels, int Width, int Height)?> MakeAsync(string path)
    {
        var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
        using var stream = await file.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0) return null;
        var scale = Math.Min(1, (double)MostWide / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        int w = Math.Max(1, (int)(decoder.PixelWidth * scale)), h = Math.Max(1, (int)(decoder.PixelHeight * scale));
        var px = await ArtLibrary.PixelsAsync(decoder, (uint)w, (uint)h).ConfigureAwait(false);

        var whitened = Whiten(px, w, h);
        var (left, top, width, height) = Inside(px, w, h);
        if (width == 0) return null; // nothing in it
        // A few pixels of border on a logo are nothing; from about a twentieth on they show.
        var trimmed = width < w * 0.95 || height < h * 0.95;
        if (!whitened && !trimmed) return null;
        if (!trimmed) return (px, w, h);
        var inside = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            Array.Copy(px, ((top + y) * w + left) * 4, inside, y * width * 4, width * 4);
        return (inside, width, height);
    }

    /// <summary>The logo without its empty borders, with a pixel of air so its edges stay soft.</summary>
    private static (int Left, int Top, int Width, int Height) Inside(byte[] px, int w, int h)
    {
        int left = w, top = h, right = -1, bottom = -1;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                if (px[(y * w + x) * 4 + 3] > Seen)
                {
                    (left, right) = (Math.Min(left, x), Math.Max(right, x));
                    (top, bottom) = (Math.Min(top, y), y);
                }
        if (right < 0) return default;
        (left, top, right, bottom) = (Math.Max(0, left - 1), Math.Max(0, top - 1), Math.Min(w - 1, right + 1), Math.Min(h - 1, bottom + 1));
        return (left, top, right - left + 1, bottom - top + 1);
    }

    /// <summary>
    /// Turns dark letters white, in place. A logo that is dark almost all over has all of its dark parts turned (Cyberpunk
    /// 2077, whose blue edges stay). In any other, only the letters that are dark by themselves: dark all through, with
    /// nothing light inside, and nothing around them (Ghost of Tsushima, above its gold line). Black behind light letters
    /// is what makes those readable, so it stays (Red Dead Redemption 2).
    /// </summary>
    private static bool Whiten(byte[] px, int w, int h)
    {
        int solid = 0, light = 0;
        for (var i = 0; i < px.Length; i += 4)
            if (px[i + 3] >= Solid) { solid++; if (IsLight(px, i)) light++; }
        if (solid == 0) return false;
        if (light < solid * 0.24)
        {
            for (var i = 0; i < px.Length; i += 4) Turn(px, i);
            return true;
        }

        // Letter by letter: every group of solid pixels that touch.
        var turn = new bool[w * h];
        var seen = new bool[w * h];
        var group = new List<int>();
        var turned = 0;
        for (var start = 0; start < seen.Length; start++)
        {
            if (seen[start] || px[start * 4 + 3] < Solid) continue;
            group.Clear();
            group.Add(start);
            seen[start] = true;
            var lit = 0;
            for (var n = 0; n < group.Count; n++)
            {
                var at = group[n];
                if (IsLight(px, at * 4)) lit++;
                var x = at % w;
                if (x > 0) Visit(at - 1);
                if (x < w - 1) Visit(at + 1);
                if (at >= w) Visit(at - w);
                if (at < seen.Length - w) Visit(at + w);
            }
            if (lit > group.Count * 0.08) continue;
            foreach (var at in group) turn[at] = true;
            turned += group.Count;
        }
        if (turned < solid * 0.1) return false; // a speck or two of dirt isn't what the logo is made of

        // The soft edge around a turned letter goes with it: a few pixels out, over what isn't solid.
        for (var step = 0; step < 4; step++)
        {
            var more = new List<int>();
            for (var at = 0; at < turn.Length; at++)
            {
                if (turn[at] || px[at * 4 + 3] is 0 or >= Solid) continue;
                var x = at % w;
                if ((x > 0 && turn[at - 1]) || (x < w - 1 && turn[at + 1]) || (at >= w && turn[at - w]) || (at < turn.Length - w && turn[at + w])) more.Add(at);
            }
            foreach (var at in more) turn[at] = true;
        }
        for (var at = 0; at < turn.Length; at++) if (turn[at]) Turn(px, at * 4);
        return true;

        void Visit(int at)
        {
            if (seen[at] || px[at * 4 + 3] < Solid) return;
            seen[at] = true;
            group.Add(at);
        }
    }

    /// <summary>It shows on a dark picture: bright, or a clear color.</summary>
    private static bool IsLight(byte[] px, int i) => Math.Max(px[i], Math.Max(px[i + 1], px[i + 2])) > 102;

    /// <summary>One pixel (premultiplied): the darker it is, the whiter it gets. What is light already, or a clear color, stays.</summary>
    private static void Turn(byte[] px, int i)
    {
        int a = px[i + 3];
        if (a == 0) return;
        var lightest = Math.Max(px[i], Math.Max(px[i + 1], px[i + 2])) / (double)a;
        var white = Math.Clamp((0.5 - lightest) / 0.2, 0, 1);
        for (var c = 0; c < 3; c++) px[i + c] = (byte)Math.Round(px[i + c] * (1 - white) + a * white);
    }

    // ---------- What is known ----------

    private static string? Key(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists ? $"{Version}|{path}|{file.Length}|{file.LastWriteTimeUtc.Ticks}" : null;
        }
        catch (Exception) { return null; }
    }

    private static ulong Hash(string text)
    {
        var h = 14695981039346656037; // FNV-1a: the same on every start
        foreach (var c in text) h = (h ^ c) * 1099511628211;
        return h;
    }

    /// <summary>Call inside Gate.</summary>
    private static Dictionary<string, string> Cache()
    {
        if (_cache is not null) return _cache;
        try
        {
            if (File.Exists(CacheFile))
                _cache = JsonSerializer.Deserialize(File.ReadAllText(CacheFile), LogoJsonContext.Default.DictionaryStringString);
        }
        catch (Exception) { } // missing, locked or damaged: look at them again
        return _cache ??= [];
    }

    /// <summary>Call inside Gate.</summary>
    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(App.DataDir);
            var tmp = CacheFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_cache!, LogoJsonContext.Default.DictionaryStringString));
            File.Move(tmp, CacheFile, overwrite: true);
            _dirty = false;
        }
        catch (Exception) { } // tried again after the next scan
    }
}

[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class LogoJsonContext : JsonSerializerContext;
