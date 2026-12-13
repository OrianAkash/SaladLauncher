using Windows.UI;

namespace GameLauncher.Services;

/// <summary>
/// Play's colors for a game, made from the main color of its cover (the same color the glass behind is
/// washed with). Worked out in OKLCH, where lightness and chroma can be set on their own:
/// - Same hue as the wash, so the button and the glass are one family (a monochrome harmony), but much
///   lighter, so Play stands out from the darker glass by value, not by a clashing hue.
/// - Chroma kept moderate and pulled back into what a screen can show, so no color glares.
/// - A grey cover gives a soft near white Play rather than a muddy one.
/// - The label is a deep shade of the same hue, checked against the fill: at least 4.5 to 1 (WCAG AA for
///   body text) in every state, made darker or the fill lighter until it is.
/// </summary>
public static class PlayColor
{
    public readonly record struct Set(Color Fill, Color Hover, Color Pressed, Color Text);

    private const double MinContrast = 4.5;

    public static Set For(uint argb)
    {
        var (l, c, h) = ToOklch((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        bool grey = c < 0.035;
        double fillL = grey ? 0.9 : 0.8, fillC = grey ? 0.008 : Math.Clamp(c, 0.09, 0.15);
        double textL = 0.2, textC = grey ? 0.01 : Math.Min(0.035, fillC * 0.3);

        Set set;
        while (true)
        {
            set = new Set(
                FromOklch(fillL, fillC, h),
                FromOklch(Math.Min(fillL + 0.05, 0.96), fillC * 0.92, h),
                FromOklch(fillL - 0.07, fillC, h),
                FromOklch(textL, textC, h));
            if (Contrast(set.Text, set.Pressed) >= MinContrast) return set; // the darkest fill is the hardest case
            if (textL > 0.1) textL -= 0.03;
            else if (fillL < 0.92) fillL += 0.02;
            else return set with { Text = Color.FromArgb(255, 0, 0, 0) };
        }
    }

    /// <summary>WCAG contrast ratio between two colors (1 to 21).</summary>
    public static double Contrast(Color a, Color b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(Color c) => 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);

    private static double Linear(byte v)
    {
        var s = v / 255.0;
        return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
    }

    private static byte Gamma(double v)
    {
        var s = v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055;
        return (byte)Math.Round(Math.Clamp(s, 0, 1) * 255);
    }

    // ---------- OKLab (Björn Ottosson) ----------

    private static (double L, double C, double H) ToOklch(byte r8, byte g8, byte b8)
    {
        double r = Linear(r8), g = Linear(g8), b = Linear(b8);
        double l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        double m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        double s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        double L = 0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s;
        double A = 1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s;
        double B = 0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s;
        return (L, Math.Sqrt(A * A + B * B), Math.Atan2(B, A));
    }

    /// <summary>The color, with chroma reduced until the screen can show it (hue and lightness kept).</summary>
    private static Color FromOklch(double L, double C, double H)
    {
        for (var tries = 0; ; tries++)
        {
            var (r, g, b) = Rgb(L, C * Math.Cos(H), C * Math.Sin(H));
            const double e = 0.0005;
            if ((r >= -e && r <= 1 + e && g >= -e && g <= 1 + e && b >= -e && b <= 1 + e) || tries > 40)
                return Color.FromArgb(255, Gamma(r), Gamma(g), Gamma(b));
            C *= 0.94;
        }
    }

    private static (double R, double G, double B) Rgb(double L, double A, double B)
    {
        double l = L + 0.3963377774 * A + 0.2158037573 * B;
        double m = L - 0.1055613458 * A - 0.0638541728 * B;
        double s = L - 0.0894841775 * A - 1.2914855480 * B;
        (l, m, s) = (l * l * l, m * m * m, s * s * s);
        return (4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s,
                -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s,
                -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s);
    }
}
