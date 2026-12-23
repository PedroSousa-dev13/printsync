using System.Drawing;

namespace PrintSync.Services.Capture;

/// <summary>Pure positioning math for the pixel magnifier loupe relative to the cursor inside an overlay.</summary>
public static class MagnifierPlacement
{
    public static PointF ComputePosition(PointF cursorPos, SizeF magnifierSize, SizeF containerSize, float spacing = 22f, float margin = 8f)
    {
        float x = cursorPos.X + spacing;
        float y = cursorPos.Y + spacing;

        if (x + magnifierSize.Width > containerSize.Width - margin)
            x = cursorPos.X - magnifierSize.Width - spacing;
        if (y + magnifierSize.Height > containerSize.Height - margin)
            y = cursorPos.Y - magnifierSize.Height - spacing;

        x = Math.Clamp(x, margin, Math.Max(margin, containerSize.Width - magnifierSize.Width - margin));
        y = Math.Clamp(y, margin, Math.Max(margin, containerSize.Height - magnifierSize.Height - margin));
        return new PointF(x, y);
    }

    /// <summary>Clamps a (cx, cy) neighborhood window of width*height to image bounds and returns top-left source coords.</summary>
    public static (int X0, int Y0, int CrossOffsetX, int CrossOffsetY) NeighborhoodOrigin(
        int cx, int cy, int imageWidth, int imageHeight, int windowW, int windowH)
    {
        int x0 = cx - windowW / 2;
        int y0 = cy - windowH / 2;
        return (x0, y0, cx - x0, cy - y0);
    }
}
