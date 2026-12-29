using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using PrintSync.Services.Localization;

namespace PrintSync.Services.Export;

/// <summary>
/// Minimal dependency-free animated GIF89a encoder: 256-colour uniform palette (6x7x6 levels + 4 greys)
/// and LZW compression, NETSCAPE2.0 infinite loop extension and per-frame Graphic Control Extension.
/// </summary>
public static class GifEncoder
{
    public const int PaletteSize = 256;

    public static byte[] Encode(IReadOnlyList<Bitmap> frames, int delayCentiseconds = 10)
    {
        if (frames is null || frames.Count == 0) throw new ArgumentException(Localizer.Instance.Get("Gif_Error_NoFrames"), nameof(frames));
        int width = frames[0].Width;
        int height = frames[0].Height;
        if (width < 1 || height < 1 || width > ushort.MaxValue || height > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(frames), Localizer.Instance.Get("Gif_Error_DimensionsOutOfBounds"));

        delayCentiseconds = Math.Clamp(delayCentiseconds, 2, 65535);
        byte[] palette = BuildPaletteBytes();

        using var ms = new MemoryStream();
        void WriteBytes(params byte[] bytes) => ms.Write(bytes, 0, bytes.Length);
        void WriteUInt16(int value)
        {
            ms.WriteByte((byte)(value & 0xFF));
            ms.WriteByte((byte)((value >> 8) & 0xFF));
        }

        // Header + Logical Screen Descriptor (global 256-colour table, 8-bit colour resolution).
        WriteBytes(Encoding.ASCII.GetBytes("GIF89a"));
        WriteUInt16(width);
        WriteUInt16(height);
        WriteBytes(0xF7, 0x00, 0x00);
        ms.Write(palette, 0, palette.Length);

        // NETSCAPE2.0 application extension: loop forever.
        WriteBytes(0x21, 0xFF, 0x0B);
        WriteBytes(Encoding.ASCII.GetBytes("NETSCAPE2.0"));
        WriteBytes(0x03, 0x01, 0x00, 0x00, 0x00);

        for (int f = 0; f < frames.Count; f++)
        {
            Bitmap frame = frames[f];
            byte[] pixels = frame.Width == width && frame.Height == height ? Quantize(frame) : Quantize(Resize(frame, width, height));

            // Graphic Control Extension: disposal = 1 (keep previous), no transparency.
            WriteBytes(0x21, 0xF9, 0x04, 0x04);
            WriteUInt16(delayCentiseconds);
            WriteBytes(0x00, 0x00);

            // Image Descriptor: full frame, global palette.
            WriteBytes(0x2C);
            WriteUInt16(0);
            WriteUInt16(0);
            WriteUInt16(width);
            WriteUInt16(height);
            WriteBytes(0x00);

            // LZW minimum code size 8.
            WriteBytes(0x08);
            byte[] compressed = LzwCompress(pixels, 8);
            for (int offset = 0; offset < compressed.Length; offset += 255)
            {
                int chunk = Math.Min(255, compressed.Length - offset);
                WriteBytes((byte)chunk);
                ms.Write(compressed, offset, chunk);
            }
            WriteBytes(0x00); // Block terminator

        }

        WriteBytes(0x3B); // Trailer
        return ms.ToArray();
    }

    internal static byte[] BuildPaletteBytes()
    {
        var bytes = new byte[PaletteSize * 3];
        int p = 0;
        // 6 x 7 x 6 = 252 colour grid.
        for (int r = 0; r < 6; r++)
            for (int g = 0; g < 7; g++)
                for (int b = 0; b < 6; b++)
                {
                    bytes[p++] = (byte)(r * 255 / 5);
                    bytes[p++] = (byte)(g * 255 / 6);
                    bytes[p++] = (byte)(b * 255 / 5);
                }
        // Last 4 entries: pure white, black and two extra greys (indices 252-255).
        int[] greys = [255, 0, 128, 64];
        foreach (int v in greys)
        {
            bytes[p++] = (byte)v;
            bytes[p++] = (byte)v;
            bytes[p++] = (byte)v;
        }
        return bytes;
    }

    public static byte[] Quantize(Bitmap bmp)
    {
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var result = new byte[bmp.Width * bmp.Height];
        try
        {
            var row = new byte[bmp.Width * 4];
            for (int y = 0; y < bmp.Height; y++)
            {
                IntPtr ptr = IntPtr.Add(data.Scan0, y * data.Stride);
                System.Runtime.InteropServices.Marshal.Copy(ptr, row, 0, row.Length);
                for (int x = 0; x < bmp.Width; x++)
                {
                    int o = x * 4;
                    int r = row[o + 2] * 5 / 255;
                    int g = row[o + 1] * 6 / 255;
                    int b = row[o] * 5 / 255;
                    result[y * bmp.Width + x] = (byte)(r * 42 + g * 6 + b);
                }
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        return result;
    }

    public static byte[] LzwCompress(byte[] pixels, int minCodeSize)
    {
        int clearCode = 1 << minCodeSize;
        int eoiCode = clearCode + 1;
        var dict = new Dictionary<(int Prefix, byte Suffix), int>();
        var codes = new List<(int Code, int BitSize)>();

        int codeSize = minCodeSize + 1;
        int nextCode = eoiCode + 1;
        codes.Add((clearCode, codeSize));

        if (pixels.Length == 0)
        {
            codes.Add((eoiCode, codeSize));
        }
        else
        {
            int prefix = pixels[0];
            for (int i = 1; i < pixels.Length; i++)
            {
                byte suffix = pixels[i];
                var key = (prefix, suffix);
                if (dict.TryGetValue(key, out int found))
                {
                    prefix = found;
                }
                else
                {
                    codes.Add((prefix, codeSize));
                    if (nextCode < 4096)
                    {
                        dict[key] = nextCode++;
                        if (nextCode > (1 << codeSize) && codeSize < 12) codeSize++;
                    }
                    else
                    {
                        codes.Add((clearCode, codeSize));
                        dict.Clear();
                        nextCode = eoiCode + 1;
                        codeSize = minCodeSize + 1;
                    }
                    prefix = suffix;
                }
            }
            codes.Add((prefix, codeSize));
            codes.Add((eoiCode, codeSize));
        }

        using var output = new MemoryStream();
        uint buffer = 0;
        int bits = 0;
        foreach ((int code, int bitSize) in codes)
        {
            buffer |= (uint)code << bits;
            bits += bitSize;
            while (bits >= 8)
            {
                output.WriteByte((byte)(buffer & 0xFF));
                buffer >>= 8;
                bits -= 8;
            }
        }
        if (bits > 0) output.WriteByte((byte)(buffer & 0xFF));
        return output.ToArray();
    }

    private static Bitmap Resize(Bitmap source, int width, int height)
    {
        var resized = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(resized)) g.DrawImage(source, 0, 0, width, height);
        return resized;
    }
}
