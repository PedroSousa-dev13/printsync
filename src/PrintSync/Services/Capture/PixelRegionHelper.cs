using System.Drawing;
using System.Globalization;

namespace PrintSync.Services.Capture;

/// <summary>Pure parser/formatter for LastCapturedRegion ("x,y,w,h" in physical screen pixels).</summary>
public static class PixelRegionHelper
{
    public static string Format(int x, int y, int width, int height) =>
        string.Create(CultureInfo.InvariantCulture, $"{x},{y},{width},{height}");

    public static bool TryParse(string? text, out Rectangle rect)
    {
        rect = Rectangle.Empty;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string[] parts = text.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 4) return false;
        if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) ||
            !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int w) ||
            !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int h))
            return false;
        if (w < 1 || h < 1) return false;
        rect = new Rectangle(x, y, w, h);
        return true;
    }

    public static Rectangle? Intersect(Rectangle region, Rectangle bounds)
    {
        var result = Rectangle.Intersect(region, bounds);
        return result.Width > 0 && result.Height > 0 ? result : null;
    }
}
