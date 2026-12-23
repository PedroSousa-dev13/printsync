using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace PrintSync.Services.Capture;

[Flags]
public enum CornerMask
{
    None = 0,
    TopLeft = 1,
    TopRight = 2,
    BottomRight = 4,
    BottomLeft = 8,
    All = TopLeft | TopRight | BottomRight | BottomLeft
}

/// <summary>
/// Pure GDI+ rounded-corner alpha mask and border-crop post-processor. Outputs 32bpp ARGB bitmaps
/// with real transparency outside the rounded path (never black corners).
/// </summary>
public static class RoundedCornerMask
{
    public static int DefaultCornerRadiusForCurrentOs() =>
        Environment.OSVersion.Version.Build >= 22000 ? 8 : 0;

    public static Bitmap Apply(Bitmap source, int radiusPx, CornerMask mask = CornerMask.All)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Width < 1 || source.Height < 1) return new Bitmap(1, 1, PixelFormat.Format32bppArgb);

        var result = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        if (radiusPx <= 0 || mask == CornerMask.None)
        {
            using (Graphics g0 = Graphics.FromImage(result))
                g0.DrawImageUnscaled(source, 0, 0);
            return result;
        }

        int maxRadius = Math.Max(1, Math.Min(source.Width, source.Height) / 2);
        int radius = Math.Clamp(radiusPx, 0, maxRadius);
        float diameter = radius * 2f;

        using GraphicsPath path = BuildRoundedPath(source.Width, source.Height, diameter, radius, mask);
        using Graphics g = Graphics.FromImage(result);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias; // arc edges anti-aliased; unrounded corners sit on exact pixel lines
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.SetClip(path);
        g.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height));
        return result;
    }

    public static Rectangle ComputeCropRect(int width, int height, int left, int top, int right, int bottom)
    {
        int maxL = Math.Max(0, width - 1);
        int maxT = Math.Max(0, height - 1);
        int l = Math.Clamp(left, 0, maxL);
        int t = Math.Clamp(top, 0, maxT);
        int r = Math.Clamp(right, 0, Math.Max(0, width - l - 1));
        int b = Math.Clamp(bottom, 0, Math.Max(0, height - t - 1));
        return new Rectangle(l, t, Math.Max(1, width - l - r), Math.Max(1, height - t - b));
    }

    public static Bitmap CropMargins(Bitmap source, int left, int top, int right, int bottom)
    {
        ArgumentNullException.ThrowIfNull(source);
        Rectangle rect = ComputeCropRect(source.Width, source.Height, left, top, right, bottom);
        var result = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        using Graphics g = Graphics.FromImage(result);
        g.Clear(Color.Transparent);
        g.DrawImage(source, new Rectangle(0, 0, rect.Width, rect.Height), rect, GraphicsUnit.Pixel);
        return result;
    }

    private static GraphicsPath BuildRoundedPath(int width, int height, float diameter, int radius, CornerMask mask)
    {
        var path = new GraphicsPath();
        bool tl = (mask & CornerMask.TopLeft) != 0;
        bool tr = (mask & CornerMask.TopRight) != 0;
        bool br = (mask & CornerMask.BottomRight) != 0;
        bool bl = (mask & CornerMask.BottomLeft) != 0;

        path.StartFigure();
        if (tl) path.AddArc(0, 0, diameter, diameter, 180, 90);
        else path.AddLine(0, 0, 0, 0);

        path.AddLine(tl ? radius : 0, 0, tr ? width - radius : width, 0);
        if (tr) path.AddArc(width - diameter, 0, diameter, diameter, 270, 90);
        else path.AddLine(width, 0, width, 0);

        path.AddLine(width, tr ? radius : 0, width, br ? height - radius : height);
        if (br) path.AddArc(width - diameter, height - diameter, diameter, diameter, 0, 90);
        else path.AddLine(width, height, width, height);

        path.AddLine(br ? width - radius : width, height, bl ? radius : 0, height);
        if (bl) path.AddArc(0, height - diameter, diameter, diameter, 90, 90);
        else path.AddLine(0, height, 0, height);

        path.CloseFigure();
        return path;
    }
}
