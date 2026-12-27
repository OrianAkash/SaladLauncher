using System.Runtime.InteropServices;
using Microsoft.Graphics.DirectX;
using Microsoft.UI.Composition;

namespace GameLauncher.Services;

/// <summary>
/// One picture as wide as the screen, for console mode's backgrounds. ConsoleView.Memory.cs says why they aren't WinUI's own
/// pictures: those are made on the graphics card by one Direct3D device and drawn by another, and Windows' count of the
/// card's memory goes wrong with that. This one is made by Direct3D's software device, so it is in the computer's own
/// memory, and the compositor makes the only copy of it that is on the card.
/// Filled on any thread, shown and let go of on the UI thread.
/// </summary>
internal sealed unsafe partial class ScreenPicture(int width, int height) : IDisposable
{
    private static readonly Lock Making = new();
    private static nint _device, _context;
    private static CompositionGraphicsDevice? _graphics;

    private nint _filled; // the pixels, until it is shown for the first time
    private CompositionDrawingSurface? _surface;

    public int Width { get; } = width;
    public int Height { get; } = height;

    /// <summary>How much of the height it really has: a picture that ends further up the screen takes less memory.</summary>
    public int Rows { get; private set; }

    /// <summary>Takes a copy of the pixels, 4 bytes each, blue first. False when Direct3D can't.</summary>
    public bool Fill(nint pixels, int rows)
    {
        lock (Making)
            if (_device == 0 && !MakeDevice()) return false;
        Rows = rows;
        // Blue first, one sample, never changed again, to be read from
        var kind = stackalloc uint[] { (uint)Width, (uint)rows, 1, 1, 87, 1, 0, 1, 8, 0, 0 };
        var data = stackalloc nint[] { pixels, Width * 4 };
        nint texture;
        if (((delegate* unmanaged[Stdcall]<nint, uint*, nint*, nint*, int>)Slot(_device, 5))(_device, kind, data, &texture) < 0) return false; // CreateTexture2D
        _filled = texture;
        return true;
    }

    /// <summary>Shows it with this brush, instead of what was there. Quick: the pixels are copied on the software device's own
    /// threads.</summary>
    public void ShowWith(CompositionSurfaceBrush brush)
    {
        if (_filled != 0)
        {
            try
            {
                _graphics ??= MakeGraphics(brush.Compositor);
                _surface = _graphics.CreateDrawingSurface(new(Width, Rows), DirectXPixelFormat.B8G8R8A8UIntNormalized, DirectXAlphaMode.Ignore);
                Draw(_surface);
            }
            catch (Exception) // no picture then: the page's dark shows
            {
                _surface?.Dispose();
                _surface = null;
            }
            Forget();
        }
        brush.Surface = _surface;
    }

    public void Dispose()
    {
        Forget();
        _surface?.Dispose();
        _surface = null;
    }

    private void Forget()
    {
        if (_filled != 0) Marshal.Release(_filled);
        _filled = 0;
    }

    private void Draw(CompositionDrawingSurface surface)
    {
        var id = new Guid("2d6355c2-ad57-4eae-92e4-4c3eff65d578"); // ICompositionDrawingSurfaceInterop
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(((WinRT.IWinRTObject)surface).NativeObject.ThisPtr, in id, out var interop));
        try
        {
            var kind = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c"); // ID3D11Texture2D
            nint texture;
            var at = stackalloc int[2]; // where in the texture it goes
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, int*, Guid*, nint*, int*, int>)Slot(interop, 3))(
                interop, null, &kind, &texture, at)); // BeginDraw
            ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, uint, nint, uint, int*, void>)Slot(_context, 46))(
                _context, texture, 0, (uint)at[0], (uint)at[1], 0, _filled, 0, null); // CopySubresourceRegion
            Marshal.Release(texture);
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, int>)Slot(interop, 4))(interop)); // EndDraw
        }
        finally { Marshal.Release(interop); }
    }

    private static bool MakeDevice()
    {
        var levels = stackalloc uint[] { 0xb100, 0xb000, 0xa100, 0xa000 };
        nint device, context;
        if (D3D11CreateDevice(0, 5 /* the software one */, 0, 0x20 /* for the compositor */, levels, 4, 7, &device, null, &context) < 0) return false;
        (_device, _context) = (device, context);
        return true;
    }

    private static CompositionGraphicsDevice MakeGraphics(Compositor compositor)
    {
        var id = new Guid("fab19398-6d19-4d8a-b752-8f096c396069"); // ICompositorInterop
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(((WinRT.IWinRTObject)compositor).NativeObject.ThisPtr, in id, out var interop));
        nint graphics;
        var made = ((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(interop, 3))(interop, _device, &graphics); // CreateGraphicsDevice
        Marshal.Release(interop);
        Marshal.ThrowExceptionForHR(made);
        try { return CompositionGraphicsDevice.FromAbi(graphics); }
        finally { Marshal.Release(graphics); }
    }

    private static void* Slot(nint instance, int index) => (*(void***)instance)[index];

    [LibraryImport("d3d11.dll")]
    private static partial int D3D11CreateDevice(nint adapter, int kind, nint software, uint flags, uint* levels, uint count, uint version,
                                                 nint* device, uint* level, nint* context);
}
