using PrintSync.Services.Localization;

namespace PrintSync.Services.Video;

/// <summary>
/// Pure BGRA32 → NV12 (BT.601 limited range) conversion for the Media Foundation H.264 encoder.
/// H.264 requires even dimensions; <see cref="ToEven"/> rounds capture sizes down before encoding.
/// </summary>
public static class Nv12Converter
{
    public static (int Width, int Height) ToEven(int width, int height) =>
        (Math.Max(2, width & ~1), Math.Max(2, height & ~1));

    public static int RequiredLength(int width, int height)
    {
        if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0)
            throw new ArgumentException(Localizer.Instance.Get("Video_Error_Nv12Dimensions"));
        return width * height + (width / 2) * (height / 2) * 2;
    }

    /// <summary>Converts a tightly packed top-down BGRA32 buffer into a compact NV12 plane array.</summary>
    public static byte[] ConvertBgraToNv12(byte[] bgra, int width, int height, int stride)
    {
        ArgumentNullException.ThrowIfNull(bgra);
        (width, height) = ToEven(width, height);
        if (stride < width * 4) stride = width * 4;
        int needed = stride * height;
        if (bgra.Length < needed)
            throw new ArgumentException(Localizer.Instance.Format("Video_Error_BgraBufferTooSmall", needed, bgra.Length));

        byte[] nv12 = new byte[RequiredLength(width, height)];
        int uvOffset = width * height;
        int halfW = width / 2, halfH = height / 2;

        for (int y = 0; y < height; y++)
        {
            int row = y * stride;
            int yDest = y * width;
            for (int x = 0; x < width; x++)
            {
                int p = row + x * 4;
                int b = bgra[p], g = bgra[p + 1], r = bgra[p + 2];
                nv12[yDest + x] = ClampByte(16 + ((66 * r + 129 * g + 25 * b + 128) >> 8));
            }
        }

        // Average U/V of each 2x2 block (BT.601 limited range).
        for (int by = 0; by < halfH; by++)
        {
            for (int bx = 0; bx < halfW; bx++)
            {
                int sumU = 0, sumV = 0;
                for (int dy = 0; dy < 2; dy++)
                {
                    int row = (by * 2 + dy) * stride;
                    for (int dx = 0; dx < 2; dx++)
                    {
                        int p = row + (bx * 2 + dx) * 4;
                        int b = bgra[p], g = bgra[p + 1], r = bgra[p + 2];
                        sumU += 128 + ((-38 * r - 74 * g + 112 * b + 128) >> 8);
                        sumV += 128 + ((112 * r - 94 * g - 18 * b + 128) >> 8);
                    }
                }
                int uv = uvOffset + (by * halfW + bx) * 2;
                nv12[uv] = ClampByte((sumU + 2) >> 2);
                nv12[uv + 1] = ClampByte((sumV + 2) >> 2);
            }
        }
        return nv12;
    }

    private static byte ClampByte(int value) => (byte)(value < 0 ? 0 : value > 255 ? 255 : value);
}
