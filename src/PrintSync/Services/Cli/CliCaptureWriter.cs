using System.Drawing;
using System.IO;
using PrintSync.Services.Export;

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
    public static ExportFormat ResolveFormat(string? outputPath, AppSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(outputPath))
        {
            string ext = Path.GetExtension(outputPath).ToLowerInvariant();
            if (ext is ".jpg" or ".jpeg") return ExportFormat.Jpeg;
            if (ext == ".webp") return ExportFormat.Webp;
            if (ext == ".png") return ExportFormat.Png;
        }
        return ImageEncoder.Parse(settings.ExportFormat);
    }

    public static CliCaptureWriteResult Write(Bitmap bitmap, CliOptions options, AppSettings settings, string? exportsDirectory = null)
    {
        ExportFormat format = ResolveFormat(options.OutputPath, settings);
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
                ? Path.Combine(AppSettings.DataDirectory, "Exports")
                : exportsDirectory;
            fullPath = Path.GetFullPath(Path.Combine(targetDir, name));
        }

        if (!options.Force && File.Exists(fullPath))
        {
            return new CliCaptureWriteResult(false, 3, fullPath, format, "file_exists");
        }

        byte[] bytes = ImageEncoder.Encode(ScreenCapture.ToPng(bitmap), format);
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
