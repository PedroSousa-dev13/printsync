using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace PrintSync.Services.Export;

/// <summary>Clean-room palette quantizer (exact colours when <= maxColors, weighted Median-Cut otherwise).</summary>
public static class PaletteQuantizer
{
    public static bool TryEncodeIndexed(byte[] pngBytes, int maxColors, bool force, out byte[]? indexedPng)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);
        if (maxColors is < 2 or > 256) throw new ArgumentOutOfRangeException(nameof(maxColors));
        indexedPng = null;

        Bitmap source;
        try
        {
            using var input = new MemoryStream(pngBytes, writable: false);
            using var decoded = new Bitmap(input);
            source = new Bitmap(decoded.Width, decoded.Height, PixelFormat.Format32bppArgb);
            using Graphics g = Graphics.FromImage(source);
            g.DrawImage(decoded, new Rectangle(0, 0, source.Width, source.Height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel);
        }
        catch (Exception ex) when (ex is ArgumentException or OutOfMemoryException)
        {
            return false;
        }

        using (source)
        {
            int width = source.Width, height = source.Height;
            BitmapData data = source.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            int stride = Math.Abs(data.Stride);
            int[] rowBuffer = new int[stride / 4];
            int[] pixels = new int[width * height];
            var counts = new Dictionary<int, int>();
            try
            {
                for (int y = 0; y < height; y++)
                {
                    Marshal.Copy(data.Scan0 + y * data.Stride, rowBuffer, 0, rowBuffer.Length);
                    for (int x = 0; x < width; x++)
                    {
                        int argb = rowBuffer[x];
                        pixels[y * width + x] = argb;
                        counts[argb] = counts.TryGetValue(argb, out int c) ? c + 1 : 1;
                    }
                }
            }
            finally { source.UnlockBits(data); }

            List<int> palette;
            Dictionary<int, int>? exactMap = null;
            if (counts.Count <= maxColors)
            {
                palette = counts.Keys.OrderByDescending(c => counts[c]).ToList();
                exactMap = new Dictionary<int, int>(counts.Count);
                for (int i = 0; i < palette.Count; i++) exactMap[palette[i]] = i;
            }
            else if (force)
            {
                palette = MedianCut(counts, maxColors);
            }
            else
            {
                return false;
            }

            using var indexed = new Bitmap(width, height, PixelFormat.Format8bppIndexed);
            ColorPalette pal = indexed.Palette;
            for (int i = 0; i < pal.Entries.Length; i++)
                pal.Entries[i] = i < palette.Count ? Color.FromArgb(palette[i]) : pal.Entries[0];
            indexed.Palette = pal;

            BitmapData outData = indexed.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format8bppIndexed);
            int outStride = Math.Abs(outData.Stride);
            byte[] outRow = new byte[outStride];
            var nearestCache = new Dictionary<int, byte>();
            try
            {
                for (int y = 0; y < height; y++)
                {
                    Array.Clear(outRow, 0, outRow.Length);
                    int rowOffset = y * width;
                    for (int x = 0; x < width; x++)
                    {
                        int argb = pixels[rowOffset + x];
                        byte index;
                        if (exactMap is not null)
                        {
                            index = (byte)exactMap[argb];
                        }
                        else if (!nearestCache.TryGetValue(argb, out index))
                        {
                            index = (byte)FindNearestPaletteIndex(argb, palette);
                            nearestCache[argb] = index;
                        }
                        outRow[x] = index;
                    }
                    Marshal.Copy(outRow, 0, outData.Scan0 + y * outData.Stride, outRow.Length);
                }
            }
            finally { indexed.UnlockBits(outData); }

            using var output = new MemoryStream();
            indexed.Save(output, ImageFormat.Png);
            byte[] sanitized = PngSanitizer.Strip(output.ToArray());
            if (sanitized.Length <= 25 || sanitized[25] != 3) return false;
            indexedPng = sanitized;
            return true;
        }
    }

    private sealed class ColorBox
    {
        public List<KeyValuePair<int, int>> Entries = new();
        public int TotalWeight;

        public int RangeOf(int channel)
        {
            int min = int.MaxValue, max = int.MinValue;
            foreach ((int argb, _) in Entries)
            {
                int v = channel switch
                {
                    0 => (argb >> 16) & 0xFF,
                    1 => (argb >> 8) & 0xFF,
                    2 => argb & 0xFF,
                    _ => (argb >> 24) & 0xFF
                };
                if (v < min) min = v;
                if (v > max) max = v;
            }
            return Entries.Count == 0 ? 0 : max - min;
        }

        public int MaxRange() => Math.Max(Math.Max(RangeOf(0), RangeOf(1)), Math.Max(RangeOf(2), RangeOf(3)));
    }

    private static List<int> MedianCut(Dictionary<int, int> counts, int maxColors)
    {
        var boxes = new List<ColorBox>
        {
            new() { Entries = counts.ToList(), TotalWeight = counts.Values.Sum() }
        };

        while (boxes.Count < maxColors)
        {
            int bestIndex = -1;
            int bestRange = 0;
            int bestWeight = -1;
            for (int i = 0; i < boxes.Count; i++)
            {
                ColorBox box = boxes[i];
                if (box.Entries.Count < 2) continue;
                int range = box.MaxRange();
                if (range > bestRange || (range == bestRange && box.TotalWeight > bestWeight))
                {
                    bestRange = range;
                    bestWeight = box.TotalWeight;
                    bestIndex = i;
                }
            }
            if (bestIndex < 0 || bestRange == 0) break;

            ColorBox selected = boxes[bestIndex];
            int channel = 0, channelRange = -1;
            for (int c = 0; c < 4; c++)
            {
                int r = selected.RangeOf(c);
                if (r > channelRange) { channelRange = r; channel = c; }
            }
            selected.Entries.Sort((a, b) => ChannelOf(a.Key, channel).CompareTo(ChannelOf(b.Key, channel)));

            int half = selected.TotalWeight / 2;
            int accumulated = 0;
            int split = 1;
            for (int i = 0; i < selected.Entries.Count - 1; i++)
            {
                accumulated += selected.Entries[i].Value;
                if (accumulated >= half) { split = i + 1; break; }
                split = i + 1;
            }

            var right = new ColorBox();
            for (int i = split; i < selected.Entries.Count; i++)
            {
                right.Entries.Add(selected.Entries[i]);
                right.TotalWeight += selected.Entries[i].Value;
            }
            var left = new ColorBox();
            for (int i = 0; i < split; i++)
            {
                left.Entries.Add(selected.Entries[i]);
                left.TotalWeight += selected.Entries[i].Value;
            }
            if (left.Entries.Count == 0 || right.Entries.Count == 0) break;

            boxes.RemoveAt(bestIndex);
            boxes.Add(left);
            boxes.Add(right);
        }

        var result = new List<int>(boxes.Count);
        foreach (ColorBox box in boxes)
        {
            long rSum = 0, gSum = 0, bSum = 0, aSum = 0, weight = 0;
            foreach ((int argb, int count) in box.Entries)
            {
                rSum += (long)((argb >> 16) & 0xFF) * count;
                gSum += (long)((argb >> 8) & 0xFF) * count;
                bSum += (long)(argb & 0xFF) * count;
                aSum += (long)((argb >> 24) & 0xFF) * count;
                weight += count;
            }
            if (weight == 0) weight = 1;
            int r = (int)Math.Clamp((rSum + weight / 2) / weight, 0, 255);
            int g = (int)Math.Clamp((gSum + weight / 2) / weight, 0, 255);
            int b = (int)Math.Clamp((bSum + weight / 2) / weight, 0, 255);
            int a = (int)Math.Clamp((aSum + weight / 2) / weight, 0, 255);
            result.Add((a << 24) | (r << 16) | (g << 8) | b);
        }
        return result.Count == 0 ? [unchecked((int)0xFFFFFFFF)] : result;
    }

    private static int ChannelOf(int argb, int channel) => channel switch
    {
        0 => (argb >> 16) & 0xFF,
        1 => (argb >> 8) & 0xFF,
        2 => argb & 0xFF,
        _ => (argb >> 24) & 0xFF
    };

    private static int FindNearestPaletteIndex(int argb, List<int> palette)
    {
        int pr = (argb >> 16) & 0xFF, pg = (argb >> 8) & 0xFF, pb = argb & 0xFF, pa = (argb >> 24) & 0xFF;
        int bestIndex = 0;
        long bestDist = long.MaxValue;
        for (int i = 0; i < palette.Count; i++)
        {
            int c = palette[i];
            int dr = pr - ((c >> 16) & 0xFF);
            int dg = pg - ((c >> 8) & 0xFF);
            int db = pb - (c & 0xFF);
            int da = pa - ((c >> 24) & 0xFF);
            long dist = (long)dr * dr + (long)dg * dg + (long)db * db + 4L * da * da;
            if (dist < bestDist)
            {
                bestDist = dist;
                bestIndex = i;
                if (dist == 0) break;
            }
        }
        return bestIndex;
    }
}
