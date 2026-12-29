using System.IO;
using PrintSync.Services.Export;
using PrintSync.Services.Integrations;
using PrintSync.Services.Localization;

namespace PrintSync.Services.Destinations;

/// <summary>Writes an original capture to the configured output folder without replacing an existing file.</summary>
public static class AutomaticCaptureSaveService
{
    private const int CollisionRetries = 32;

    /// <summary>
    /// Returns null when disabled. On success, updates the context and settings in memory;
    /// the caller persists the settings after the capture is saved.
    /// </summary>
    public static async Task<string?> SaveAsync(ExportContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        AppSettings settings = context.Settings;
        if (!settings.AutoSaveCapturesToFolder) return null;
        cancellationToken.ThrowIfCancellationRequested();
        if (context.PngBytes.Length == 0) throw new InvalidDataException(Localizer.Instance.Get("Error_CaptureNoImageData"));

        string directory = Path.GetFullPath(settings.EffectiveOutputDirectory);
        Directory.CreateDirectory(directory);
        string baseName = DestinationSaveHelper.BuildBaseName(settings, context);
        ExportFormat format = ImageEncoder.Parse(settings.ExportFormat);
        string extension = "." + ImageEncoder.Extension(format);
        byte[] sourcePng = context.PngBytes;
        byte[] encoded = await ImageEncoder.EncodeAsync(sourcePng, format, ImageEncodeOptions.FromSettings(settings),
            new ProcessRunner(), cancellationToken);

        string tempPath = Path.Combine(directory, $".printsync-{Guid.NewGuid():N}.tmp");
        bool tempCreated = false;
        try
        {
            await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 81920, options: FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                tempCreated = true;
                await stream.WriteAsync(encoded, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            for (int attempt = 0; attempt < CollisionRetries; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string path = OutputPathResolver.Resolve(directory, baseName, extension,
                    OutputPathResolver.AutoRename, File.Exists)
                    ?? throw new IOException(Localizer.Instance.Get("Error_CaptureNoAvailableFilename"));
                try
                {
                    File.Move(tempPath, path, overwrite: false);
                    tempCreated = false;
                    context.RecordAutomaticSave(path, sourcePng);
                    DestinationSaveHelper.RecordAfterExport(settings, path);
                    return path;
                }
                catch (IOException) when (File.Exists(path))
                {
                    // Another writer claimed the name after resolution; try the next available one.
                }
            }

            throw new IOException(Localizer.Instance.Get("Error_CaptureReserveFilenameFailed"));
        }
        finally
        {
            if (tempCreated)
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }
}
