using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using PrintSync.Services;

namespace PrintSync.Tests;

public class AppSettingsTests
{
    [Fact]
    public void BuildFileName_ExpandsDefaultTemplate()
    {
        var settings = new AppSettings();
        var when = new DateTime(2026, 12, 23, 14, 5, 9);

        Assert.Equal("PrintSync_2026-12-23_14-05-09", settings.BuildFileName(when));
    }

    [Fact]
    public void BuildFileName_ExpandsDateAndTimeTokens()
    {
        var settings = new AppSettings { FilenameTemplate = "shot_{yyyy-MM-dd}_{HH-mm-ss}_{yyyy}" };
        var when = new DateTime(2026, 1, 2, 3, 4, 5);

        Assert.Equal("shot_2026-01-02_03-04-05_2026", settings.BuildFileName(when));
    }

    [Fact]
    public void BuildFileName_SanitizesInvalidCharacters()
    {
        var settings = new AppSettings { FilenameTemplate = "a/b:c*d?" };

        string name = settings.BuildFileName(DateTime.Now);

        Assert.DoesNotContain('/', name);
        Assert.DoesNotContain(':', name);
        Assert.DoesNotContain('*', name);
        Assert.DoesNotContain('?', name);
    }

    [Fact]
    public void BuildFileName_FallsBackWhenTemplateIsBlank()
    {
        var settings = new AppSettings { FilenameTemplate = "   " };

        string name = settings.BuildFileName(new DateTime(2026, 12, 23, 1, 2, 3));

        // Invalid filename chars are replaced; whitespace-only template still yields a usable name.
        Assert.False(string.IsNullOrWhiteSpace(name));
        Assert.DoesNotContain(' ', name.Trim());
    }
}

public class HistoryStoreTests : IDisposable
{
    private readonly string _dir;

    public HistoryStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "PrintSyncTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void Add_PersistsPngAndIndexesRecord()
    {
        var store = new HistoryStore(100, _dir);
        byte[] png = MakePng(20, 10);

        CaptureRecord record = store.Add(png, 20, 10, "Region", "");

        Assert.True(File.Exists(record.FilePath));
        Assert.Equal(png, File.ReadAllBytes(record.FilePath));
        var recent = store.GetRecent();
        Assert.Single(recent);
        Assert.Equal("Region", recent[0].Mode);
        Assert.Equal(20, recent[0].Width);
        Assert.Equal(10, recent[0].Height);
    }

    [Fact]
    public void Add_KeepsOnlyNewestMaxItems()
    {
        var store = new HistoryStore(3, _dir);
        byte[] png = MakePng(4, 4);

        var records = Enumerable.Range(0, 5)
            .Select(_ => store.Add(png, 4, 4, "Full screen", ""))
            .ToList();

        var recent = store.GetRecent(100);
        Assert.Equal(3, recent.Count);
        Assert.Equal(records.Skip(2).Select(r => r.Id).Reverse(), recent.Select(r => r.Id));
        Assert.False(File.Exists(records[0].FilePath));
        Assert.False(File.Exists(records[1].FilePath));
        Assert.True(File.Exists(records[2].FilePath));
        Assert.True(File.Exists(records[4].FilePath));
    }

    [Fact]
    public void Delete_RemovesRecordAndFile()
    {
        var store = new HistoryStore(10, _dir);
        var record = store.Add(MakePng(2, 2), 2, 2, "Window", "Calculator");

        store.Delete(record.Id);

        Assert.Empty(store.GetRecent());
        Assert.False(File.Exists(record.FilePath));
    }

    [Fact]
    public void GetRecent_ReturnsNewestFirstWithMetadata()
    {
        var store = new HistoryStore(10, _dir);
        store.Add(MakePng(2, 2), 2, 2, "Window", "First");
        var second = store.Add(MakePng(3, 3), 3, 3, "Full screen", "");

        var recent = store.GetRecent();

        Assert.Equal(second.Id, recent[0].Id);
        Assert.Equal("Full screen", recent[0].Mode);
        Assert.Equal("", recent[0].Title);
        Assert.Equal("First", recent[1].Title);
    }

    private static byte[] MakePng(int width, int height)
    {
        using var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.CornflowerBlue);
        return ScreenCapture.ToPng(bmp);
    }
}

public class ScreenCaptureTests
{
    [Fact]
    public void Crop_ClampsSelectionToImageBounds()
    {
        using var source = new Bitmap(100, 50);

        var rect = ScreenCapture.Clamp(source, new System.Windows.Int32Rect(90, 40, 50, 50));

        Assert.Equal(new System.Windows.Int32Rect(90, 40, 10, 10), rect);
    }

    [Fact]
    public void Crop_ReturnsRequestedSubImage()
    {
        using var source = new Bitmap(100, 50);
        using var g = Graphics.FromImage(source);
        g.Clear(Color.Red);
        g.FillRectangle(Brushes.Blue, 10, 10, 20, 20);

        using Bitmap cropped = ScreenCapture.Crop(source, new System.Windows.Int32Rect(10, 10, 20, 20));

        Assert.Equal(20, cropped.Width);
        Assert.Equal(20, cropped.Height);
        Assert.Equal(Color.Blue.ToArgb(), cropped.GetPixel(5, 5).ToArgb());
    }
}
