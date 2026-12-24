using System.Drawing;
using System.IO;
using PrintSync.Services.Export;
using PrintSync.Services.Integrations;

namespace PrintSync.Services.Cli;

public sealed record CliCaptureWriteResult(
    bool Written,
    int ExitCode,
    string FullPath,
    ExportFormat Format,
    string? Error)
{
    public string FormatExtension => ImageEncoder.Extension(Format);
}

/// <summary>
/// Pure, headless-testable writer for CLI captures. Encodes in the format requested by the
/// --out extension (falling back to the configured ExportFormat) and never overwrites an
/// existing file unless Force is specified. Counter advancement happens in memory only on success.
/// </summary>
public static class CliCaptureWriter
{
    public static ExportFormat ResolveFormat(string? outputPath, AppSettings settings, string? explicitFormat = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitFormat)) return ImageEncoder.Parse(explicitFormat);
        if (!string.IsNullOrWhiteSpace(outputPath))
        {
            string ext = Path.GetExtension(outputPath).ToLowerInvariant();
            if (ext is ".jpg" or ".jpeg") return ExportFormat.Jpeg;
            if (ext == ".webp") return ExportFormat.Webp;
            if (ext == ".bmp") return ExportFormat.Bmp;
            if (ext is ".tif" or ".tiff") return ExportFormat.Tiff;
            if (ext == ".png") return ExportFormat.Png;
        }
        return ImageEncoder.Parse(settings.ExportFormat);
    }

    public static CliCaptureWriteResult Write(Bitmap bitmap, CliOptions options, AppSettings settings, string? exportsDirectory = null)
    {
        ExportFormat format = ResolveFormat(options.OutputPath, settings, options.Format);
        string extension = ImageEncoder.Extension(format);
        string fullPath;

        if (!string.IsNullOrWhiteSpace(options.OutputPath))
        {
            string requested = Path.GetFullPath(options.OutputPath);
            // Normalise the extension to the real encoded format so a PNG is never saved under .jpg.
            fullPath = Path.ChangeExtension(requested, extension);
        }
        else
        {
            string name = settings.BuildFileName(DateTime.Now, advanceCounter: false) + "." + extension;
            string targetDir = string.IsNullOrWhiteSpace(exportsDirectory)
                ? settings.EffectiveOutputDirectory
                : exportsDirectory;
            fullPath = Path.GetFullPath(Path.Combine(targetDir, name));
        }

        if (!options.Force && File.Exists(fullPath))
        {
            return new CliCaptureWriteResult(false, 3, fullPath, format, "file_exists");
        }

        ImageEncodeOptions encodeOptions = ImageEncodeOptions.FromSettings(settings);
        if (options.Quality is int quality)
            encodeOptions = encodeOptions with { JpegQuality = Math.Clamp(quality, 1, 100), WebpQuality = Math.Clamp(quality, 1, 100) };
        byte[] bytes = ImageEncoder.Encode(ScreenCapture.ToPng(bitmap), format, encodeOptions, new ProcessRunner());
        string? dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllBytes(fullPath, bytes);

        if (options.OutputPath is null && settings.TemplateUsesCounter)
        {
            settings.AdvanceFilenameCounter();
        }

        return new CliCaptureWriteResult(true, 0, fullPath, format, null);
    }
}
