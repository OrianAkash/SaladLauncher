using System.Runtime.InteropServices;

namespace GameLauncher.Services;

/// <summary>
/// Draws console mode's backgrounds: a picture file, at exactly the screen's size and as it is shown there. Scaled with
/// Windows' high quality cubic filter: the softer one a BitmapImage uses lost about a sixth of a 4K picture's fine detail
/// on a 1440p screen.
/// - A picture fills the screen, cut where its shape is another one. One with black film bars is enlarged until they are
///   off the screen.
/// - A banner much wider than the screen spans its width at the top, at its own shape: filling the height would blow it up
///   past its pixels and cut most of it away. Below it is the color of the page.
/// </summary>
internal static partial class SharpPicture
{
    // Two at a time, so going along the row past several big pictures doesn't hold many full size copies at once.
    private static readonly SemaphoreSlim Turns = new(2);

    /// <param name="scene">Never a banner, whatever its shape.</param>
    /// <param name="bars">Its film bars: how much of its height each takes.</param>
    /// <param name="under">The page's color, blue first.</param>
    /// <param name="wanted">Asked once it is this picture's turn: false when another is to be shown by now.</param>
    /// <returns>How far down the screen the picture goes (1: all of it), or null when it can't be read or isn't wanted.</returns>
    public static Task<double?> DrawAsync(string path, ScreenPicture to, bool scene, double bars, uint under, Func<bool> wanted) => Task.Run(async () =>
    {
        await Turns.WaitAsync().ConfigureAwait(false);
        try { return wanted() ? DrawOnto(to, path, scene, bars, under) : null; }
        finally { Turns.Release(); }
    });

    private static unsafe double? DrawOnto(ScreenPicture to, string path, bool scene, double bars, uint under)
    {
        var pixels = NativeMemory.Alloc((nuint)to.Width * (nuint)to.Height * 4);
        try { return Draw(path, (nint)pixels, to.Width, to.Height, scene, bars, under) is { } rows && to.Fill((nint)pixels, rows) ? (double)rows / to.Height : null; }
        finally { NativeMemory.Free(pixels); }
    }

    /// <summary>Returns how many rows it filled, from the top.</summary>
    private static unsafe int? Draw(string path, nint pixels, int width, int height, bool scene, double bars, uint under)
    {
        var com = CoInitializeEx(0, 0); // this thread in the multithreaded apartment, as the pool's threads are
        nint factory = 0, decoder = 0, frame = 0, whole = 0, turner = 0, converter = 0, scaler = 0;
        try
        {
            var clsid = new Guid("317d06e8-5f24-433d-bdf7-79ce68d8abc2"); // WICImagingFactory2
            var iid = new Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70"); // IWICImagingFactory
            if (CoCreateInstance(clsid, 0, 1, iid, out factory) < 0) return null;
            fixed (char* file = path)
                if (((delegate* unmanaged[Stdcall]<nint, char*, Guid*, uint, int, nint*, int>)Slot(factory, 3))(
                        factory, file, null, 0x80000000, 0, &decoder) < 0) return null; // CreateDecoderFromFilename, to read
            if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(decoder, 13))(decoder, 0, &frame) < 0) return null;
            var picture = frame;

            // A photo stored turned (its orientation tag) is turned upright.
            if (Turned(frame) is var turn and not 0)
            {
                // From a copy in memory: turning reads the picture in columns, and a file would be decoded for each.
                if (((delegate* unmanaged[Stdcall]<nint, nint, int, nint*, int>)Slot(factory, 18))(factory, frame, 2, &whole) < 0
                    || ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(factory, 13))(factory, &turner) < 0
                    || ((delegate* unmanaged[Stdcall]<nint, nint, int, int>)Slot(turner, 8))(turner, whole, turn) < 0) return null;
                picture = turner;
            }

            uint w, h;
            if (((delegate* unmanaged[Stdcall]<nint, uint*, uint*, int>)Slot(picture, 3))(picture, &w, &h) < 0 || w == 0 || h == 0) return null;
            var wide = !scene && (double)w * height >= (double)h * width * 1.15; // a screen shaped picture fills
            var fills = wide ? (double)width / w : Math.Max((double)width / w, (double)height / h);
            var scale = wide || !scene ? fills : Math.Max(fills, height / (h * (1 - 2 * bars))); // past its film bars
            var fullWidth = Math.Max(width, (int)Math.Round(w * scale));
            var fullHeight = Math.Max(wide ? 1 : height, (int)Math.Round(h * scale));

            var pbgra = new Guid("6fddc324-4e03-4bfe-b185-3d77768dc910"); // 32bppPBGRA
            if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(factory, 10))(factory, &converter) < 0
                || ((delegate* unmanaged[Stdcall]<nint, nint, Guid*, int, nint, double, int, int>)Slot(converter, 8))(
                    converter, picture, &pbgra, 0, 0, 0, 0) < 0) return null;
            var source = converter;
            if (fullWidth != w || fullHeight != h)
            {
                if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(factory, 11))(factory, &scaler) < 0
                    || ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, int, int>)Slot(scaler, 8))(
                        scaler, converter, (uint)fullWidth, (uint)fullHeight, 4) < 0) return null; // high quality cubic
                source = scaler;
            }

            // The part that is on the screen: from the top left, and what the film bars enlarged it by goes all around.
            var rows = Math.Min(height, fullHeight);
            var part = stackalloc int[] { Math.Min((int)(w * (scale - fills) / 2), fullWidth - width), Math.Min((int)(h * (scale - fills) / 2), fullHeight - rows), width, rows };
            var stride = (uint)width * 4;
            if (((delegate* unmanaged[Stdcall]<nint, int*, uint, uint, byte*, int>)Slot(source, 7))(
                    source, part, stride, stride * (uint)rows, (byte*)pixels) < 0) return null;

            for (var y = 0; y < rows; y++)
            {
                var row = new Span<uint>((uint*)pixels + (long)y * width, width);
                foreach (ref var p in row)
                    if (p < 0xFF000000) p = Over(p, under); // see through: the page shows
            }
            return rows;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            foreach (var one in new[] { scaler, converter, turner, whole, frame, decoder, factory }) Release(one);
            if (com >= 0) CoUninitialize();
        }
    }

    private static uint Over(uint p, uint under)
    {
        var rest = 255 - (p >> 24);
        uint Part(int shift) => Math.Min(255, ((p >> shift) & 255) + (((under >> shift) & 255) * rest + 127) / 255) << shift;
        return 0xFF000000 | Part(0) | Part(8) | Part(16);
    }

    /// <summary>How the picture has to be turned to stand upright (WICBitmapTransformOptions).</summary>
    private static unsafe int Turned(nint frame)
    {
        nint reader = 0;
        var value = stackalloc byte[24]; // PROPVARIANT
        new Span<byte>(value, 24).Clear();
        try
        {
            if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(frame, 8))(frame, &reader) < 0) return 0;
            fixed (char* name = "System.Photo.Orientation")
                if (((delegate* unmanaged[Stdcall]<nint, char*, byte*, int>)Slot(reader, 5))(reader, name, value) < 0
                    || *(ushort*)value != 18 /* VT_UI2 */) return 0;
            const int Quarter = 1, Half = 2, ThreeQuarters = 3, Mirror = 8, Flip = 16;
            return *(ushort*)(value + 8) switch
            {
                2 => Mirror, 3 => Half, 4 => Flip, 5 => ThreeQuarters | Mirror, 6 => Quarter, 7 => Quarter | Mirror, 8 => ThreeQuarters, _ => 0,
            };
        }
        finally
        {
            PropVariantClear(value);
            Release(reader);
        }
    }

    private static unsafe void* Slot(nint instance, int index) => (*(void***)instance)[index];

    private static unsafe void Release(nint instance)
    {
        if (instance != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(instance, 2))(instance);
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, uint model);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance);

    [LibraryImport("ole32.dll")]
    private static unsafe partial int PropVariantClear(byte* value);
}
