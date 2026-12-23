using System.Drawing;
using System.Drawing.Imaging;

namespace PrintSync.Services.Capture;

/// <summary>
/// Finds vertical overlap between two successive scrolling frames and stitches them.
/// Pure bitmap math (LockBits) so it is deterministic and unit-testable.
/// </summary>
public static class ScrollingStitcher
{
    public const int MaxCanvasHeight = 24000;

    /// <summary>
    /// Returns the overlap height (number of rows shared by the bottom of <paramref name="previous"/>
    /// and top of <paramref name="next"/>), or null when the next frame does not continue the previous one
    /// (bottom of page reached, or unrelated content).
    /// </summary>
    public static int? FindOverlap(Bitmap previous, Bitmap next, int minOverlap = 24, double maxMeanDiff = 10.0)
    {
        if (previous.Width != next.Width) return null;
        int maxOverlap = Math.Min(previous.Height, next.Height);
        minOverlap = Math.Min(minOverlap, maxOverlap / 2);
        if (minOverlap < 4) minOverlap = Math.Max(2, Math.Min(8, maxOverlap / 3));

        byte[] prev = ReadPixels(previous, out int stride);
        byte[] curr = ReadPixels(next, out int nextStride);
        int width = previous.Width;
        int stepX = Math.Max(1, width / 120);

        int bestOverlap = -1;
        double bestScore = double.MaxValue;

        for (int overlap = minOverlap; overlap <= maxOverlap; overlap += 2)
        {
            double score = ScoreOverlap(prev, curr, stride, nextStride, width, overlap, stepX);
            if (score < bestScore)
            {
                bestScore = score;
                bestOverlap = overlap;
            }
        }

        // Refine around best overlap at 1-px resolution.
        if (bestOverlap > minOverlap)
        {
            for (int overlap = Math.Max(minOverlap, bestOverlap - 2); overlap <= Math.Min(maxOverlap, bestOverlap + 2); overlap++)
            {
                double score = ScoreOverlap(prev, curr, stride, nextStride, width, overlap, stepX);
                if (score < bestScore)
                {
                    bestScore = score;
                    bestOverlap = overlap;
                }
            }
        }

        int newRows = next.Height - bestOverlap;
        if (bestOverlap < minOverlap || newRows < 2) return null;
        if (bestScore > maxMeanDiff) return null;
        return bestOverlap;
    }

    /// <summary>Appends the non-overlapping part of <paramref name="next"/> below <paramref name="previous"/>.</summary>
    public static Bitmap Append(Bitmap previous, Bitmap next, int overlap)
    {
        overlap = Math.Clamp(overlap, 0, Math.Min(previous.Height, next.Height));
        int newRows = Math.Min(next.Height - overlap, Math.Max(0, MaxCanvasHeight - previous.Height));
        if (newRows <= 0)
        {
            var copyOnly = new Bitmap(previous.Width, previous.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(copyOnly)) g.DrawImageUnscaled(previous, 0, 0);
            return copyOnly;
        }

        int totalHeight = previous.Height + newRows;
        var result = new Bitmap(previous.Width, totalHeight, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(result))
        {
            g.DrawImageUnscaled(previous, 0, 0);
            g.DrawImage(next, new Rectangle(0, previous.Height, next.Width, newRows),
                new Rectangle(0, overlap, next.Width, newRows), GraphicsUnit.Pixel);
        }
        return result;
    }

    private static double ScoreOverlap(byte[] prev, byte[] curr, int pStride, int cStride, int width, int overlap, int stepX)
    {
        int prevStartRow = previousHeight(pStride, prev) - overlap;
        long sumDiff = 0;
        long sumLum = 0;
        long sumSqLum = 0;
        long count = 0;

        int stepY = Math.Max(1, overlap / 48);
        for (int row = 0; row < overlap; row += stepY)
        {
            int pOff = (prevStartRow + row) * pStride;
            int cOff = row * cStride;
            for (int x = 0; x < width; x += stepX)
            {
                int pi = pOff + x * 4;
                int ci = cOff + x * 4;
                int db = Math.Abs(prev[pi] - curr[ci]);
                int dg = Math.Abs(prev[pi + 1] - curr[ci + 1]);
                int dr = Math.Abs(prev[pi + 2] - curr[ci + 2]);
                sumDiff += db + dg + dr;
                int lum = prev[pi + 1];
                sumLum += lum;
                sumSqLum += (long)lum * lum;
                count++;
            }
        }

        if (count == 0) return double.MaxValue;
        double meanLum = (double)sumLum / count;
        double variance = (double)sumSqLum / count - meanLum * meanLum;

        // Uniform strips (solid backgrounds) can match anywhere; treat them cautiously by
        // preferring the smaller overlap (less scrolling lost) with a tiny penalty.
        double diffPerChannel = (double)sumDiff / (count * 3.0);
        double uniformPenalty = variance < 6.0 ? overlap * 0.002 : 0;
        return diffPerChannel + uniformPenalty;
    }

    private static int previousHeight(int stride, byte[] pixels) => pixels.Length / stride;

    private static byte[] ReadPixels(Bitmap bmp, out int stride)
    {
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            stride = data.Stride;
            int len = Math.Abs(stride) * bmp.Height;
            var bytes = new byte[len];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, bytes, 0, len);
            return bytes;
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }
}
