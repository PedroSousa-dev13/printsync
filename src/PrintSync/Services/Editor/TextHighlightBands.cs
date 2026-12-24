using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace PrintSync.Services.Editor;

/// <summary>Finds horizontal text-like bands inside a rectangular bitmap region.</summary>
public static class TextHighlightBands
{
    public static IReadOnlyList<Rectangle> Find(Bitmap bitmap, Rectangle region, int luminanceThreshold = 40, double minimumCoverage = 0.03, int mergeGap = 2)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        int left = Math.Clamp(region.Left, 0, Math.Max(0, bitmap.Width - 1));
        int top = Math.Clamp(region.Top, 0, Math.Max(0, bitmap.Height - 1));
        int right = Math.Clamp(region.Right, left + 1, bitmap.Width);
        int bottom = Math.Clamp(region.Bottom, top + 1, bitmap.Height);
        var clipped = Rectangle.FromLTRB(left, top, right, bottom);

        BitmapData data = bitmap.LockBits(clipped, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int width = clipped.Width, height = clipped.Height, stride = data.Stride;
            byte[] pixels = new byte[Math.Abs(stride) * height];
            Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);

            var histogram = new int[256];
            for (int y = 0; y < height; y++)
            {
                int row = y * stride;
                for (int x = 0; x < width; x++) histogram[Luminance(pixels, row + x * 4)]++;
            }
            int background = Array.IndexOf(histogram, histogram.Max());
            int minimumPixels = Math.Max(1, (int)Math.Ceiling(width * Math.Clamp(minimumCoverage, 0.005, 0.5)));
            bool[] textRows = new bool[height];
            for (int y = 0; y < height; y++)
            {
                int row = y * stride, different = 0;
                for (int x = 0; x < width; x++)
                    if (Math.Abs(Luminance(pixels, row + x * 4) - background) >= luminanceThreshold && ++different >= minimumPixels)
                    {
                        textRows[y] = true;
                        break;
                    }
            }

            var bands = new List<Rectangle>();
            int start = -1, lastText = -1;
            for (int y = 0; y < height; y++)
            {
                if (textRows[y])
                {
                    if (start < 0) start = y;
                    lastText = y;
                }
                else if (start >= 0 && y - lastText > mergeGap)
                {
                    bands.Add(new Rectangle(left, top + start, width, lastText - start + 1));
                    start = lastText = -1;
                }
            }
            if (start >= 0) bands.Add(new Rectangle(left, top + start, width, lastText - start + 1));
            return bands;
        }
        finally { bitmap.UnlockBits(data); }
    }

    private static int Luminance(byte[] pixels, int i) =>
        (pixels[i + 2] * 299 + pixels[i + 1] * 587 + pixels[i] * 114 + 500) / 1000;
}
