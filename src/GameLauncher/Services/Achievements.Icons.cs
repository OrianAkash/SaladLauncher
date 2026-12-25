using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace GameLauncher.Services;

/// <summary>
/// The achievements' small pictures, fetched when one comes on screen and kept in achievements\icons in the launcher's data
/// folder, each under a name made from its address. Steam's, GOG's, EA's and Xbox's come from the stores' public picture
/// servers and nowhere else (the addresses are read from files, so they aren't trusted); Ubisoft's are already on the PC, in
/// the zip its app keeps.
/// </summary>
internal static partial class Achievements
{
    private static readonly string IconDir = Path.Combine(Dir, "icons");
    private const long IconsKept = 64_000_000; // bytes, about 6000 pictures

    private static readonly string[] IconHosts =
        ["cdn.cloudflare.steamstatic.com", "images.gog.com", "achievements.gameservices.ea.com", "images-eds-ssl.xboxlive.com"];

    private static readonly HttpClient Web = MakeWeb();
    private static readonly SemaphoreSlim IconTurns = new(6);
    private static long _offlineUntil; // Environment.TickCount64: nothing answered, so not every row waits for it again

    private static HttpClient MakeWeb()
    {
        var web = new HttpClient(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(6), AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(15) };
        web.DefaultRequestHeaders.UserAgent.ParseAdd("GameLauncher/1.0");
        return web;
    }

    /// <summary>The file with an achievement's picture, fetched now if it isn't here yet. Null when there is none or it can't
    /// be had now.</summary>
    /// <param name="wanted">Asked once it is this one's turn: it may have gone off the screen while others were fetched.</param>
    public static Task<string?> IconAsync(string icon, Func<bool> wanted) => Task.Run(async () =>
    {
        var name = Path.Combine(IconDir, Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(icon))));
        await IconTurns.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!wanted()) return null;
            foreach (var kept in new[] { name + ".jpg", name + ".png" }) if (File.Exists(kept)) return kept;
            var bytes = icon.StartsWith("https://", StringComparison.Ordinal) ? await FetchAsync(icon).ConfigureAwait(false) : FromZip(icon);
            if (bytes is null || Kind(bytes) is not { } kind) return null;
            Directory.CreateDirectory(IconDir);
            var part = $"{name}.{Guid.NewGuid():N}.part"; // whole or not at all, also with two launchers at once
            await File.WriteAllBytesAsync(part, bytes).ConfigureAwait(false);
            File.Move(part, name + kind, overwrite: true);
            return name + kind;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            if (e is not HttpRequestException { StatusCode: not null }) _offlineUntil = Environment.TickCount64 + 20_000;
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
        finally { IconTurns.Release(); }
    });

    private static async Task<byte[]?> FetchAsync(string address)
    {
        if (Environment.TickCount64 < _offlineUntil || !Uri.TryCreate(address, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps || !IconHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase)) return null;
        // Xbox's are screen sized (over a megabyte); its server makes them small when asked.
        if (uri.Host.EndsWith("xboxlive.com", StringComparison.OrdinalIgnoreCase)) uri = new Uri(address + "&w=320&h=320&format=jpg&mode=Scale");
        using var response = await Web.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > 2_000_000) return null;
        var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        return bytes.Length > 2_000_000 ? null : bytes;
    }

    /// <summary>"C:\…\66088_c261|12.png": a picture out of Ubisoft's zip.</summary>
    private static byte[]? FromZip(string icon)
    {
        var bar = icon.LastIndexOf('|');
        if (bar < 0) return null;
        using var zip = new ZipArchive(new FileStream(icon[..bar], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        if (zip.GetEntry(icon[(bar + 1)..]) is not { Length: < 2_000_000 } entry) return null;
        using var picture = entry.Open();
        using var bytes = new MemoryStream();
        picture.CopyTo(bytes);
        return bytes.ToArray();
    }

    /// <summary>A real picture, by its first bytes.</summary>
    private static string? Kind(byte[] b) =>
        b.Length > 12 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 ? ".png" : b.Length > 12 && b[0] == 0xFF && b[1] == 0xD8 ? ".jpg" : null;

    /// <summary>Once there are too many, the ones that came first go. Only files with a name this made (40 hex digits), so
    /// nothing else that is in there is ever touched.</summary>
    public static Task TrimIconsAsync() => Task.Run(() =>
    {
        try
        {
            if (!Directory.Exists(IconDir)) return;
            var ours = new DirectoryInfo(IconDir).EnumerateFiles()
                .Where(f => f.Name.Length == 44 && f.Extension is ".jpg" or ".png" && f.Name[..40].All(char.IsAsciiHexDigitLower))
                .OrderByDescending(f => f.CreationTimeUtc).ToList();
            long size = 0;
            foreach (var file in ours)
                if ((size += file.Length) > IconsKept) file.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    });
}
