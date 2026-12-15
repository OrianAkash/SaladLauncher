using System.Runtime.InteropServices;

namespace GameLauncher.Services;

/// <summary>The corner of the game's window the FPS counter sits in.</summary>
public enum FrameCorner { TopLeft, TopRight, BottomLeft, BottomRight }

/// <summary>
/// The FPS counter on screen: a small dark plate with the number and "FPS", in a window of its own that floats
/// over the game. It is a layered window (the plate's soft edge and the text's smoothing blend with the game
/// under it), never takes focus, lets every click through to the game, and stays out of Alt+Tab and the
/// taskbar. Drawn with GDI into a tiny bitmap only when the number changes (twice a second at most), so it
/// costs the game nothing it would notice. Lives on the frame rate thread (FrameRate), which pumps its messages.
/// Type is Bahnschrift SemiBold, like the launcher: the number at 16, "FPS" at 11 in a lighter tone, tracked.
/// </summary>
internal sealed unsafe partial class FrameOverlay : IDisposable
{
    private const string ClassName = "SaladLauncherFrameRate";
    private static bool s_registered;

    public nint Window { get; }
    private nint _memory; // the DC the finished picture is selected into, for UpdateLayeredWindow
    private nint _picture, _oldPicture;
    private int _width, _height;
    private string? _text;
    private double _scale;
    private int _x = int.MinValue, _y = int.MinValue;
    private bool _shown;

    public FrameOverlay(delegate* unmanaged<nint, uint, nint, nint, nint> windowProc)
    {
        var instance = GetModuleHandleW(null);
        if (!s_registered)
        {
            fixed (char* name = ClassName)
            {
                var cls = new WndClassExW
                {
                    Size = (uint)sizeof(WndClassExW),
                    WndProc = windowProc,
                    Instance = instance,
                    ClassName = name,
                };
                if (RegisterClassExW(&cls) == 0 && Marshal.GetLastPInvokeError() != 1410 /* already registered */)
                    throw new System.ComponentModel.Win32Exception();
            }
            s_registered = true;
        }
        Window = CreateWindowExW(WsExLayered | WsExTransparent | WsExTopmost | WsExToolWindow | WsExNoActivate,
                                 ClassName, "Salad Launcher FPS", WsPopup, 0, 0, 1, 1, 0, 0, instance, 0);
        if (Window == 0) throw new System.ComponentModel.Win32Exception();
        _memory = CreateCompatibleDC(0);
    }

    public void Hide()
    {
        if (!_shown) return;
        ShowWindow(Window, SwHide);
        _shown = false;
    }

    /// <summary>Shows <paramref name="fps"/> in a corner of <paramref name="area"/> (the game's client area, in
    /// screen pixels), sized for a display at <paramref name="scale"/> (1 at 100%).</summary>
    public void Show(int fps, Rect area, FrameCorner corner, double scale)
    {
        var text = Math.Clamp(fps, 0, 9999).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var drawn = false;
        if (text != _text || scale != _scale)
        {
            Draw(text, scale);
            (_text, _scale, drawn) = (text, scale, true);
        }

        // Inset from the corner, and inward from the edge it grows from, so 99 to 100 never pushes it off screen.
        var inset = (int)Math.Round(12 * scale);
        var left = corner is FrameCorner.TopLeft or FrameCorner.BottomLeft;
        var top = corner is FrameCorner.TopLeft or FrameCorner.TopRight;
        var x = left ? area.Left + inset : area.Right - inset - _width;
        var y = top ? area.Top + inset : area.Bottom - inset - _height;

        if (drawn || x != _x || y != _y)
        {
            var at = new Point { X = x, Y = y };
            var size = new Size { Cx = _width, Cy = _height };
            var source = new Point();
            var blend = new BlendFunction { BlendOp = 0, SourceConstantAlpha = 255, AlphaFormat = 1 }; // AC_SRC_ALPHA
            UpdateLayeredWindow(Window, 0, &at, &size, _memory, &source, 0, &blend, UlwAlpha);
            (_x, _y) = (x, y);
        }
        if (!_shown)
        {
            ShowWindow(Window, SwShowNoActivate);
            _shown = true;
        }
        // Back on top of the game, which may be topmost itself and come forward when clicked. No change when
        // it already is, so this costs nothing most of the time.
        SetWindowPos(Window, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpNoOwnerZOrder);
    }

    // ---------- Drawing ----------

    // The plate: the launcher's glass tint (#0E1014) at 64%, with a white hairline at 10% inside its edge.
    private const byte PlateR = 0x0E, PlateG = 0x10, PlateB = 0x14;
    private const double PlateAlpha = 0.64, LineAlpha = 0.10;
    /// <summary>"FPS" is drawn this bright (of 255): white at 72%, quieter than the number.</summary>
    private const int LabelTone = 0xB8;

    /// <summary>
    /// Draws the plate for <paramref name="text"/>. GDI smooths text but can't write the alpha a layered window
    /// needs, so the text is first drawn white on black, where how bright each pixel is says how much text covers
    /// it, then the plate and the text are blended into a premultiplied picture from that. The text's inked edges
    /// are measured too, so it sits exactly in the middle of the plate whatever the font's spacing.
    /// </summary>
    private void Draw(string text, double scale)
    {
        var numberFont = Font(16 * scale);
        var labelFont = Font(11 * scale);
        var scratch = CreateCompatibleDC(0);
        try
        {
            // Measure, then draw both on one baseline in a scratch picture with room to spare.
            var old = SelectObject(scratch, numberFont);
            Size number, label;
            GetTextExtentPoint32W(scratch, text, text.Length, &number);
            TextMetric metric;
            GetTextMetricsW(scratch, &metric);
            SelectObject(scratch, labelFont);
            var tracking = (int)Math.Round(11 * scale * 0.08);
            SetTextCharacterExtra(scratch, tracking);
            GetTextExtentPoint32W(scratch, "FPS", 3, &label);

            var gap = (int)Math.Round(5 * scale);
            var room = (int)Math.Ceiling(4 * scale) + 2;
            var w = number.Cx + gap + label.Cx + 2 * room;
            var h = metric.Height + 2 * room;
            var ink = Picture(scratch, w, h, out var inkBits);
            var oldInk = SelectObject(scratch, ink);
            SetBkMode(scratch, 1); // transparent
            SetTextAlign(scratch, TaBaseline);
            var baseline = room + metric.Ascent;
            SelectObject(scratch, numberFont);
            SetTextCharacterExtra(scratch, 0);
            SetTextColor(scratch, 0x00FFFFFF);
            TextOutW(scratch, room, baseline, text, text.Length);
            SelectObject(scratch, labelFont);
            SetTextCharacterExtra(scratch, tracking);
            SetTextColor(scratch, (uint)(LabelTone | LabelTone << 8 | LabelTone << 16));
            TextOutW(scratch, room + number.Cx + gap, baseline, "FPS", 3);
            GdiFlush();

            // Where the ink is.
            int top = h, bottom = -1, left = w, right = -1;
            var px = (uint*)inkBits;
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    if ((px[y * w + x] & 0xFFFFFF) != 0)
                    {
                        if (y < top) top = y;
                        if (y > bottom) bottom = y;
                        if (x < left) left = x;
                        if (x > right) right = x;
                    }
            if (bottom < 0) (top, bottom, left, right) = (0, h - 1, 0, w - 1);

            var padX = (int)Math.Round(8 * scale);
            var padY = (int)Math.Round(6 * scale);
            var inkW = right - left + 1;
            var inkH = bottom - top + 1;
            var width = inkW + 2 * padX;
            var height = inkH + 2 * padY;

            // The finished picture, in place of the last one.
            if (_picture != 0)
            {
                SelectObject(_memory, _oldPicture);
                DeleteObject(_picture);
            }
            _picture = Picture(_memory, width, height, out var bits);
            _oldPicture = SelectObject(_memory, _picture); // the DC's own (stock) bitmap, put back before deleting
            (_width, _height) = (width, height);

            var radius = Math.Round(6 * scale);
            var outPx = (uint*)bits;
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    // The plate: how much of this pixel the rounded rectangle covers, and its hairline.
                    var d = RoundedDistance(x + 0.5, y + 0.5, width, height, radius);
                    var cover = Math.Clamp(0.5 - d, 0, 1);
                    var line = Math.Clamp(1 - Math.Abs(d + 0.5), 0, 1) * cover;
                    var plateA = PlateAlpha * cover;
                    var lineA = LineAlpha * line;
                    // Premultiplied plate: the tint, with the hairline's white over it.
                    var pa = plateA + lineA * (1 - plateA);
                    double pr = PlateR * plateA * (1 - lineA) + 255 * lineA,
                           pg = PlateG * plateA * (1 - lineA) + 255 * lineA,
                           pb = PlateB * plateA * (1 - lineA) + 255 * lineA;

                    // The text (white, as bright as its ink) over the plate.
                    var ix = x - padX + left;
                    var iy = y - padY + top;
                    var t = ix >= 0 && ix < w && iy >= 0 && iy < h ? (px[iy * w + ix] & 0xFF) / 255.0 : 0;
                    var a = t + pa * (1 - t);
                    var r = 255 * t + pr * (1 - t);
                    var g = 255 * t + pg * (1 - t);
                    var b = 255 * t + pb * (1 - t);
                    outPx[y * width + x] = (uint)Math.Round(a * 255) << 24 | (uint)Math.Round(r) << 16
                                           | (uint)Math.Round(g) << 8 | (uint)Math.Round(b);
                }

            SelectObject(scratch, oldInk);
            DeleteObject(ink);
            SelectObject(scratch, old);
        }
        finally
        {
            DeleteDC(scratch);
            DeleteObject(numberFont);
            DeleteObject(labelFont);
        }
    }

    /// <summary>Signed distance from a point to the edge of a rounded rectangle (negative inside).</summary>
    private static double RoundedDistance(double x, double y, int width, int height, double radius)
    {
        var qx = Math.Abs(x - width / 2.0) - (width / 2.0 - radius);
        var qy = Math.Abs(y - height / 2.0) - (height / 2.0 - radius);
        var outside = Math.Sqrt(Math.Pow(Math.Max(qx, 0), 2) + Math.Pow(Math.Max(qy, 0), 2));
        return outside + Math.Min(Math.Max(qx, qy), 0) - radius;
    }

    private static nint Font(double px) =>
        CreateFontW(-(int)Math.Round(px), 0, 0, 0, 600, 0, 0, 0, 1 /* DEFAULT_CHARSET */, 4 /* OUT_TT_PRECIS */, 0,
                    4 /* ANTIALIASED_QUALITY: grey smoothing, no ClearType colors */, 0, "Bahnschrift SemiBold");

    /// <summary>A top down 32 bit picture, cleared to transparent black.</summary>
    private static nint Picture(nint dc, int width, int height, out void* bits)
    {
        var info = new BitmapInfoHeader
        {
            Size = 40, // BITMAPINFOHEADER alone: the color table room after it is not part of the header
            Width = width,
            Height = -height,
            Planes = 1,
            BitCount = 32,
        };
        void* b;
        var bitmap = CreateDIBSection(dc, &info, 0, &b, 0, 0);
        bits = b;
        if (b != null) NativeMemory.Clear(b, (nuint)(width * height * 4));
        return bitmap;
    }

    public void Dispose()
    {
        if (_memory != 0)
        {
            if (_oldPicture != 0) SelectObject(_memory, _oldPicture);
            DeleteDC(_memory);
            _memory = 0;
        }
        if (_picture != 0) DeleteObject(_picture);
        _picture = 0;
        if (Window != 0) DestroyWindow(Window);
    }

    // ---------- Windows (winuser.h, wingdi.h) ----------

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Size { public int Cx, Cy; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlendFunction { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ClrUsed, ClrImportant;
        public fixed uint Colors[4]; // room for the color table BITMAPINFO may carry; unused at 32 bit
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TextMetric
    {
        public int Height, Ascent, Descent, InternalLeading, ExternalLeading, AveCharWidth, MaxCharWidth, Weight, Overhang,
                   DigitizedAspectX, DigitizedAspectY;
        public ushort FirstChar, LastChar, DefaultChar, BreakChar;
        public byte Italic, Underlined, StruckOut, PitchAndFamily, CharSet;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WndClassExW
    {
        public uint Size, Style;
        public delegate* unmanaged<nint, uint, nint, nint, nint> WndProc;
        public int ClsExtra, WndExtra;
        public nint Instance, Icon, Cursor, Background;
        public char* MenuName, ClassName;
        public nint IconSmall;
    }

    private const uint WsPopup = 0x80000000;
    private const uint WsExLayered = 0x00080000, WsExTransparent = 0x00000020, WsExTopmost = 0x00000008,
                       WsExToolWindow = 0x00000080, WsExNoActivate = 0x08000000;
    private const int SwHide = 0, SwShowNoActivate = 4;
    private const uint SwpNoSize = 0x1, SwpNoMove = 0x2, SwpNoActivate = 0x10, SwpNoOwnerZOrder = 0x200;
    private static readonly nint HwndTopmost = -1;
    private const uint UlwAlpha = 2;
    private const uint TaBaseline = 24;

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string? name);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial ushort RegisterClassExW(WndClassExW* cls);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint CreateWindowExW(uint exStyle, string className, string title, uint style, int x, int y,
                                                int width, int height, nint parent, nint menu, nint instance, nint param);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint window, int command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint after, int x, int y, int cx, int cy, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UpdateLayeredWindow(nint window, nint screen, Point* at, Size* size, nint source,
                                                    Point* sourceAt, uint key, BlendFunction* blend, uint flags);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleDC(nint dc);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(nint dc);

    [LibraryImport("gdi32.dll")]
    private static partial nint SelectObject(nint dc, nint obj);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint obj);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateDIBSection(nint dc, BitmapInfoHeader* info, uint usage, void** bits, nint section, uint offset);

    [LibraryImport("gdi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateFontW(int height, int width, int escapement, int orientation, int weight, uint italic,
                                            uint underline, uint strikeOut, uint charSet, uint outPrecision, uint clipPrecision,
                                            uint quality, uint pitchAndFamily, string face);

    [LibraryImport("gdi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTextExtentPoint32W(nint dc, string text, int length, Size* size);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTextMetricsW(nint dc, TextMetric* metric);

    [LibraryImport("gdi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TextOutW(nint dc, int x, int y, string text, int length);

    [LibraryImport("gdi32.dll")]
    private static partial int SetBkMode(nint dc, int mode);

    [LibraryImport("gdi32.dll")]
    private static partial uint SetTextColor(nint dc, uint color);

    [LibraryImport("gdi32.dll")]
    private static partial uint SetTextAlign(nint dc, uint align);

    [LibraryImport("gdi32.dll")]
    private static partial int SetTextCharacterExtra(nint dc, int extra);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GdiFlush();
}
