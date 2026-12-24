using System.Runtime.InteropServices;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace GameLauncher.Services;

/// <summary>
/// A picture larger than the screen, shrunk to the screen's size with Windows' high quality cubic filter, for console
/// mode's backgrounds. A BitmapImage asked for a smaller size shrinks with a softer one: a 4K picture on a 1440p
/// screen lost about a sixth of its fine detail that way, which showed as soft. The result goes to the BitmapImage as
/// a JPEG of exactly that size (quality 97, full color detail), held in memory, which it shows pixel for pixel.
/// Whatever this doesn't do (a picture no larger than the screen, a photo stored turned, one with see through parts,
/// one it can't read) the BitmapImage loads itself, as before.
/// </summary>
internal static partial class SharpPicture
{
    // Two at a time, so going along the row past several big pictures doesn't hold many full size copies at once.
    private static readonly SemaphoreSlim Turns = new(2);

    /// <summary>The picture at <paramref name="width"/> pixels wide, to give to BitmapImage.SetSourceAsync. Null when
    /// shrinking it here has nothing to add.</summary>
    public static Task<InMemoryRandomAccessStream?> ShrinkAsync(string path, int width) => Task.Run(async () =>
    {
        await Turns.WaitAsync().ConfigureAwait(false);
        SoftwareBitmap? picture;
        try { picture = Shrink(path, width); }
        finally { Turns.Release(); }
        if (picture is null) return null;
        var stream = new InMemoryRandomAccessStream();
        try
        {
            var options = new BitmapPropertySet
            {
                ["ImageQuality"] = new BitmapTypedValue(0.97f, Windows.Foundation.PropertyType.Single),
                ["JpegYCrCbSubsampling"] = new BitmapTypedValue((byte)3, Windows.Foundation.PropertyType.UInt8), // 4:4:4
            };
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream, options);
            encoder.SetSoftwareBitmap(picture);
            await encoder.FlushAsync();
            stream.Seek(0);
            return stream;
        }
        catch (Exception)
        {
            stream.Dispose();
            return null;
        }
        finally { picture.Dispose(); } // its pixels go now, not at some later collection
    });

    /// <summary>The picture at <paramref name="width"/> wide, or null.</summary>
    private static unsafe SoftwareBitmap? Shrink(string path, int width)
    {
        var com = CoInitializeEx(0, 0); // this thread in the multithreaded apartment, as the pool's threads are
        nint factory = 0, decoder = 0, frame = 0, reader = 0, converter = 0, scaler = 0;
        try
        {
            var clsid = new Guid("317d06e8-5f24-433d-bdf7-79ce68d8abc2"); // WICImagingFactory2
            var iid = new Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70"); // IWICImagingFactory
            if (CoCreateInstance(clsid, 0, 1, iid, out factory) < 0) return null;
            fixed (char* file = path)
                if (((delegate* unmanaged[Stdcall]<nint, char*, Guid*, uint, int, nint*, int>)Slot(factory, 3))(
                        factory, file, null, 0x80000000, 0, &decoder) < 0) return null; // CreateDecoderFromFilename, to read
            if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(decoder, 13))(decoder, 0, &frame) < 0) return null;

            uint sourceWidth, sourceHeight;
            if (((delegate* unmanaged[Stdcall]<nint, uint*, uint*, int>)Slot(frame, 3))(frame, &sourceWidth, &sourceHeight) < 0
                || sourceHeight == 0 || sourceWidth <= width * 1.02) return null; // not larger: nothing to shrink

            // A photo stored turned (its orientation tag) is turned by the BitmapImage; this would show it on its side.
            if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(frame, 8))(frame, &reader) >= 0)
            {
                var value = stackalloc byte[24]; // PROPVARIANT
                new Span<byte>(value, 24).Clear();
                fixed (char* name = "System.Photo.Orientation")
                    if (((delegate* unmanaged[Stdcall]<nint, char*, byte*, int>)Slot(reader, 5))(reader, name, value) >= 0)
                    {
                        var turned = *(ushort*)value == 18 && *(ushort*)(value + 8) != 1; // VT_UI2, not "as stored"
                        PropVariantClear(value);
                        if (turned) return null;
                    }
            }

            var height = Math.Max(1, (int)Math.Round(sourceHeight * (double)width / sourceWidth));
            var bgra = new Guid("6fddc324-4e03-4bfe-b185-3d77768dc90f"); // 32bppBGRA
            if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(factory, 10))(factory, &converter) < 0
                || ((delegate* unmanaged[Stdcall]<nint, nint, Guid*, int, nint, double, int, int>)Slot(converter, 8))(
                    converter, frame, &bgra, 0, 0, 0, 0) < 0) return null;
            if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(factory, 11))(factory, &scaler) < 0
                || ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, int, int>)Slot(scaler, 8))(
                    scaler, converter, (uint)width, (uint)height, 4) < 0) return null; // high quality cubic

            // Straight into a SoftwareBitmap's own memory, which goes as soon as it is encoded: a 15 MB array each
            // time stayed until a collection came round, which took a slideshow's memory up by over a hundred MB.
            var picture = new SoftwareBitmap(BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Ignore);
            var filled = false;
            try
            {
                using var buffer = picture.LockBuffer(BitmapBufferAccessMode.Write);
                using var reference = buffer.CreateReference();
                var byteAccess = new Guid("5b0d3235-4dba-4d44-865e-8f1d0e4fd04d"); // IMemoryBufferByteAccess
                if (Marshal.QueryInterface(((WinRT.IWinRTObject)reference).NativeObject.ThisPtr, in byteAccess, out var bytes) < 0)
                    return null;
                byte* data;
                uint capacity;
                try
                {
                    if (((delegate* unmanaged[Stdcall]<nint, byte**, uint*, int>)Slot(bytes, 3))(bytes, &data, &capacity) < 0)
                        return null;
                }
                finally { Marshal.Release(bytes); }
                var plane = buffer.GetPlaneDescription(0);
                var first = data + plane.StartIndex;
                if (plane.Width != width || plane.Height != height
                    || ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, byte*, int>)Slot(scaler, 7))(
                        scaler, 0, (uint)plane.Stride, capacity - (uint)plane.StartIndex, first) < 0) return null;
                for (var y = 0; y < height; y++)
                {
                    var row = first + y * plane.Stride;
                    for (var x = 3; x < width * 4; x += 4)
                        if (row[x] != 255) return null; // see through parts: a JPEG can't keep them
                }
                filled = true;
                return picture;
            }
            finally
            {
                if (!filled) picture.Dispose();
            }
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            Release(scaler);
            Release(converter);
            Release(reader);
            Release(frame);
            Release(decoder);
            Release(factory);
            if (com >= 0) CoUninitialize();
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
