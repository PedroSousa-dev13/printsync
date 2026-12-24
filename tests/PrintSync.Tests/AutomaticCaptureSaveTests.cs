using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using Microsoft.Data.Sqlite;
using PrintSync.Services;
using PrintSync.Services.Destinations;
using PrintSync.Services.Export;

namespace PrintSync.Tests;

public sealed class AutomaticCaptureSaveTests
{
    [Fact]
    public void AutomaticSavingDefaultsOnForNewAndExistingSettings()
    {
        using var folder = new TemporaryFolder();
        string settingsPath = Path.Combine(folder.Path, "settings.json");
        File.WriteAllText(settingsPath, "{\"PostCaptureMode\":\"preview\"}");

        Assert.True(new AppSettings().AutoSaveCapturesToFolder);
        Assert.True(AppSettings.Load(settingsPath).AutoSaveCapturesToFolder);
        Assert.Equal("PrintSync-Captures", Path.GetFileName(AppSettings.DefaultOutputDirectory));

        File.WriteAllText(settingsPath, "{\"AutoSaveCapturesToFolder\":false}");
        Assert.False(AppSettings.Load(settingsPath).AutoSaveCapturesToFolder);
    }

    [Fact]
    public async Task DisabledSavingDoesNotCreateTheOutputFolder()
    {
        using var folder = new TemporaryFolder();
        var settings = NewSettings(Path.Combine(folder.Path, "captures"));
        settings.AutoSaveCapturesToFolder = false;
        ExportContext context = NewContext(settings, Color.Red);

        Assert.Null(await AutomaticCaptureSaveService.SaveAsync(context));
        Assert.False(Directory.Exists(settings.OutputDirectory));
        Assert.Null(context.OutputPath);
        Assert.Equal(1, settings.FilenameCounter);
    }

    [Theory]
    [InlineData("png")]
    [InlineData("jpg")]
    [InlineData("webp")]
    public async Task SavesIntoConfiguredFolderWithTheSelectedFormat(string format)
    {
        using var folder = new TemporaryFolder();
        var settings = NewSettings(Path.Combine(folder.Path, "captures"));
        settings.ExportFormat = format;
        settings.FilenameTemplate = "capture_{counter:000}";
        settings.FilenameCounter = 7;
        ExportContext context = NewContext(settings, Color.Red);

        string? path = await AutomaticCaptureSaveService.SaveAsync(context);

        Assert.NotNull(path);
        Assert.Equal($"capture_007.{format}", Path.GetFileName(path));
        Assert.Equal(settings.OutputDirectory, Path.GetDirectoryName(path));
        Assert.Equal(path, context.OutputPath);
        Assert.Equal(path, settings.LastExportedFilePath);
        Assert.Equal(8, settings.FilenameCounter);
        byte[] bytes = File.ReadAllBytes(path);
        if (format == "png") Assert.Equal(context.PngBytes, bytes);
        if (format == "jpg") Assert.Equal(new byte[] { 0xFF, 0xD8 }, bytes.Take(2));
        if (format == "webp")
        {
            Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
            Assert.Equal("WEBP", System.Text.Encoding.ASCII.GetString(bytes, 8, 4));
        }
        Assert.Empty(Directory.GetFiles(settings.OutputDirectory, "*.tmp"));
    }

    [Fact]
    public async Task ExistingFilesArePreservedEvenWhenDirectSavePolicyIsOverwrite()
    {
        using var folder = new TemporaryFolder();
        var settings = NewSettings(Path.Combine(folder.Path, "captures"));
        settings.FilenameTemplate = "capture";
        settings.OutputFileIfExists = AppSettings.FilePolicyOverwrite;
        Directory.CreateDirectory(settings.OutputDirectory);
        string existing = Path.Combine(settings.OutputDirectory, "capture.png");
        byte[] previousContents = [1, 2, 3, 4];
        File.WriteAllBytes(existing, previousContents);

        string? result = await AutomaticCaptureSaveService.SaveAsync(NewContext(settings, Color.Blue));

        Assert.Equal("capture (1).png", Path.GetFileName(result));
        Assert.Equal(previousContents, File.ReadAllBytes(existing));
        Assert.True(File.Exists(result));
    }

    [Fact]
    public async Task DirectSaveReusesAutomaticFileAndWritesEditedContentSeparately()
    {
        using var folder = new TemporaryFolder();
        var settings = NewSettings(Path.Combine(folder.Path, "captures"));
        settings.FilenameTemplate = "capture_{counter:000}";
        ExportContext context = NewContext(settings, Color.Red);
        byte[] original = context.PngBytes;
        string? automaticPath = await AutomaticCaptureSaveService.SaveAsync(context);
        var handler = new SaveDirectDestinationHandler(DestinationSaveHelper.RecordAfterExport);

        context.UpdateImage(original.ToArray(), 16, 12);
        DestinationResult reused = await handler.ExecuteAsync(context, CancellationToken.None);
        Assert.Equal(automaticPath, reused.OutputPath);
        Assert.Equal(2, settings.FilenameCounter);
        Assert.Single(Directory.GetFiles(settings.OutputDirectory, "*.png"));

        byte[] edited = MakePng(Color.Blue);
        context.UpdateImage(edited, 16, 12);
        Assert.Null(context.OutputPath);
        DestinationResult second = await handler.ExecuteAsync(context, CancellationToken.None);
        Assert.True(second.Success);
        Assert.NotEqual(automaticPath, second.OutputPath);
        Assert.Equal(original, File.ReadAllBytes(automaticPath!));
        Assert.Equal(edited, File.ReadAllBytes(second.OutputPath!));
        Assert.Equal(3, settings.FilenameCounter);
    }

    [Fact]
    public async Task ConcurrentCapturesNeverOverwriteEachOther()
    {
        using var folder = new TemporaryFolder();
        var settings = NewSettings(Path.Combine(folder.Path, "captures"));
        settings.FilenameTemplate = "capture";
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ExportContext[] contexts = Enumerable.Range(0, 12)
            .Select(i => NewContext(settings, Color.FromArgb(255, i * 10, 0, 0))).ToArray();
        Task<string?>[] tasks = contexts.Select(context => Task.Run(async () =>
        {
            await start.Task;
            return await AutomaticCaptureSaveService.SaveAsync(context);
        })).ToArray();

        start.SetResult();
        string?[] paths = await Task.WhenAll(tasks);
        Assert.Equal(contexts.Length, paths.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        for (int i = 0; i < contexts.Length; i++)
            Assert.Equal(contexts[i].PngBytes, File.ReadAllBytes(paths[i]!));
        Assert.Empty(Directory.GetFiles(settings.OutputDirectory, "*.tmp"));
    }

    [Fact]
    public async Task FailureAndCancellationDoNotChangeCountersOrCreatePartialFiles()
    {
        using var folder = new TemporaryFolder();
        string existingFile = Path.Combine(folder.Path, "occupied");
        File.WriteAllText(existingFile, "keep this");
        var settings = NewSettings(Path.Combine(existingFile, "captures"));
        settings.FilenameTemplate = "capture_{counter:000}";
        ExportContext context = NewContext(settings, Color.Green);

        await Assert.ThrowsAnyAsync<IOException>(() => AutomaticCaptureSaveService.SaveAsync(context));
        Assert.Equal("keep this", File.ReadAllText(existingFile));
        Assert.Null(context.OutputPath);
        Assert.Equal(1, settings.FilenameCounter);

        settings.OutputDirectory = Path.Combine(folder.Path, "cancelled");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AutomaticCaptureSaveService.SaveAsync(context, cancelled.Token));
        Assert.False(Directory.Exists(settings.OutputDirectory));
        Assert.Null(context.OutputPath);
        Assert.Equal(1, settings.FilenameCounter);
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("webp")]
    public void LastExportedImageCanBeReopenedAfterItsInputStreamIsClosed(string format)
    {
        using var folder = new TemporaryFolder();
        string path = Path.Combine(folder.Path, "capture." + format);
        File.WriteAllBytes(path, ImageEncoder.Encode(MakePng(Color.Red), ImageEncoder.Parse(format)));

        using Bitmap loaded = ScreenCapture.LoadBitmapAnyFormat(path);
        byte[] png = ScreenCapture.ToPng(loaded);
        using var stream = new MemoryStream(png, writable: false);
        using var decoded = new Bitmap(stream);
        Color pixel = decoded.GetPixel(8, 6);
        Assert.True(pixel.R > 200 && pixel.G < 40 && pixel.B < 40);
    }

    private static AppSettings NewSettings(string outputDirectory) => new()
    {
        OutputDirectory = outputDirectory,
        ExportFormat = AppSettings.ExportPng,
        FilenameTemplate = "capture",
        CopyPathToClipboardOnSave = false
    };

    private static ExportContext NewContext(AppSettings settings, Color color) => new()
    {
        Settings = settings,
        PngBytes = MakePng(color),
        Width = 16,
        Height = 12,
        Mode = "region"
    };

    private static byte[] MakePng(Color color)
    {
        using var bitmap = new Bitmap(16, 12, PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(bitmap)) graphics.Clear(color);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private sealed class TemporaryFolder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PrintSync-AutoSave-" + Guid.NewGuid().ToString("N"));
        public TemporaryFolder() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}

public sealed class HistoryStoreWriteReliabilityTests
{
    [Fact]
    public void FailedDatabaseInsertRemovesOnlyTheNewUnindexedFile()
    {
        string root = Path.Combine(Path.GetTempPath(), "PrintSync-History-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var history = new HistoryStore(10, root);
            byte[] first = [1, 2, 3];
            byte[] second = [4, 5, 6];
            CaptureRecord one = history.Add(first, 1, 1, "region", "one");
            CaptureRecord two = history.Add(second, 1, 1, "region", "two");
            Assert.NotEqual(one.FilePath, two.FilePath);

            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(root, "history.db"), Pooling = false
            }.ToString()))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "DROP TABLE captures;";
                command.ExecuteNonQuery();
            }

            Assert.Throws<SqliteException>(() => history.Add([7, 8, 9], 1, 1, "region", "failed"));
            Assert.Equal(first, File.ReadAllBytes(one.FilePath));
            Assert.Equal(second, File.ReadAllBytes(two.FilePath));
            Assert.Equal(2, Directory.GetFiles(history.LibraryDirectory, "*.png").Length);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
