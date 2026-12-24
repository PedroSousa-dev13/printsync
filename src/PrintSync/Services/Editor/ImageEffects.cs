using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace PrintSync.Services.Editor;

/// <summary>Pixel-level privacy effects (pixelate and box blur) applied in place to a 32bpp bitmap region.</summary>
public static class ImageEffects
{
    public static void Invert(Bitmap bitmap, Rectangle region)
    {
        region = ClampRegion(bitmap, region);
        BitmapData data = bitmap.LockBits(region, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            int stride = data.Stride;
            byte[] buffer = new byte[stride * region.Height];
            Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
            for (int y = 0; y < region.Height; y++)
            {
                int row = y * stride;
                for (int x = 0; x < region.Width; x++)
                {
                    int i = row + x * 4;
                    buffer[i] = (byte)(255 - buffer[i]);
                    buffer[i + 1] = (byte)(255 - buffer[i + 1]);
                    buffer[i + 2] = (byte)(255 - buffer[i + 2]);
                }
            }
            Marshal.Copy(buffer, 0, data.Scan0, buffer.Length);
        }
        finally { bitmap.UnlockBits(data); }
    }

    public static void Grayscale(Bitmap bitmap, Rectangle region)
    {
        region = ClampRegion(bitmap, region);
        BitmapData data = bitmap.LockBits(region, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            int stride = data.Stride;
            byte[] buffer = new byte[stride * region.Height];
            Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
            for (int y = 0; y < region.Height; y++)
            {
                int row = y * stride;
                for (int x = 0; x < region.Width; x++)
                {
                    int i = row + x * 4;
                    byte gray = (byte)((buffer[i + 2] * 299 + buffer[i + 1] * 587 + buffer[i] * 114 + 500) / 1000);
                    buffer[i] = buffer[i + 1] = buffer[i + 2] = gray;
                }
            }
            Marshal.Copy(buffer, 0, data.Scan0, buffer.Length);
        }
        finally { bitmap.UnlockBits(data); }
    }

    public static void Spotlight(Bitmap bitmap, IReadOnlyList<Rectangle> preserveColorRegions)
    {
        using var original = (Bitmap)bitmap.Clone();
        Grayscale(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
        using Graphics g = Graphics.FromImage(bitmap);
        foreach (Rectangle sourceRect in preserveColorRegions)
        {
            Rectangle clipped = ClampRegion(bitmap, sourceRect);
            if (clipped.Width == 0 || clipped.Height == 0) continue;
            g.DrawImage(original, clipped, clipped, GraphicsUnit.Pixel);
        }
    }

    public static void HighlightText(Bitmap bitmap, Rectangle region, Color color)
    {
        IReadOnlyList<Rectangle> bands = TextHighlightBands.Find(bitmap, region);
        if (bands.Count == 0) return;
        using Graphics g = Graphics.FromImage(bitmap);
        using var brush = new SolidBrush(color);
        foreach (Rectangle band in bands) g.FillRectangle(brush, band);
    }

    public static void Pixelate(Bitmap bitmap, Rectangle region, int blockSize)
    {
        region = ClampRegion(bitmap, region);
        if (region.Width < 2 || region.Height < 2) return;
        blockSize = Math.Max(2, blockSize);

        BitmapData data = bitmap.LockBits(region, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            int stride = data.Stride;
            int w = region.Width, h = region.Height;
            byte[] buffer = new byte[stride * h];
            Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);

            for (int by = 0; by < h; by += blockSize)
            {
                int yEnd = Math.Min(by + blockSize, h);
                for (int bx = 0; bx < w; bx += blockSize)
                {
                    int xEnd = Math.Min(bx + blockSize, w);
                    long b = 0, g = 0, r = 0, a = 0;
                    int count = 0;
                    for (int y = by; y < yEnd; y++)
                    {
                        int row = y * stride;
                        for (int x = bx; x < xEnd; x++)
                        {
                            int i = row + x * 4;
                            b += buffer[i];
                            g += buffer[i + 1];
                            r += buffer[i + 2];
                            a += buffer[i + 3];
                            count++;
                        }
                    }
                    byte ab = (byte)(a / count), rb = (byte)(r / count), gb = (byte)(g / count), bb = (byte)(b / count);
                    for (int y = by; y < yEnd; y++)
                    {
                        int row = y * stride;
                        for (int x = bx; x < xEnd; x++)
                        {
                            int i = row + x * 4;
                            buffer[i] = bb;
                            buffer[i + 1] = gb;
                            buffer[i + 2] = rb;
                            buffer[i + 3] = ab;
                        }
                    }
                }
            }

            Marshal.Copy(buffer, 0, data.Scan0, buffer.Length);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    public static void Blur(Bitmap bitmap, Rectangle region, int radius, int passes = 3)
    {
        region = ClampRegion(bitmap, region);
        if (region.Width < 2 || region.Height < 2) return;
        radius = Math.Max(1, Math.Min(radius, Math.Min(region.Width, region.Height) / 2));

        BitmapData data = bitmap.LockBits(region, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            int stride = data.Stride;
            int w = region.Width, h = region.Height;
            byte[] source = new byte[stride * h];
            byte[] temp = new byte[stride * h];
            Marshal.Copy(data.Scan0, source, 0, source.Length);
            int window = radius * 2 + 1;

            for (int pass = 0; pass < passes; pass++)
            {
                // Horizontal pass: source -> temp
                for (int y = 0; y < h; y++)
                {
                    int row = y * stride;
                    int sumB = 0, sumG = 0, sumR = 0, sumA = 0;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int x = Math.Clamp(k, 0, w - 1);
                        int i = row + x * 4;
                        sumB += source[i]; sumG += source[i + 1]; sumR += source[i + 2]; sumA += source[i + 3];
                    }
                    for (int x = 0; x < w; x++)
                    {
                        int o = row + x * 4;
                        temp[o] = (byte)(sumB / window);
                        temp[o + 1] = (byte)(sumG / window);
                        temp[o + 2] = (byte)(sumR / window);
                        temp[o + 3] = (byte)(sumA / window);

                        int removeX = Math.Clamp(x - radius, 0, w - 1);
                        int addX = Math.Clamp(x + radius + 1, 0, w - 1);
                        int ri = row + removeX * 4, ai = row + addX * 4;
                        sumB += source[ai] - source[ri];
                        sumG += source[ai + 1] - source[ri + 1];
                        sumR += source[ai + 2] - source[ri + 2];
                        sumA += source[ai + 3] - source[ri + 3];
                    }
                }

                // Vertical pass: temp -> source
                for (int x = 0; x < w; x++)
                {
                    int sumB = 0, sumG = 0, sumR = 0, sumA = 0;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int y = Math.Clamp(k, 0, h - 1);
                        int i = y * stride + x * 4;
                        sumB += temp[i]; sumG += temp[i + 1]; sumR += temp[i + 2]; sumA += temp[i + 3];
                    }
                    for (int y = 0; y < h; y++)
                    {
                        int o = y * stride + x * 4;
                        source[o] = (byte)(sumB / window);
                        source[o + 1] = (byte)(sumG / window);
                        source[o + 2] = (byte)(sumR / window);
                        source[o + 3] = (byte)(sumA / window);

                        int removeY = Math.Clamp(y - radius, 0, h - 1);
                        int addY = Math.Clamp(y + radius + 1, 0, h - 1);
                        int ri = removeY * stride + x * 4, ai = addY * stride + x * 4;
                        sumB += temp[ai] - temp[ri];
                        sumG += temp[ai + 1] - temp[ri + 1];
                        sumR += temp[ai + 2] - temp[ri + 2];
                        sumA += temp[ai + 3] - temp[ri + 3];
                    }
                }
            }

            Marshal.Copy(source, 0, data.Scan0, source.Length);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static Rectangle ClampRegion(Bitmap bitmap, Rectangle region)
    {
        int x = Math.Clamp(region.X, 0, Math.Max(0, bitmap.Width - 1));
        int y = Math.Clamp(region.Y, 0, Math.Max(0, bitmap.Height - 1));
        int right = Math.Clamp(region.Right, x + 1, bitmap.Width);
        int bottom = Math.Clamp(region.Bottom, y + 1, bitmap.Height);
        return new Rectangle(x, y, right - x, bottom - y);
    }
}
