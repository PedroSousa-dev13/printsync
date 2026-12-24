using System.Drawing;
using PrintSync.Services.Ocr;

namespace PrintSync.Services.Mcp;

/// <summary>Pure privacy helpers for MCP/AI captures: sensitive window detection and blackout redaction.</summary>
public static class McpPrivacy
{
    public static List<WindowInfo> FindSensitiveWindows(IEnumerable<WindowInfo>? windows, AppSettings? settings, Rectangle captureRect)
    {
        var result = new List<WindowInfo>();
        if (windows is null || captureRect.Width <= 0 || captureRect.Height <= 0) return result;
        foreach (WindowInfo window in windows)
        {
            if (window is null || window.Rect.Width <= 0 || window.Rect.Height <= 0) continue;
            if (!PrivacyRules.IsSensitiveProcess(settings, window.ProcessName, window.Title)) continue;
            if (window.Rect.IntersectsWith(captureRect)) result.Add(window);
        }
        return result;
    }

    /// <summary>Paints solid black over the given screen rectangles (clipped to the bitmap) and returns how many were painted.</summary>
    public static int RedactRectangles(Bitmap bitmap, int originScreenX, int originScreenY, IEnumerable<Rectangle> screenRects)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        if (screenRects is null) return 0;
        int painted = 0;
        using var brush = new SolidBrush(Color.Black);
        using Graphics graphics = Graphics.FromImage(bitmap);
        var bounds = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        foreach (Rectangle rect in screenRects)
        {
            var local = new Rectangle(rect.X - originScreenX, rect.Y - originScreenY, rect.Width, rect.Height);
            Rectangle clipped = Rectangle.Intersect(local, bounds);
            if (clipped.Width <= 0 || clipped.Height <= 0) continue;
            graphics.FillRectangle(brush, clipped);
            painted++;
        }
        return painted;
    }
}
