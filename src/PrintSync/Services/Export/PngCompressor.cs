using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using PrintSync.Services.Localization;

namespace PrintSync.Services.Export;

/// <summary>
/// Lossless PNG IDAT recompression. Rebuilds only critical chunks (IHDR, PLTE, IDAT, IEND) plus tRNS,
/// preserving palette indices and 8-bit indexed color type while changing zlib compression level.
/// </summary>
public static class PngCompressor
{
    private static readonly byte[] Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private const long MaxInflatedBytes = 512L * 1024 * 1024;

    public static byte[] Compress(byte[] png, int level)
    {
        ArgumentNullException.ThrowIfNull(png);
        if (png.Length < 45 || !png.AsSpan(0, 8).SequenceEqual(Signature)) return png;

        byte[]? ihdr = null, plte = null, trns = null;
        using var idat = new MemoryStream();
        int pos = 8;
        bool foundIend = false;
        while (pos + 12 <= png.Length)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(pos, 4));
            if (length > int.MaxValue - 12) return png;
            int total = 12 + (int)length;
            if (pos + total > png.Length) return png;

            string type = System.Text.Encoding.ASCII.GetString(png, pos + 4, 4);
            ReadOnlySpan<byte> chunkData = png.AsSpan(pos + 8, (int)length);
            switch (type)
            {
                case "IHDR": ihdr = chunkData.ToArray(); break;
                case "PLTE": plte = chunkData.ToArray(); break;
                case "tRNS": trns = chunkData.ToArray(); break;
                case "IDAT": idat.Write(chunkData); break;
                case "IEND": foundIend = true; break;
            }
            pos += total;
            if (foundIend) break;
        }

        if (ihdr is null || ihdr.Length != 13 || idat.Length == 0 || !foundIend) return png;

        byte[] raw;
        try
        {
            raw = Inflate(idat.ToArray());
            using var compressed = new MemoryStream();
            using (var zlib = new ZLibStream(compressed, MapCompressionLevel(level), leaveOpen: true))
                zlib.Write(raw, 0, raw.Length);
            byte[] compressedBytes = compressed.ToArray();

            using var output = new MemoryStream(png.Length);
            output.Write(Signature, 0, Signature.Length);
            WriteChunk(output, "IHDR", ihdr);
            if (plte is not null) WriteChunk(output, "PLTE", plte);
            if (trns is not null) WriteChunk(output, "tRNS", trns);
            WriteChunk(output, "IDAT", compressedBytes);
            WriteChunk(output, "IEND", Array.Empty<byte>());
            return PngSanitizer.Strip(output.ToArray());
        }
        catch
        {
            return png;
        }
    }

    private static byte[] Inflate(byte[] compressedZlib)
    {
        using var input = new MemoryStream(compressedZlib, writable: false);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        byte[] buffer = new byte[81920];
        int read;
        while ((read = zlib.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (output.Length + read > MaxInflatedBytes) throw new InvalidDataException(Localizer.Instance.Get("Png_Error_DataTooLarge"));
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static CompressionLevel MapCompressionLevel(int level) => Math.Clamp(level, 0, 9) switch
    {
        0 => CompressionLevel.NoCompression,
        1 => CompressionLevel.Fastest,
        <= 6 => CompressionLevel.Optimal,
        _ => CompressionLevel.SmallestSize
    };

    private static void WriteChunk(Stream output, string type, byte[] data)
    {
        Span<byte> lengthBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(lengthBytes, (uint)data.Length);
        output.Write(lengthBytes);

        Span<byte> typeBytes = stackalloc byte[4];
        for (int i = 0; i < 4; i++) typeBytes[i] = (byte)type[i];
        output.Write(typeBytes);
        output.Write(data, 0, data.Length);

        uint crc = ComputeCrc32(typeBytes, data);
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        output.Write(crcBytes);
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in type) crc = Step(crc, b);
        foreach (byte b in data) crc = Step(crc, b);
        return ~crc;
    }

    private static uint Step(uint crc, byte value)
    {
        crc ^= value;
        for (int i = 0; i < 8; i++)
            crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        return crc;
    }
}
