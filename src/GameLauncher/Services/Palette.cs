using System.Text.Json;
using System.Text.Json.Serialization;
using Windows.Graphics.Imaging;

namespace GameLauncher.Services;

/// <summary>
/// A picture's main colors, for the window's color wash (MainWindow.Ambient.cs): its strongest color, then up
/// to two more that are clearly different from it. Read from a tiny decode on a background thread, and kept
/// in palettes.json by file, size and date, so each picture is read once, not on every start.
/// Colors are ARGB, as found: MainWindow.Ambient.cs tones them for the dark glass.
/// </summary>
internal static class Palette
{
    /// <summary>Bumped when the way colors are picked changes, so old answers are read again.</summary>
    private const int Version = 2;
    private static readonly string CacheFile = Path.Combine(App.DataDir, "palettes.json");
    private static readonly System.Threading.Lock Gate = new();
    private static Dictionary<string, uint[]>? _cache;
    private static bool _dirty;

    /// <summary>The picture's colors: from the cache, or read now. Null if it can't be read.</summary>
    public static Task<uint[]?> ForAsync(string path) => Task.Run(async () =>
    {
        if (Key(path) is not { } key) return null;
        lock (Gate) if (Cache().TryGetValue(key, out var known)) return known;
        uint[] colors;
        try { colors = await ReadAsync(path).ConfigureAwait(false); }
        catch (Exception) { return null; } // unreadable or not a picture: the window keeps its plain glass
        lock (Gate) { Cache()[key] = colors; _dirty = true; }
        return colors;
    });

    /// <summary>
    /// Reads every picture not read yet, one at a time in the background, so a click finds its colors ready.
    /// Then saves the cache with only the pictures in use, so it never grows past the library.
    /// </summary>
    public static Task WarmAsync(IReadOnlyList<string> paths) => Task.Run(async () =>
    {
        var used = new HashSet<string>();
        foreach (var path in paths)
        {
            if (Key(path) is not { } key) continue;
            used.Add(key);
            bool known;
            lock (Gate) known = Cache().ContainsKey(key);
            if (!known) await ForAsync(path).ConfigureAwait(false);
        }
        lock (Gate)
        {
            var cache = Cache();
            foreach (var stale in cache.Keys.Where(k => !used.Contains(k)).ToList()) { cache.Remove(stale); _dirty = true; }
            if (_dirty) Save(cache);
        }
    });

    /// <summary>The cache key: the file as it is now. A picture replaced at the same path is read again.</summary>
    private static string? Key(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists ? $"{Version}|{path}|{file.Length}|{file.LastWriteTimeUtc.Ticks}" : null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Call inside Gate.</summary>
    private static Dictionary<string, uint[]> Cache()
    {
        if (_cache is not null) return _cache;
        try
        {
            if (File.Exists(CacheFile))
            {
                using var fs = File.OpenRead(CacheFile);
                _cache = JsonSerializer.Deserialize(fs, PaletteJsonContext.Default.DictionaryStringUInt32Array);
            }
        }
        catch (Exception) { } // missing, locked or damaged: read the pictures again
        return _cache ??= [];
    }

    /// <summary>Call inside Gate.</summary>
    private static void Save(Dictionary<string, uint[]> cache)
    {
        try
        {
            Directory.CreateDirectory(App.DataDir);
            var tmp = CacheFile + ".tmp";
            using (var fs = File.Create(tmp))
                JsonSerializer.Serialize(fs, cache, PaletteJsonContext.Default.DictionaryStringUInt32Array);
            File.Move(tmp, CacheFile, overwrite: true);
            _dirty = false;
        }
        catch (Exception) { } // tried again after the next scan
    }

    private static async Task<uint[]> ReadAsync(string path)
    {
        var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
        using var stream = await file.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        // Small, keeping the picture's shape: colors, not detail.
        const uint W = 64;
        var h = (uint)Math.Clamp(Math.Round(W * (double)decoder.PixelHeight / Math.Max(1, decoder.PixelWidth)), 16, 128);
        var data = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            new BitmapTransform { ScaledWidth = W, ScaledHeight = h, InterpolationMode = BitmapInterpolationMode.Fant },
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
        return Pick(data.DetachPixelData());
    }

    private const int Bins = 36; // 10° of hue each

    /// <summary>
    /// Colors weighed by how much of the picture they cover and how vivid they are, grouped by hue. Shadows
    /// and see-through pixels say little about a picture's color and are left out; greys count only when the
    /// picture has almost no color at all (a foggy cover stays grey instead of picking a stray speck).
    /// </summary>
    internal static uint[] Pick(byte[] px)
    {
        var weight = new double[Bins];
        var red = new double[Bins];
        var green = new double[Bins];
        var blue = new double[Bins];
        double greyR = 0, greyG = 0, greyB = 0, greys = 0, all = 0, colored = 0;
        for (var i = 0; i + 3 < px.Length; i += 4)
        {
            if (px[i + 3] < 200) continue; // see-through (an icon's corners)
            double b = px[i] / 255.0, g = px[i + 1] / 255.0, r = px[i + 2] / 255.0;
            all++;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), chroma = max - min;
            if (max < 0.1) continue; // near black
            if (chroma < 0.07 || chroma / max < 0.25)
            {
                greyR += r; greyG += g; greyB += b; greys++;
                continue;
            }
            colored++;
            double hue = max == r ? (g - b) / chroma % 6 : max == g ? (b - r) / chroma + 2 : (r - g) / chroma + 4;
            hue = (hue * 60 + 360) % 360;
            var bin = (int)(hue / 360 * Bins) % Bins;
            var w = 0.25 + chroma; // mostly how much of the picture it covers; vivid counts for a little more
            weight[bin] += w; red[bin] += r * w; green[bin] += g * w; blue[bin] += b * w;
        }

        uint Argb(double r, double g, double b) =>
            0xFF000000u | (uint)Math.Round(Math.Clamp(r, 0, 1) * 255) << 16
                        | (uint)Math.Round(Math.Clamp(g, 0, 1) * 255) << 8
                        | (uint)Math.Round(Math.Clamp(b, 0, 1) * 255);

        if (all == 0) return [0xFF2A2A2A, 0xFF2A2A2A, 0xFF2A2A2A];
        if (colored < all * 0.05)
        {
            // Almost no color: the picture's own grey, a little darker and lighter for depth.
            var (r, g, b) = greys > 0 ? (greyR / greys, greyG / greys, greyB / greys) : (0.16, 0.16, 0.16);
            return [Argb(r, g, b), Argb(r * 0.7, g * 0.7, b * 0.7), Argb(r * 1.15, g * 1.15, b * 1.15)];
        }

        // Neighbouring hues count together, so one color split across two bins isn't undersold.
        var score = new double[Bins];
        for (var bin = 0; bin < Bins; bin++)
            score[bin] = weight[(bin + Bins - 1) % Bins] * 0.5 + weight[bin] + weight[(bin + 1) % Bins] * 0.5;

        int Distance(int a, int b) { var d = Math.Abs(a - b) % Bins; return Math.Min(d, Bins - d); }
        int Best(double atLeast, params int[] apart)
        {
            var best = -1;
            for (var bin = 0; bin < Bins; bin++)
                if (score[bin] >= atLeast && apart.All(a => Distance(bin, a) >= 5) && (best < 0 || score[bin] > score[best]))
                    best = bin;
            return best;
        }
        uint ColorOf(int bin)
        {
            double w = 0, r = 0, g = 0, b = 0;
            foreach (var n in new[] { (bin + Bins - 1) % Bins, bin, (bin + 1) % Bins })
            { w += weight[n]; r += red[n]; g += green[n]; b += blue[n]; }
            return Argb(r / w, g / w, b / w);
        }

        var first = Best(0);
        var second = Best(score[first] * 0.12, first);
        var third = second < 0 ? -1 : Best(score[first] * 0.08, first, second);
        var lead = ColorOf(first);
        // One color only: its own shades, so the wash keeps the picture's single hue instead of inventing one.
        uint Shade(uint c, double f) =>
            Argb((c >> 16 & 0xFF) / 255.0 * f, (c >> 8 & 0xFF) / 255.0 * f, (c & 0xFF) / 255.0 * f);
        return
        [
            lead,
            second >= 0 ? ColorOf(second) : Shade(lead, 0.7),
            third >= 0 ? ColorOf(third) : second >= 0 ? Shade(lead, 0.75) : Shade(lead, 1.2),
        ];
    }
}

[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(Dictionary<string, uint[]>))]
internal sealed partial class PaletteJsonContext : JsonSerializerContext;
