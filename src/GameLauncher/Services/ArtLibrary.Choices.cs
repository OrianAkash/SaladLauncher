using GameLauncher.Models;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace GameLauncher.Services;

/// <summary>
/// The pictures to pick from when somebody wants another cover or banner in console mode, where there are no files to
/// browse: Steam's cover and wide art for the game, and its store screenshots fit for all ages. A wide picture as a cover is
/// its middle, cut to a cover's shape (none of them has the title on it, so no words are cut through). Only looked up when
/// that page is open, and only the picked one is kept, in the art folder like a picture chosen on the desktop.
/// </summary>
public static partial class ArtLibrary
{
    /// <summary>One picture to pick: where it is, a smaller one to show, and whether its middle is cut out for a cover.</summary>
    public sealed record Choice(string Url, string Small, bool Cut);

    private const int CoverShots = 8, BannerShots = 9;

    /// <summary>What there is for this game, best first, without the one it has by itself. Null when Steam doesn't sell it.
    /// Throws HttpRequestException or TaskCanceledException when Steam can't be reached.</summary>
    public static async Task<List<Choice>?> ChoicesAsync(Game game, bool banner)
    {
        uint? appId;
        lock (Gate) appId = (Records().TryGetValue(game.Id, out var r) ? r.SteamAppId : null) ?? SteamAppId(game.Id);
        appId ??= await SearchAsync(game.Name).ConfigureAwait(false);
        if (appId is not { } id) return null;

        var choices = new List<Choice>();
        void Add(string? url) { if (url is not null) choices.Add(new Choice(url, url, Cut: false)); }

        var assets = (await AssetsAsync(new[] { id }).ConfigureAwait(false))?.GetValueOrDefault(id);
        // A Steam game's own pictures, and the ones found for a game bought elsewhere, are these already.
        var automatic = Automatic(game, banner);
        if (automatic is null || (SteamAppId(game.Id) is null && !IsOurs(automatic)))
            Add(banner ? assets?.Url("library_hero_2x") ?? assets?.Url("library_hero") : assets?.Url("library_capsule_2x") ?? assets?.Url("library_capsule"));
        if (!banner && assets?.Url("library_hero") is { } wide) choices.Add(new Choice(assets.Url("library_hero_2x") ?? wide, wide, Cut: true));

        var shots = await ScreenshotsAsync(id, large: true, banner ? BannerShots : CoverShots).ConfigureAwait(false);
        foreach (var url in shots ?? []) choices.Add(new Choice(url, Sized(url, "600x338"), Cut: !banner));
        return choices;
    }

    /// <summary>The picture a game has by itself: its launcher's, else the one found or made for it.</summary>
    public static string? Automatic(Game game, bool banner)
    {
        lock (Gate)
        {
            var r = Records().GetValueOrDefault(game.Id);
            var own = game.IsAdded ? null : banner ? game.ScannedHero : game.ScannedCover;
            return Pick(own, banner ? r?.Hero : r?.Cover, banner ? r?.MadeHero : r?.MadeCover);
        }
    }

    /// <summary>Fetches the picked picture into the art folder, as a file of the game's own. Null when it is gone from Steam.
    /// Throws HttpRequestException, TaskCanceledException or IOException when that didn't work.</summary>
    public static async Task<string?> TakeAsync(string gameId, Choice choice, bool banner)
    {
        var path = await DownloadAsync(gameId, banner ? "banner" : "cover", choice.Url, ArtDir).ConfigureAwait(false);
        if (path is null || !choice.Cut) return path;
        var cut = Path.Combine(ArtDir, $"{SafeId(gameId)}-cover-{DateTime.UtcNow.Ticks}.jpg");
        try { await CutCoverAsync(path, cut).ConfigureAwait(false); }
        catch (Exception e) when (e is not OutOfMemoryException) { throw new IOException(e.Message, e); }
        finally { GameLibrary.DeleteArt(path); }
        return cut;
    }

    /// <summary>The middle of a wide picture in a cover's shape, at most 900 high (more than any tile shows).</summary>
    private static async Task CutCoverAsync(string from, string to)
    {
        using var source = await (await StorageFile.GetFileFromPathAsync(from)).OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(source);
        var height = Math.Min(900, decoder.PixelHeight);
        var width = (uint)Math.Round(decoder.PixelWidth * (double)height / decoder.PixelHeight);
        var wide = Math.Min(width, height * 2 / 3);
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
            new BitmapTransform
            {
                ScaledWidth = width, ScaledHeight = height, InterpolationMode = BitmapInterpolationMode.Fant,
                Bounds = new BitmapBounds { X = (width - wide) / 2, Y = 0, Width = wide, Height = height },
            },
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        using var stream = await FileRandomAccessStream.OpenAsync(to, FileAccessMode.ReadWrite, StorageOpenOptions.None, FileOpenDisposition.CreateAlways);
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream, new BitmapPropertySet
        {
            ["ImageQuality"] = new BitmapTypedValue(0.92f, Windows.Foundation.PropertyType.Single),
        });
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, wide, height, 96, 96, data.DetachPixelData());
        await encoder.FlushAsync();
    }
}
