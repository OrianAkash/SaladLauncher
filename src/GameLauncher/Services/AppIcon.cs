using System.Runtime.InteropServices;

namespace GameLauncher.Services;

/// <summary>
/// An app's icon as the taskbar shows it, for a program file as well as for an app from the Store (StoreApps), whose program
/// may have none of its own. Asked for several at once, Windows answers "not yet" for some, so those are asked for again.
/// </summary>
internal static unsafe partial class AppIcon
{
    private static readonly Guid ImageFactory = new("bcc18b79-ba16-442f-80c4-8a59c30c463b"); // IShellItemImageFactory

    /// <summary>Its pixels, the way a WriteableBitmap takes them (blue, green, red, alpha, premultiplied), or null when Windows has
    /// none. Takes a tenth of a second the first time, so not on the window's thread.</summary>
    /// <param name="app">A program file, or a Store app's id.</param>
    /// <param name="size">Width and height in pixels.</param>
    public static byte[]? Read(string app, int size)
    {
        const int NotYet = unchecked((int)0x8000000A); // E_PENDING
        nint bitmap = 0;
        var result = SHCreateItemFromParsingName(app, 0, ImageFactory, out var item);
        if (result >= 0)
        {
            // SIZE is passed as one value of 8 bytes: the width, then the height.
            var image = (delegate* unmanaged[Stdcall]<nint, long, uint, nint*, int>)(*(void***)item)[3];
            for (var tries = 0; (result = image(item, (uint)size | ((long)size << 32), 4 /* SIIGBF_ICONONLY */, &bitmap)) == NotYet && tries < 40; tries++) Thread.Sleep(50);
            Marshal.Release(item);
        }
        if (result < 0)
        {
            App.Note($"no icon for {app}: {result:x8}");
            return null;
        }

        var pixels = new byte[size * size * 4];
        var screen = GetDC(0);
        try
        {
            var header = stackalloc int[10]; // BITMAPINFOHEADER: from the top down, 32 bits for a pixel
            (header[0], header[1], header[2], header[3]) = (40, size, -size, 1 | (32 << 16));
            fixed (byte* to = pixels)
                if (GetDIBits(screen, bitmap, 0, (uint)size, to, header, 0) != size) return null;
        }
        finally
        {
            _ = ReleaseDC(0, screen);
            DeleteObject(bitmap);
        }
        Premultiply(pixels);
        return pixels;
    }

    /// <summary>Windows gives most icons with their colors as they are, which would leave a bright edge around them. Some come
    /// premultiplied already: in those no color is above its alpha.</summary>
    private static void Premultiply(byte[] pixels)
    {
        var plain = false;
        for (var i = 0; i < pixels.Length && !plain; i += 4)
            plain = Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2])) > pixels[i + 3];
        if (!plain) return;
        for (var i = 0; i < pixels.Length; i += 4)
            for (var c = 0; c < 3; c++)
                pixels[i + c] = (byte)(pixels[i + c] * pixels[i + 3] / 255);
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHCreateItemFromParsingName(string name, nint context, in Guid face, out nint item);

    [LibraryImport("user32.dll")]
    private static partial nint GetDC(nint window);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(nint window, nint dc);

    [LibraryImport("gdi32.dll")]
    private static partial int GetDIBits(nint dc, nint bitmap, uint first, uint lines, byte* bits, int* header, uint usage);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint handle);
}
