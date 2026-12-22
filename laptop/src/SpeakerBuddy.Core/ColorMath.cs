using System.Globalization;

namespace SpeakerBuddy.Core;

/// <summary>The measures a colour from the settings file must pass (#11); colours are 0xRRGGBB.</summary>
public static class ColorMath
{
    /// <summary>Reads <c>#RRGGBB</c>, hex digits in any case.</summary>
    public static bool TryParse(string text, out int rgb)
    {
        ArgumentNullException.ThrowIfNull(text);
        rgb = 0;
        // The digits are checked here: int.TryParse also takes NUL characters at the end
        return text.Length == 7 && text[0] == '#' && text.Skip(1).All(char.IsAsciiHexDigit)
            && int.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out rgb);
    }

    /// <summary>
    /// The colour the timer draws its digits in on this background: black or white, by the integer
    /// rule of tc_contrast_color (firmware/components/timer_core/view.c). Both must stay the same.
    /// </summary>
    public static int DigitColor(int background)
    {
        var (r, g, b) = Channels(background);
        return ((299 * r) + (587 * g) + (114 * b)) / 1000 >= 128 ? 0x000000 : 0xFFFFFF;
    }

    /// <summary>WCAG contrast ratio of two colours, 1 to 21.</summary>
    public static double Contrast(int one, int other)
    {
        var (a, b) = (Xyz(one).Y, Xyz(other).Y);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    /// <summary>How different two colours look: CIE76, the distance in Lab with the D65 white point.</summary>
    public static double Distance(int one, int other)
    {
        var (a, b) = (Lab(one), Lab(other));
        return Math.Sqrt(Math.Pow(a.L - b.L, 2) + Math.Pow(a.A - b.A, 2) + Math.Pow(a.B - b.B, 2));
    }

    private static (int R, int G, int B) Channels(int rgb) => ((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);

    private static (double X, double Y, double Z) Xyz(int rgb)
    {
        var (red, green, blue) = Channels(rgb);
        var (r, g, b) = (Linear(red), Linear(green), Linear(blue));
        return ((0.4124 * r) + (0.3576 * g) + (0.1805 * b),
                (0.2126 * r) + (0.7152 * g) + (0.0722 * b),
                (0.0193 * r) + (0.1192 * g) + (0.9505 * b));
    }

    // sRGB to linear light
    private static double Linear(int channel)
    {
        var c = channel / 255.0;
        return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }

    private static (double L, double A, double B) Lab(int rgb)
    {
        var (x, y, z) = Xyz(rgb);
        var (fx, fy, fz) = (F(x / 0.9505), F(y), F(z / 1.089));
        return ((116 * fy) - 16, 500 * (fx - fy), 200 * (fy - fz));

        static double F(double t) => t > 216.0 / 24389 ? Math.Cbrt(t) : ((24389.0 / 27 * t) + 16) / 116;
    }
}
