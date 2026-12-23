using System.Drawing;
using System.Runtime.InteropServices;

namespace PrintSync.Services.Capture;

public readonly record struct CursorPositionData(int X, int Y, bool Visible, bool InsideTarget);

/// <summary>Pure cursor-to-image coordinate math (hotspot offset and target origin subtraction).</summary>
public static class CursorPositionMath
{
    public static Point ComputeDrawPoint(Point cursorScreenPos, Point hotspot, Point targetOrigin) =>
        new(cursorScreenPos.X - hotspot.X - targetOrigin.X, cursorScreenPos.Y - hotspot.Y - targetOrigin.Y);

    public static bool IsInsideTarget(Point cursorScreenPos, Rectangle targetScreenRect) =>
        targetScreenRect.Contains(cursorScreenPos);

    /// <summary>Whether the drawn icon rectangle intersects the target bitmap at all.</summary>
    public static bool IconIntersectsTarget(Point cursorScreenPos, Point hotspot, Size iconSize, Rectangle targetScreenRect)
    {
        int drawX = cursorScreenPos.X - hotspot.X;
        int drawY = cursorScreenPos.Y - hotspot.Y;
        var iconRect = new Rectangle(drawX, drawY, Math.Max(1, iconSize.Width), Math.Max(1, iconSize.Height));
        Rectangle intersection = Rectangle.Intersect(iconRect, targetScreenRect);
        return intersection.Width > 0 && intersection.Height > 0;
    }

    public static CursorPositionData ToRelative(Point cursorScreenPos, Point hotspot, Rectangle targetScreenRect)
    {
        bool inside = targetScreenRect.Contains(cursorScreenPos);
        Point topLeft = ComputeDrawPoint(cursorScreenPos, hotspot, targetScreenRect.Location);
        return new CursorPositionData(topLeft.X, topLeft.Y, true, inside);
    }
}

/// <summary>
/// Captures and draws the current mouse cursor onto bitmaps using Win32 cursor APIs, cleaning up
/// every GDI handle (hbmMask, hbmColor via DeleteObject and icon via DestroyIcon) in finally blocks.
/// </summary>
public static class CursorCapture
{
    private const uint CursorShowing = 0x00000001;
    private const uint DiNormal = 0x0003;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo
    {
        public int cbSize;
        public uint flags;
        public IntPtr hCursor;
        public NativePoint ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public bool fIcon;
        public uint xHotspot;
        public uint yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CursorInfo pci);

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(IntPtr hIcon, out IconInfo piconinfo);

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(IntPtr hdc, int xLeft, int yTop, IntPtr hCursor, int cxWidth, int cyWidth, uint istepIfAniCur, IntPtr hbrFlickerFreeDraw, uint diFlags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    /// <summary>Returns cursor screen position and hotspot (0,0 fallback) if the cursor is visible.</summary>
    public static bool TryGetCursor(out Point screenPos, out Point hotspot)
    {
        screenPos = default;
        hotspot = default;

        var ci = new CursorInfo { cbSize = Marshal.SizeOf<CursorInfo>() };
        if (!GetCursorInfo(ref ci) || ci.hCursor == IntPtr.Zero) return false;
        screenPos = new Point(ci.ptScreenPos.X, ci.ptScreenPos.Y);

        if (ci.flags != CursorShowing) return false;

        if (GetIconInfo(ci.hCursor, out IconInfo ii))
        {
            hotspot = new Point((int)ii.xHotspot, (int)ii.yHotspot);
            if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
            if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
        }
        return true;
    }

    /// <summary>
    /// Draws the cursor onto <paramref name="target"/> if it is visible and intersects the region of the
    /// screen represented by <paramref name="targetScreenRect"/>. Returns relative cursor info.
    /// </summary>
    public static CursorPositionData? TryDrawCursor(Graphics targetGraphics, Rectangle targetScreenRect)
    {
        var ci = new CursorInfo { cbSize = Marshal.SizeOf<CursorInfo>() };
        if (!GetCursorInfo(ref ci) || ci.hCursor == IntPtr.Zero || ci.flags != CursorShowing)
            return null;

        var screenPos = new Point(ci.ptScreenPos.X, ci.ptScreenPos.Y);
        Point hotspot = new(0, 0);

        if (GetIconInfo(ci.hCursor, out IconInfo ii))
        {
            hotspot = new Point((int)ii.xHotspot, (int)ii.yHotspot);
            try
            {
                if (!CursorPositionMath.IconIntersectsTarget(screenPos, hotspot, new Size(64, 64), targetScreenRect))
                    return null;

                Point drawPt = CursorPositionMath.ComputeDrawPoint(screenPos, hotspot, targetScreenRect.Location);
                IntPtr hdc = targetGraphics.GetHdc();
                try
                {
                    DrawIconEx(hdc, drawPt.X, drawPt.Y, ci.hCursor, 0, 0, 0, IntPtr.Zero, DiNormal);
                }
                finally
                {
                    targetGraphics.ReleaseHdc(hdc);
                }

                return CursorPositionMath.ToRelative(screenPos, hotspot, targetScreenRect);
            }
            finally
            {
                if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
                if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
            }
        }
        else
        {
            // GetIconInfo failed: draw at cursor position with 0,0 hotspot if cursor pixel itself is inside.
            if (!CursorPositionMath.IsInsideTarget(screenPos, targetScreenRect)) return null;
            Point drawPt = CursorPositionMath.ComputeDrawPoint(screenPos, hotspot, targetScreenRect.Location);
            IntPtr hdc = targetGraphics.GetHdc();
            try { DrawIconEx(hdc, drawPt.X, drawPt.Y, ci.hCursor, 0, 0, 0, IntPtr.Zero, DiNormal); }
            finally { targetGraphics.ReleaseHdc(hdc); }
            return CursorPositionMath.ToRelative(screenPos, hotspot, targetScreenRect);
        }
    }

    /// <summary>Convenience overload that draws directly onto a Bitmap (caller owns disposal).</summary>
    public static CursorPositionData? DrawCursorOnBitmap(Bitmap target, Rectangle targetScreenRect)
    {
        using Graphics g = Graphics.FromImage(target);
        return TryDrawCursor(g, targetScreenRect);
    }

    // Exposed for tests/diagnostics that create temporary cursors via CreateIconIndirect (not used at runtime here).
    public static void DestroyOwnedIcon(IntPtr hIcon)
    {
        if (hIcon != IntPtr.Zero) DestroyIcon(hIcon);
    }
}
