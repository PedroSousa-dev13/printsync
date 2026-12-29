using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using PrintSync.Services.Integrations;
using PrintSync.Services.Localization;
using SkiaSharp;

namespace PrintSync.Services.Export;

public enum ExportFormat
{
    Png,
    Jpeg,
    Webp,
    Bmp,
    Tiff
}

public sealed record ImageEncodeOptions
{
    public int JpegQuality { get; init; } = 90;
    public int WebpQuality { get; init; } = 90;
    public int PngCompression { get; init; } = 6;
    public bool ReduceColorsTo256 { get; init; }
    public bool AutoReduceColors { get; init; }
    public string OptimizePngCommand { get; init; } = "";
    public string OptimizePngCommandArguments { get; init; } = "{0}";

    public static ImageEncodeOptions FromSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new ImageEncodeOptions
        {
            JpegQuality = Math.Clamp(settings.JpegQuality, 1, 100),
            WebpQuality = Math.Clamp(settings.WebpQuality, 1, 100),
            PngCompression = Math.Clamp(settings.PngCompression, 0, 9),
            ReduceColorsTo256 = settings.ReduceColorsTo256,
            AutoReduceColors = settings.AutoReduceColors,
            OptimizePngCommand = settings.OptimizePngCommand ?? "",
            OptimizePngCommandArguments = string.IsNullOrWhiteSpace(settings.OptimizePngCommandArguments)
                ? "{0}" : settings.OptimizePngCommandArguments
        };
    }

    public ImageEncodeOptions WithQuality(ExportFormat format, int quality)
    {
        quality = Math.Clamp(quality, 1, 100);
        return format == ExportFormat.Jpeg
            ? this with { JpegQuality = quality }
            : format == ExportFormat.Webp
                ? this with { WebpQuality = quality }
                : this;
    }
}

/// <summary>Encodes capture PNG bytes into the export formats supported by PrintSync.</summary>
public static class ImageEncoder
{
    public static ExportFormat Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "jpg" or "jpeg" => ExportFormat.Jpeg,
        "webp" => ExportFormat.Webp,
        "bmp" => ExportFormat.Bmp,
        "tiff" or "tif" => ExportFormat.Tiff,
        _ => ExportFormat.Png
    };

    public static string Extension(ExportFormat format) => format switch
    {
        ExportFormat.Jpeg => "jpg",
        ExportFormat.Webp => "webp",
        ExportFormat.Bmp => "bmp",
        ExportFormat.Tiff => "tiff",
        _ => "png"
    };

    public static string MimeType(ExportFormat format) => format switch
    {
        ExportFormat.Jpeg => "image/jpeg",
        ExportFormat.Webp => "image/webp",
        ExportFormat.Bmp => "image/bmp",
        ExportFormat.Tiff => "image/tiff",
        _ => "image/png"
    };

    public static string DisplayName(ExportFormat format) => format switch
    {
        ExportFormat.Jpeg => "JPEG",
        ExportFormat.Webp => "WebP",
        ExportFormat.Bmp => "BMP",
        ExportFormat.Tiff => "TIFF",
        _ => "PNG"
    };

    /// <summary>Converts a PNG capture to the requested format using default settings.</summary>
    public static byte[] Encode(byte[] pngBytes, ExportFormat format)
    {
        if (format == ExportFormat.Png) return pngBytes;
        return Encode(pngBytes, format, new ImageEncodeOptions());
    }

    public static byte[] Encode(byte[] pngBytes, ExportFormat format, ImageEncodeOptions? options, IProcessRunner? processRunner = null, CancellationToken cancellationToken = default)
    {
        return EncodeCoreAsync(pngBytes, format, options ?? new ImageEncodeOptions(), processRunner, cancellationToken)
            .GetAwaiter().GetResult();
    }

    public static Task<byte[]> EncodeAsync(byte[] pngBytes, ExportFormat format, ImageEncodeOptions? options, IProcessRunner? processRunner = null, CancellationToken cancellationToken = default)
        => EncodeCoreAsync(pngBytes, format, options ?? new ImageEncodeOptions(), processRunner, cancellationToken);

    private static async Task<byte[]> EncodeCoreAsync(byte[] pngBytes, ExportFormat format, ImageEncodeOptions options, IProcessRunner? processRunner, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);
        ct.ThrowIfCancellationRequested();
        switch (format)
        {
            case ExportFormat.Jpeg:
                return await Task.Run(() => EncodeJpeg(pngBytes, options.JpegQuality), ct).ConfigureAwait(false);
            case ExportFormat.Webp:
                return await Task.Run(() => EncodeWebp(pngBytes, options.WebpQuality), ct).ConfigureAwait(false);
            case ExportFormat.Bmp:
                return await Task.Run(() => EncodeBitmap(pngBytes, ImageFormat.Bmp, flattenAlpha: true), ct).ConfigureAwait(false);
            case ExportFormat.Tiff:
                return await Task.Run(() => EncodeBitmap(pngBytes, ImageFormat.Tiff, flattenAlpha: false), ct).ConfigureAwait(false);
            default:
                return await EncodePngAsync(pngBytes, options, processRunner, ct).ConfigureAwait(false);
        }
    }

    private static async Task<byte[]> EncodePngAsync(byte[] pngBytes, ImageEncodeOptions options, IProcessRunner? processRunner, CancellationToken ct)
    {
        bool defaultPngOptions = options.PngCompression == 6 && !options.ReduceColorsTo256 && !options.AutoReduceColors
            && string.IsNullOrWhiteSpace(options.OptimizePngCommand);
        if (defaultPngOptions) return pngBytes;

        byte[] current = pngBytes;
        if (options.ReduceColorsTo256 || options.AutoReduceColors)
        {
            if (PaletteQuantizer.TryEncodeIndexed(current, 256, force: options.ReduceColorsTo256, out byte[]? indexed) && indexed is not null)
                current = indexed;
        }

        if (options.PngCompression != 6)
        {
            int compression = options.PngCompression;
            current = await Task.Run(() => PngCompressor.Compress(current, compression), ct).ConfigureAwait(false);
        }
        else
        {
            current = PngSanitizer.Strip(current);
        }

        if (!string.IsNullOrWhiteSpace(options.OptimizePngCommand) && processRunner is not null)
            current = await OptimizePngHook.ApplyAsync(current, options.OptimizePngCommand, options.OptimizePngCommandArguments, processRunner, ct).ConfigureAwait(false);

        return current;
    }

    private static byte[] EncodeBitmap(byte[] pngBytes, ImageFormat format, bool flattenAlpha)
    {
        using var source = new Bitmap(new MemoryStream(pngBytes, writable: false));
        using var target = new Bitmap(source.Width, source.Height, flattenAlpha ? PixelFormat.Format24bppRgb : PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(target))
        {
            if (flattenAlpha) g.Clear(Color.White);
            else g.Clear(Color.Transparent);
            g.DrawImage(source, 0, 0, source.Width, source.Height);
        }
        using var ms = new MemoryStream();
        target.Save(ms, format);
        return ms.ToArray();
    }

    private static byte[] EncodeJpeg(byte[] pngBytes, int quality)
    {
        quality = Math.Clamp(quality, 1, 100);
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
            parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
            flattened.Save(ms, codec, parameters);
        }
        return ms.ToArray();
    }

    private static byte[] EncodeWebp(byte[] pngBytes, int quality)
    {
        quality = Math.Clamp(quality, 1, 100);
        using SKBitmap bitmap = SKBitmap.Decode(pngBytes)
            ?? throw new InvalidOperationException(Localizer.Instance.Get("Error_ImageDecodeForWebp"));
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Webp, quality)
            ?? throw new InvalidOperationException(Localizer.Instance.Get("Error_WebpEncodeFailed"));
        return data.ToArray();
    }
}

/// <summary>Single source of truth for SaveFileDialog format filters (avoids FilterIndex drift).</summary>
public static class SaveDialogFormats
{
    public static readonly ExportFormat[] Available =
        [ExportFormat.Png, ExportFormat.Jpeg, ExportFormat.Webp, ExportFormat.Bmp, ExportFormat.Tiff];

    public static string BuildFilter() =>
        string.Join("|", Available.Select(f => $"{ImageEncoder.DisplayName(f)} (*.{ImageEncoder.Extension(f)})|*.{ImageEncoder.Extension(f)}"));

    public static int GetFilterIndex(ExportFormat format)
    {
        int index = Array.IndexOf(Available, format);
        return index >= 0 ? index + 1 : 1;
    }

    public static ExportFormat GetFormatAtFilterIndex(int filterIndex)
    {
        int index = filterIndex - 1;
        return index >= 0 && index < Available.Length ? Available[index] : ExportFormat.Png;
    }

    public static ExportFormat FormatForExtension(string? path, ExportFormat fallback) =>
        Path.GetExtension(path)?.ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => ExportFormat.Jpeg,
            ".webp" => ExportFormat.Webp,
            ".bmp" => ExportFormat.Bmp,
            ".tif" or ".tiff" => ExportFormat.Tiff,
            ".png" => ExportFormat.Png,
            _ => fallback
        };

    public static string NormalizePath(string path, ExportFormat selectedFormat)
    {
        string? ext = Path.GetExtension(path)?.ToLowerInvariant();
        bool knownExt = ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".tif" or ".tiff";
        ExportFormat effective = knownExt ? FormatForExtension(path, selectedFormat) : selectedFormat;
        string canonical = "." + ImageEncoder.Extension(effective);
        if (string.Equals(ext, canonical, StringComparison.OrdinalIgnoreCase)) return path;
        return Path.ChangeExtension(path, canonical);
    }
}
