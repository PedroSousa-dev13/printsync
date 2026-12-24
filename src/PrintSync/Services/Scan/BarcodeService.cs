using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using ZXing;
using ZXing.Common;
using ZXing.QrCode;
using ZXing.QrCode.Internal;

namespace PrintSync.Services.Scan;

/// <summary>A decoded QR code or barcode, with its bounding box in original-image coordinates.</summary>
public sealed record DecodedCode(string Text, string Format, RectangleF BoundsInImage);

/// <summary>
/// QR/barcode reading and QR generation via ZXing.Net core (Apache-2.0).
/// Decode downscales large captures for speed and rescales result points back to original coordinates.
/// </summary>
public static class BarcodeService
{
    public const int DefaultScanMaxWidth = 1600;
    public const int MinQrSize = 64;
    public const int MaxQrSize = 1024;
    public const int MaxQrTextLength = 2000;
    public const string FormatQr = "qr";
    public const string FormatAll = "all";

    public static string NormalizeFormats(string? value) =>
        string.Equals(value?.Trim(), FormatAll, StringComparison.OrdinalIgnoreCase)
            ? FormatAll
            : FormatQr;

    /// <summary>
    /// Reads all barcodes in <paramref name="image"/>. Returns an empty list when nothing is found
    /// or when the input cannot be decoded; never throws for ordinary image content.
    /// </summary>
    public static IReadOnlyList<DecodedCode> Decode(
        Bitmap image,
        string formats = FormatQr,
        int maxWidth = DefaultScanMaxWidth)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.Width <= 0 || image.Height <= 0) return [];

        double scale = maxWidth > 0 && image.Width > maxWidth
            ? (double)maxWidth / image.Width
            : 1.0;
        int scanWidth = Math.Max(1, (int)Math.Round(image.Width * scale));
        int scanHeight = Math.Max(1, (int)Math.Round(image.Height * scale));
        double scaleX = (double)image.Width / scanWidth;
        double scaleY = (double)image.Height / scanHeight;

        Bitmap working = scale < 1.0
            ? Resize(image, scanWidth, scanHeight)
            : ToArgb(image);
        try
        {
            byte[] bgra = ExtractBgra32(working);

            var options = new DecodingOptions
            {
                TryHarder = true,
                PossibleFormats = NormalizeFormats(formats) == FormatAll
                    ? null
                    : [BarcodeFormat.QR_CODE]
            };
            var reader = new BarcodeReaderGeneric { Options = options };
            Result[]? results;
            try
            {
                results = reader.DecodeMultiple(bgra, scanWidth, scanHeight, RGBLuminanceSource.BitmapFormat.BGRA32);
            }
            catch
            {
                return [];
            }
            if (results is null || results.Length == 0) return [];

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var decoded = new List<DecodedCode>();
            foreach (Result result in results)
            {
                string text = result.Text ?? "";
                if (text.Length == 0) continue;
                string format = result.BarcodeFormat.ToString();
                string key = $"{format}\u0000{text}";
                if (!seen.Add(key)) continue;
                decoded.Add(new DecodedCode(text, format, ComputeBounds(result.ResultPoints, scaleX, scaleY, scale)));
            }
            return decoded;
        }
        finally
        {
            if (!ReferenceEquals(working, image)) working.Dispose();
        }
    }

    /// <summary>
    /// Renders a QR code with a quiet zone and UTF-8 encoding (so Portuguese accents round-trip).
    /// </summary>
    public static Bitmap GenerateQr(
        string text,
        int size = 200,
        int quietZoneModules = 4,
        Color? foreground = null,
        Color? background = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0 || text.Length > MaxQrTextLength)
            throw new ArgumentOutOfRangeException(nameof(text), $"QR text must be 1..{MaxQrTextLength} characters.");
        size = Math.Clamp(size, MinQrSize, MaxQrSize);
        quietZoneModules = Math.Clamp(quietZoneModules, 0, 16);

        Color fg = foreground ?? Color.FromArgb(255, 0, 0, 0);
        Color bg = background ?? Color.FromArgb(255, 255, 255, 255);
        var hints = new Dictionary<EncodeHintType, object>
        {
            [EncodeHintType.CHARACTER_SET] = "UTF-8",
            [EncodeHintType.MARGIN] = quietZoneModules,
            [EncodeHintType.ERROR_CORRECTION] = ErrorCorrectionLevel.M
        };
        BitMatrix matrix = new QRCodeWriter().encode(text, BarcodeFormat.QR_CODE, size, size, hints);
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        int fgPixel = ToGdiArgb(fg);
        int bgPixel = ToGdiArgb(bg);
        BitmapData data = bitmap.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < size; y++)
            {
                int row = y * size;
                for (int x = 0; x < size; x++)
                    Marshal.WriteInt32(data.Scan0, (row + x) * sizeof(int), matrix[x, y] ? fgPixel : bgPixel);
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
        return bitmap;
    }

    /// <summary>Only http(s) URLs are eligible to be opened from a QR code (never file:, javascript:, etc.).</summary>
    public static bool TryGetSafeHttpUrl(string? text, out string url)
    {
        url = "";
        if (string.IsNullOrWhiteSpace(text)) return false;
        string trimmed = text.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        url = trimmed;
        return true;
    }

    private static RectangleF ComputeBounds(IList<ResultPoint>? points, double scaleX, double scaleY, double scale)
    {
        if (points is null || points.Count == 0) return RectangleF.Empty;
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (ResultPoint p in points)
        {
            minX = Math.Min(minX, p.X);
            minY = Math.Min(minY, p.Y);
            maxX = Math.Max(maxX, p.X);
            maxY = Math.Max(maxY, p.Y);
        }
        float x = (float)(minX * scaleX);
        float y = (float)(minY * scaleY);
        float w = (float)Math.Max(scale, (maxX - minX) * scaleX);
        float h = (float)Math.Max(scale, (maxY - minY) * scaleY);
        return new RectangleF(x, y, w, h);
    }

    private static Bitmap ToArgb(Bitmap image)
    {
        if (image.PixelFormat == PixelFormat.Format32bppArgb) return image;
        var copy = new Bitmap(image.Width, image.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(copy))
        {
            g.Clear(Color.Transparent);
            g.DrawImageUnscaled(image, 0, 0);
        }
        return copy;
    }

    private static Bitmap Resize(Bitmap image, int width, int height)
    {
        var copy = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(copy);
        g.Clear(Color.Transparent);
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
        g.DrawImage(image, new Rectangle(0, 0, width, height));
        return copy;
    }

    private static byte[] ExtractBgra32(Bitmap image)
    {
        BitmapData data = image.LockBits(new Rectangle(0, 0, image.Width, image.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int stride = Math.Abs(data.Stride);
            int bytesPerRow = image.Width * sizeof(int);
            byte[] result = new byte[bytesPerRow * image.Height];
            for (int y = 0; y < image.Height; y++)
            {
                IntPtr row = data.Scan0 + (data.Stride < 0 ? (image.Height - 1 - y) * stride : y * stride);
                Marshal.Copy(row, result, y * bytesPerRow, bytesPerRow);
            }
            return result;
        }
        finally
        {
            image.UnlockBits(data);
        }
    }

    // GDI+ 32bppARGB pixels are stored in memory as BGRA little-endian, matching Color.ToArgb().
    private static int ToGdiArgb(Color c) => c.ToArgb();
}
