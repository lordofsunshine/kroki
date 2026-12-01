using System.Globalization;
using System.Text.RegularExpressions;

namespace Kroki.Core;

public static class ShapePalette
{
    private static readonly Regex HexPattern = new("^#(?:[0-9A-F]{6}|[0-9A-F]{8})$", RegexOptions.CultureInvariant);

    private static readonly (byte R, byte G, byte B) Ink = (0x24, 0x22, 0x1F);
    private static readonly (byte R, byte G, byte B) Muted = (0x8C, 0x87, 0x80);
    private static readonly (byte R, byte G, byte B) Line = (0xC9, 0xC0, 0xB5);
    private static readonly (byte R, byte G, byte B) Edge = (0xE2, 0xD9, 0xCE);
    private static readonly (byte R, byte G, byte B) Tile = (0xEF, 0xE8, 0xDF);
    private static readonly (byte R, byte G, byte B) Paper = (0xFB, 0xF7, 0xF1);
    private static readonly (byte R, byte G, byte B) Lime = (0xC9, 0xF5, 0x3B);
    private static readonly (byte R, byte G, byte B) LimeSoft = (0xF0, 0xF7, 0xD6);
    private static readonly (byte R, byte G, byte B) Coral = (0xFF, 0x5C, 0x38);
    private static readonly (byte R, byte G, byte B) CoralSoft = (0xF9, 0xE2, 0xDA);

    public static string Normalize(string? value)
    {
        string text = (value ?? "").Trim().ToUpperInvariant();
        if (!HexPattern.IsMatch(text))
            return "";

        string alpha = text.Length == 9 ? text.Substring(1, 2) : "";
        int offset = text.Length == 9 ? 3 : 1;
        byte red = Byte(text.Substring(offset, 2));
        byte green = Byte(text.Substring(offset + 2, 2));
        byte blue = Byte(text.Substring(offset + 4, 2));

        var target = Map(red, green, blue);
        string body = string.Create(CultureInfo.InvariantCulture,
            $"#{target.R:X2}{target.G:X2}{target.B:X2}");
        return alpha.Length == 0 ? body : "#" + alpha + body.Substring(1);
    }

    private static byte Byte(string value) => byte.Parse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private static (byte R, byte G, byte B) Map(byte red, byte green, byte blue)
    {
        double r = red / 255.0;
        double g = green / 255.0;
        double b = blue / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double lightness = (max + min) / 2;
        double delta = max - min;
        double saturation = delta < 0.0001 ? 0 : delta / (1 - Math.Abs(2 * lightness - 1));
        double hue = 0;
        if (delta > 0.0001)
        {
            if (max == r)
                hue = 60 * (((g - b) / delta) % 6);
            else if (max == g)
                hue = 60 * ((b - r) / delta + 2);
            else
                hue = 60 * ((r - g) / delta + 4);
        }
        if (hue < 0)
            hue += 360;

        if (saturation >= 0.32)
        {
            if (hue >= 62 && hue <= 168)
                return lightness >= 0.8 ? LimeSoft : Lime;
            if (hue <= 18 || hue >= 344)
                return lightness >= 0.82 ? CoralSoft : Coral;
        }

        return Ramp(lightness);
    }

    private static (byte R, byte G, byte B) Ramp(double lightness)
    {
        if (lightness >= 0.945)
            return Paper;
        if (lightness >= 0.83)
            return Tile;
        if (lightness >= 0.67)
            return Edge;
        if (lightness >= 0.47)
            return Line;
        if (lightness >= 0.24)
            return Muted;
        return Ink;
    }
}
