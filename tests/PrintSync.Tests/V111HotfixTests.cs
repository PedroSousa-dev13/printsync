using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Text.Json;
using PrintSync.Services;
using PrintSync.Services.Cli;
using PrintSync.Services.Editor;
using PrintSync.Services.Export;

namespace PrintSync.Tests;

public sealed class V111AppSettingsCounterTests : IDisposable
{
    private readonly string _dir;

    public V111AppSettingsCounterTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "PrintSyncV111Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void Counter_PreviewDoesNotConsume_AdvanceConsumesInMemory()
    {
        var settings = new AppSettings { FilenameTemplate = "shot_{counter}", FilenameCounter = 4 };
        var when = new DateTime(2026, 12, 23, 10, 0, 0);

        Assert.Equal("shot_4", settings.BuildFileName(when));
        Assert.Equal(4, settings.FilenameCounter);
        Assert.Equal("shot_4", settings.BuildFileName(when));
        Assert.Equal(4, settings.FilenameCounter);

        Assert.Equal("shot_4", settings.BuildFileName(when, advanceCounter: true));
        Assert.Equal(5, settings.FilenameCounter);
        Assert.Equal("shot_5", settings.BuildFileName(when));
    }

    [Fact]
    public void Counter_SupportsZeroPaddedFormat()
    {
        var settings = new AppSettings { FilenameTemplate = "img_{counter:000}", FilenameCounter = 7 };
        Assert.Equal("img_007", settings.BuildFileName(DateTime.Now));

        settings.FilenameCounter = 12345;
        Assert.Equal("img_12345", settings.BuildFileName(DateTime.Now));
    }

    [Theory]
    [InlineData(42, 42)]
    [InlineData(0, 1)]
    [InlineData(-7, 1)]
    public void Counter_PersistsAtomicallyAndSanitizesOnLoad(int input, int expected)
    {
        string path = Path.Combine(_dir, "nested", "settings.json");
        var settings = new AppSettings { FilenameCounter = input, MaxHistory = 77 };
        settings.Save(path);
        settings.Save(path); // second atomic overwrite must also succeed cleanly

        Assert.True(File.Exists(path));
        Assert.False(File.Exists(path + ".tmp"));

        AppSettings loaded = AppSettings.Load(path);
        Assert.Equal(expected, loaded.FilenameCounter);
        Assert.Equal(77, loaded.MaxHistory);
    }

    [Fact]
    public void Load_MissingFile_ReturnsDefaultsWithoutCreatingFiles()
    {
        string path = Path.Combine(_dir, "does-not-exist.json");
        AppSettings loaded = AppSettings.Load(path);
        Assert.Equal(1, loaded.FilenameCounter);
        Assert.False(File.Exists(path));
    }
}

public sealed class V111CliCaptureWriterTests : IDisposable
{
    private readonly string _dir;

    public V111CliCaptureWriterTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "PrintSyncCliTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static Bitmap MakeBitmap(int w = 32, int h = 16)
    {
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.CornflowerBlue);
        return bmp;
    }

    [Fact]
    public void OutExtension_Jpg_EncodesRealJpegEvenWhenDefaultFormatIsPng()
    {
        var settings = new AppSettings { ExportFormat = AppSettings.ExportPng };
        var options = new CliOptions(CliMode.Capture, "screen", Path.Combine(_dir, "capture.jpg"), 0, null, false);
        using Bitmap bmp = MakeBitmap();

        CliCaptureWriteResult result = CliCaptureWriter.Write(bmp, options, settings);

        Assert.True(result.Written);
        Assert.Equal(0, result.ExitCode);
        Assert.EndsWith(".jpg", result.FullPath);
        byte[] bytes = File.ReadAllBytes(result.FullPath);
        Assert.True(bytes.Length > 4 && bytes[0] == 0xFF && bytes[1] == 0xD8, "Expected JPEG SOI header bytes.");
        using var decoded = new Bitmap(new MemoryStream(bytes));
        Assert.Equal(32, decoded.Width);
    }

    [Fact]
    public void OutExtension_Webp_EncodesRealWebp()
    {
        var settings = new AppSettings { ExportFormat = AppSettings.ExportPng };
        var options = new CliOptions(CliMode.Capture, "screen", Path.Combine(_dir, "capture.webp"), 0, null, false);
        using Bitmap bmp = MakeBitmap();

        CliCaptureWriteResult result = CliCaptureWriter.Write(bmp, options, settings);

        Assert.True(result.Written);
        byte[] bytes = File.ReadAllBytes(result.FullPath);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal("WEBP", Encoding.ASCII.GetString(bytes, 8, 4));
    }

    [Fact]
    public void OutWithoutExtension_UsesConfiguredDefaultFormatAndNormalisesExtension()
    {
        var settings = new AppSettings { ExportFormat = AppSettings.ExportWebp };
        var options = new CliOptions(CliMode.Capture, "screen", Path.Combine(_dir, "shot"), 0, null, false);
        using Bitmap bmp = MakeBitmap();

        CliCaptureWriteResult result = CliCaptureWriter.Write(bmp, options, settings);

        Assert.True(result.Written);
        Assert.EndsWith(".webp", result.FullPath);
        byte[] bytes = File.ReadAllBytes(result.FullPath);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(bytes, 0, 4));
    }

    [Fact]
    public void ExistingFile_WithoutForce_ReturnsExitCode3_AndKeepsBytesUntouched()
    {
        string target = Path.Combine(_dir, "existing.png");
        byte[] original = Encoding.ASCII.GetBytes("ORIGINAL CONTENT");
        File.WriteAllBytes(target, original);

        var settings = new AppSettings { FilenameTemplate = "c_{counter}", FilenameCounter = 9 };
        var options = new CliOptions(CliMode.Capture, "screen", target, 0, null, false) { Force = false };
        using Bitmap bmp = MakeBitmap();

        CliCaptureWriteResult result = CliCaptureWriter.Write(bmp, options, settings);

        Assert.False(result.Written);
        Assert.Equal(3, result.ExitCode);
        Assert.Equal("file_exists", result.Error);
        Assert.Equal(original, File.ReadAllBytes(target));
        Assert.Equal(9, settings.FilenameCounter);
    }

    [Fact]
    public void ExistingFile_WithForce_OverwritesWithEncodedImage()
    {
        string target = Path.Combine(_dir, "existing.png");
        File.WriteAllBytes(target, Encoding.ASCII.GetBytes("ORIGINAL CONTENT"));

        var settings = new AppSettings();
        var options = new CliOptions(CliMode.Capture, "screen", target, 0, null, false) { Force = true };
        using Bitmap bmp = MakeBitmap();

        CliCaptureWriteResult result = CliCaptureWriter.Write(bmp, options, settings);

        Assert.True(result.Written);
        Assert.Equal(0, result.ExitCode);
        byte[] bytes = File.ReadAllBytes(target);
        Assert.True(bytes.Length > 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47);
    }

    [Fact]
    public void TemplateCounter_WithoutOutPath_AdvancesOnlyWhenWritten()
    {
        var settings = new AppSettings { FilenameTemplate = "auto_{counter:00}", FilenameCounter = 5 };
        var options = new CliOptions(CliMode.Capture, "screen", null, 0, null, false);
        using Bitmap bmp = MakeBitmap();

        // Pre-create the first candidate file to force a file_exists collision.
        string collisionPath = Path.Combine(_dir, "auto_05.png");
        File.WriteAllBytes(collisionPath, new byte[] { 1, 2, 3 });

        CliCaptureWriteResult blocked = CliCaptureWriter.Write(bmp, options, settings, _dir);
        Assert.False(blocked.Written);
        Assert.Equal(3, blocked.ExitCode);
        Assert.Equal(5, settings.FilenameCounter);

        // A fresh settings instance resolves the same next name; with Force it writes and advances.
        CliCaptureWriteResult forced = CliCaptureWriter.Write(bmp, options with { Force = true }, settings, _dir);
        Assert.True(forced.Written);
        Assert.Equal("auto_05.png", Path.GetFileName(forced.FullPath));
        Assert.Equal(6, settings.FilenameCounter);

        CliCaptureWriteResult next = CliCaptureWriter.Write(bmp, options, settings, _dir);
        Assert.True(next.Written);
        Assert.Equal("auto_06.png", Path.GetFileName(next.FullPath));
        Assert.Equal(7, settings.FilenameCounter);
    }

    [Fact]
    public void CliOptions_ParsesForceFlag()
    {
        Assert.False(CliOptions.Parse(["--capture", "screen"]).Force);
        Assert.True(CliOptions.Parse(["--capture", "screen", "--out", "a.jpg", "--force"]).Force);
    }
}

public sealed class V111HistoryAndFilterTests : IDisposable
{
    private readonly string _dir;

    public V111HistoryAndFilterTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "PrintSyncHistTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static byte[] MakePng()
    {
        using var bmp = new Bitmap(6, 6);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    [Fact]
    public void HistoryStore_Trim_AppliesUpdatedMaxItemsImmediately()
    {
        var store = new HistoryStore(10, _dir);
        var added = Enumerable.Range(0, 5)
            .Select(_ => store.Add(MakePng(), 6, 6, "Window", "Notepad"))
            .ToList();

        Assert.Equal(5, store.GetRecent(100).Count);

        store.MaxItems = 2;
        store.Trim();

        var recent = store.GetRecent(100);
        Assert.Equal(2, recent.Count);
        Assert.Equal(added.Skip(3).Select(r => r.Id).Reverse(), recent.Select(r => r.Id));
        Assert.False(File.Exists(added[0].FilePath));
        Assert.False(File.Exists(added[4 - 3].FilePath));
        Assert.True(File.Exists(added[3].FilePath));
        Assert.True(File.Exists(added[4].FilePath));
    }

    private static CaptureRecord SampleRecord() => new()
    {
        Id = 1,
        Timestamp = new DateTimeOffset(2026, 12, 23, 14, 5, 9, TimeSpan.Zero),
        FilePath = @"C:\Library\PrintSync_Relatorio_2026-12-23_14-05-09.png",
        Width = 100,
        Height = 50,
        Mode = "Window",
        Title = "Relatório de Vendas — Google Chrome",
        OcrText = "Faturação Anual"
    };

    [Fact]
    public void LibraryFilter_SearchesTitleModeFileNameDateAndOcr_AccentInsensitively()
    {
        var records = new List<CaptureRecord>
        {
            SampleRecord(),
            new() { Id = 2, Timestamp = new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero), FilePath = @"C:\Library\other.png", Mode = "Region", Title = "Calculator", OcrText = "" }
        };

        Assert.Single(LibraryFilter.Apply(records, "relatorio")); // matches accented "Relatório"
        Assert.Single(LibraryFilter.Apply(records, "GOOGLE CHROME")); // case-insensitive title
        Assert.Single(LibraryFilter.Apply(records, "window")); // Mode
        Assert.Single(LibraryFilter.Apply(records, "PrintSync_Relatorio")); // filename
        Assert.Single(LibraryFilter.Apply(records, "2026-12-23")); // date yyyy-MM-dd
        Assert.Single(LibraryFilter.Apply(records, "23/12/2026")); // date dd/MM/yyyy
        Assert.Single(LibraryFilter.Apply(records, "faturacao")); // OCR accent-insensitive

        Assert.Empty(LibraryFilter.Apply(records, "termo-que-nao-existe"));

        string localHour = SampleRecord().Timestamp.ToLocalTime().ToString("HH:mm");
        Assert.Single(LibraryFilter.Apply(records, localHour));

        Assert.Equal(2, LibraryFilter.Apply(records, "  ").Count); // blank query returns all
    }
}

public sealed class V111HotkeyAndDirtyTests
{
    [Theory]
    [InlineData("PrintScreen", 0x2C)]
    [InlineData("prtsc", 0x2C)]
    [InlineData("F5", 0x74)]
    [InlineData("F12", 0x7B)]
    public void Modifierless_PrintScreenAndFunctionKeys_AreAccepted(string text, int expectedVk)
    {
        Assert.True(HotkeyBinding.TryParse(text, out var binding));
        Assert.Equal(0u, binding.Modifiers);
        Assert.Equal(expectedVk, binding.VirtualKey);
        Assert.True(binding.IsValid);
    }

    [Theory]
    [InlineData("A")]
    [InlineData("7")]
    [InlineData("Space")]
    [InlineData("Enter")]
    public void Modifierless_LettersDigitsSpaceEnter_AreRejected(string text)
    {
        Assert.False(HotkeyBinding.TryParse(text, out _));
    }

    private static byte[] MakePng(int w = 40, int h = 30)
    {
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.White);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    [Fact]
    public void IsDirty_FalseInitially_TrueAfterEdit_FalseAfterUndoToClean()
    {
        using var doc = new EditorDocument(MakePng());
        Assert.False(doc.IsDirty);

        doc.AddAnnotation(new Annotation { Kind = AnnotationKind.Rectangle, X = 2, Y = 2, Width = 10, Height = 8 });
        Assert.True(doc.IsDirty);

        Assert.True(doc.Undo());
        Assert.False(doc.IsDirty);

        Assert.True(doc.Redo());
        Assert.True(doc.IsDirty);
    }

    [Fact]
    public void IsDirty_TracksCropAndUndoOfCropRestoresCleanState()
    {
        using var doc = new EditorDocument(MakePng());
        Assert.True(doc.Crop(5, 5, 20, 15));
        Assert.Equal(20, doc.Width);
        Assert.True(doc.IsDirty);

        Assert.True(doc.Undo());
        Assert.Equal(40, doc.Width);
        Assert.False(doc.IsDirty);
    }

    [Fact]
    public void MarkClean_ResetsBaselineSoUndoBackToSavedPointIsClean()
    {
        using var doc = new EditorDocument(MakePng());
        doc.AddAnnotation(new Annotation { Kind = AnnotationKind.Arrow, X = 1, Y = 1, Width = 8, Height = 8 });
        Assert.True(doc.IsDirty);

        doc.MarkClean();
        Assert.False(doc.IsDirty);

        doc.AddAnnotation(new Annotation { Kind = AnnotationKind.Ellipse, X = 10, Y = 10, Width = 5, Height = 5 });
        Assert.True(doc.IsDirty);

        doc.Undo();
        Assert.False(doc.IsDirty);
        Assert.Single(doc.Annotations); // back to the clean saved state, not to the empty initial state
    }
}
