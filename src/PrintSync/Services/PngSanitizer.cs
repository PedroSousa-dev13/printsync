using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace PrintSync.Services;

/// <summary>
/// Removes ancillary PNG chunks (text, EXIF/eXIf, timestamps, colour profiles, etc.)
/// so exported captures carry no embedded metadata. Only critical chunks and tRNS are kept.
/// </summary>
public static class PngSanitizer
{
    private static readonly byte[] Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static byte[] Strip(byte[] png)
    {
        if (png.Length < 8) return png;
        for (int i = 0; i < Signature.Length; i++)
            if (png[i] != Signature[i]) return png;

        using var output = new MemoryStream(png.Length);
        output.Write(Signature, 0, Signature.Length);

        int pos = 8;
        while (pos + 12 <= png.Length)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(pos, 4));
            if (length > int.MaxValue - 12) break;
            int total = 12 + (int)length;
            if (pos + total > png.Length) break;

            string type = Encoding.ASCII.GetString(png, pos + 4, 4);
            bool critical = (png[pos + 4] & 0x20) == 0;
            bool keep = critical || type == "tRNS";
            if (keep) output.Write(png, pos, total);

            pos += total;
            if (type == "IEND") break;
        }

        return output.ToArray();
    }
}
