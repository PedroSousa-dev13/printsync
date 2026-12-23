using System.Drawing;
using System.Globalization;
using System.Text.RegularExpressions;

namespace PrintSync.Services.Capture;

/// <summary>Pure parser and geometry helper for Fixed Size capture presets ("1280x720", "1920×1080").</summary>
public static class FixedSizePreset
{
    private static readonly Regex Pattern = new(
        @"^\s*(\d{2,5})\s*[x×]\s*(\d{2,5})\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public static readonly List<string> Defaults = ["800x600", "1024x768", "1280x720", "1920x1080"];

    public static bool TryParse(string? text, out Size size)
    {
        size = Size.Empty;
        if (string.IsNullOrWhiteSpace(text)) return false;
        Match m = Pattern.Match(text);
        if (!m.Success) return false;
        if (!int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int w) ||
            !int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int h))
            return false;
        if (w < 16 || h < 16 || w > 32768 || h > 32768) return false;
        size = new Size(w, h);
        return true;
    }

    public static List<Size> ParseList(IEnumerable<string>? entries, int maxItems = 9)
    {
        var result = new List<Size>();
        if (entries is null) return result;
        foreach (string? entry in entries)
        {
            if (TryParse(entry, out Size s) && !result.Contains(s))
            {
                result.Add(s);
                if (result.Count >= maxItems) break;
            }
        }
        if (result.Count == 0)
            result.AddRange(ParseList(Defaults, maxItems));
        return result;
    }

    public static List<string> NormalizeStrings(IEnumerable<string>? entries)
    {
        return ParseList(entries).Select(s => $"{s.Width}x{s.Height}").ToList();
    }

    /// <summary>
    /// Computes a rectangle of the requested size centered on an anchor point (in image pixel coordinates),
    /// clamped so the whole rectangle stays inside [0, boundsWidth) x [0, boundsHeight).
    /// </summary>
    public static Rectangle CenteredAt(PointF anchorPx, Size targetSize, int boundsWidth, int boundsHeight)
    {
        int w = Math.Clamp(targetSize.Width, 1, Math.Max(1, boundsWidth));
        int h = Math.Clamp(targetSize.Height, 1, Math.Max(1, boundsHeight));
        int left = (int)Math.Round(anchorPx.X - w / 2.0);
        int top = (int)Math.Round(anchorPx.Y - h / 2.0);
        left = Math.Clamp(left, 0, Math.Max(0, boundsWidth - w));
        top = Math.Clamp(top, 0, Math.Max(0, boundsHeight - h));
        return new Rectangle(left, top, w, h);
    }
}
