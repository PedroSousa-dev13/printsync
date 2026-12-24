using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace PrintSync.Services.Editor;

/// <summary>Finds the smallest rectangle that differs from the image's perimeter background.</summary>
public static class AutoCropDetector
{
    public static Rectangle Detect(Bitmap bitmap, int tolerance = 10)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        if (bitmap.Width < 1 || bitmap.Height < 1) return Rectangle.Empty;
        tolerance = Math.Clamp(tolerance, 0, 100);

        using var normalized = new Bitmap(bitmap.Width, bitmap.Height, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(normalized))
            g.DrawImage(bitmap, new Rectangle(0, 0, normalized.Width, normalized.Height));

        Rectangle bounds = new(0, 0, normalized.Width, normalized.Height);
        BitmapData data = normalized.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int width = normalized.Width, height = normalized.Height, stride = data.Stride;
            byte[] pixels = new byte[Math.Abs(stride) * height];
            Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);

            var red = new List<byte>(2 * width + 2 * height);
            var green = new List<byte>(red.Capacity);
            var blue = new List<byte>(red.Capacity);
            var alpha = new List<byte>(red.Capacity);
            void AddEdgePixel(int x, int y)
            {
                int i = y * stride + x * 4;
                blue.Add(pixels[i]); green.Add(pixels[i + 1]); red.Add(pixels[i + 2]); alpha.Add(pixels[i + 3]);
            }
            for (int x = 0; x < width; x++) { AddEdgePixel(x, 0); if (height > 1) AddEdgePixel(x, height - 1); }
            for (int y = 1; y < height - 1; y++) { AddEdgePixel(0, y); if (width > 1) AddEdgePixel(width - 1, y); }

            int bgR = Median(red), bgG = Median(green), bgB = Median(blue), bgA = Median(alpha);
            int threshold = tolerance * 3;
            int minX = width, minY = height, maxX = -1, maxY = -1;
            for (int y = 0; y < height; y++)
            {
                int row = y * stride;
                for (int x = 0; x < width; x++)
                {
                    int i = row + x * 4;
                    int difference = Math.Abs(pixels[i + 2] - bgR) + Math.Abs(pixels[i + 1] - bgG)
                        + Math.Abs(pixels[i] - bgB) + Math.Abs(pixels[i + 3] - bgA);
                    if (difference <= threshold) continue;
                    minX = Math.Min(minX, x); minY = Math.Min(minY, y);
                    maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y);
                }
            }

            if (maxX < minX || maxY < minY) return bounds;
            return Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1);
        }
        finally { normalized.UnlockBits(data); }
    }

    private static int Median(List<byte> values)
    {
        values.Sort();
        return values[values.Count / 2];
    }
}
