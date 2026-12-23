using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using SkiaSharp;

namespace PrintSync.Services.Export;

public enum ExportFormat
{
    Png,
    Jpeg,
    Webp
}

/// <summary>Encodes capture PNG bytes into the export formats supported by PrintSync.</summary>
public static class ImageEncoder
{
    public static ExportFormat Parse(string? value) => value?.ToLowerInvariant() switch
    {
        "jpg" or "jpeg" => ExportFormat.Jpeg,
        "webp" => ExportFormat.Webp,
        _ => ExportFormat.Png
    };

    public static string Extension(ExportFormat format) => format switch
    {
        ExportFormat.Jpeg => "jpg",
        ExportFormat.Webp => "webp",
        _ => "png"
    };

    public static string MimeType(ExportFormat format) => format switch
    {
        ExportFormat.Jpeg => "image/jpeg",
        ExportFormat.Webp => "image/webp",
        _ => "image/png"
    };

    public static string DisplayName(ExportFormat format) => format switch
    {
        ExportFormat.Jpeg => "JPEG",
        ExportFormat.Webp => "WebP",
        _ => "PNG"
    };

    /// <summary>Converts a PNG capture to the requested format. PNG bytes are already sanitized and pass through.</summary>
    public static byte[] Encode(byte[] pngBytes, ExportFormat format)
    {
        return format switch
        {
            ExportFormat.Png => pngBytes,
            ExportFormat.Jpeg => EncodeJpeg(pngBytes),
            ExportFormat.Webp => EncodeWebp(pngBytes),
            _ => pngBytes
        };
    }

    private static byte[] EncodeJpeg(byte[] pngBytes)
    {
        using var source = new Bitmap(new MemoryStream(pngBytes, writable: false));
        // JPEG has no alpha channel; flatten onto white so transparent corners do not turn black.
        using var flattened = new Bitmap(source.Width, source.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(flattened))
        {
            g.Clear(Color.White);
            g.DrawImage(source, 0, 0, source.Width, source.Height);
        }

        ImageCodecInfo? codec = ImageCodecInfo.GetImageEncoders()
            .FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var ms = new MemoryStream();
        if (codec is null)
        {
            flattened.Save(ms, ImageFormat.Jpeg);
        }
        else
        {
            using var parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 90L);
            flattened.Save(ms, codec, parameters);
        }
        return ms.ToArray();
    }

    private static byte[] EncodeWebp(byte[] pngBytes)
    {
        using SKBitmap bitmap = SKBitmap.Decode(pngBytes)
            ?? throw new InvalidOperationException("Could not decode the capture for WebP export.");
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Webp, 90)
            ?? throw new InvalidOperationException("WebP encoding failed.");
        return data.ToArray();
    }
}
