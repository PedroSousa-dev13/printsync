using System.Drawing;
using System.Globalization;

namespace PrintSync.Services.Editor;

/// <summary>
/// Unambiguous color parser: #RRGGBB (alpha = 255) and #AARRGGBB (explicit alpha in the top byte),
/// with or without the leading '#'. Invalid values fall back safely without throwing.
/// </summary>
public static class ColorParser
{
    public static readonly Color DefaultColor = Color.FromArgb(0xE8, 0xD8, 0xA6);

    public static bool TryParse(string? hex, out Color color)
    {
        color = Color.Transparent;
        if (string.IsNullOrWhiteSpace(hex)) return false;

        string s = hex.Trim();
        if (s.StartsWith('#')) s = s[1..];
        else if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];

        if (s.Length == 6)
        {
            if (!uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb)) return false;
            color = Color.FromArgb(255, (int)((rgb >> 16) & 0xFF), (int)((rgb >> 8) & 0xFF), (int)(rgb & 0xFF));
            return true;
        }

        if (s.Length == 8)
        {
            if (!uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint argb)) return false;
            color = Color.FromArgb((int)((argb >> 24) & 0xFF), (int)((argb >> 16) & 0xFF), (int)((argb >> 8) & 0xFF), (int)(argb & 0xFF));
            return true;
        }

        // Named colors (e.g. "Red") are accepted as a convenience, never throwing.
        Color named = Color.FromName(hex.Trim());
        if (named.IsKnownColor || named.IsSystemColor)
        {
            color = named.A < 255 ? named : Color.FromArgb(255, named.R, named.G, named.B);
            return true;
        }
        return false;
    }

    public static Color Parse(string? hex) => Parse(hex, DefaultColor);

    public static Color Parse(string? hex, Color fallback) => TryParse(hex, out Color c) ? c : fallback;

    public static string ToHex(Color color, bool includeAlpha = false) => includeAlpha
        ? $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}"
        : $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    public static string ToHexAuto(Color color) => ToHex(color, color.A < 255);

    public static Color WithAlpha(Color color, int alpha) =>
        Color.FromArgb(Math.Clamp(alpha, 0, 255), color.R, color.G, color.B);

    /// <summary>Perceived luminance 0..255 (ITU-R BT.601 weights from the spec).</summary>
    public static double Luminance(Color color) => 0.299 * color.R + 0.587 * color.G + 0.114 * color.B;

    /// <summary>Black text on bright backgrounds (L >= 140), white text on darker ones.</summary>
    public static Color ContrastTextColor(Color background) =>
        Luminance(background) < 140 ? Color.White : Color.Black;
}
