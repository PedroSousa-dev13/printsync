using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using PrintSync.Services;
using PrintSync.Services.Ocr;

namespace PrintSync.Tests;

public class OcrServiceTests
{
    private sealed class FakeProvider(string name, Func<OcrResult>? run = null) : IOcrProvider
    {
        public int Calls { get; private set; }
        public string Name => name;

        public Task<OcrResult> RecognizeAsync(byte[] pngBytes, CancellationToken cancellationToken = default)
        {
            Calls++;
            return run is null
                ? Task.FromException<OcrResult>(new InvalidOperationException("engine unavailable"))
                : Task.FromResult(run());
        }
    }

    [Fact]
    public async Task Recognize_FallsBackToSecondProvider_AndReusesIt()
    {
        var broken = new FakeProvider("broken");
        var fallback = new FakeProvider("fallback", () => new OcrResult { Text = "hello", ProviderName = "fallback" });
        using var service = new OcrService([broken, fallback]);

        OcrResult first = await service.RecognizeAsync([1, 2, 3]);
        OcrResult second = await service.RecognizeAsync([1, 2, 3]);

        Assert.Equal("hello", first.Text);
        Assert.Equal("hello", second.Text);
        Assert.Equal(1, broken.Calls);
        Assert.Equal(2, fallback.Calls);
    }

    [Fact]
    public async Task Recognize_AllProvidersFailing_ReportsEveryError()
    {
        using var service = new OcrService([new FakeProvider("one"), new FakeProvider("two")]);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.RecognizeAsync([1]));

        Assert.Contains("one", ex.Message);
        Assert.Contains("two", ex.Message);
    }

    [Fact]
    public async Task Recognize_Cancellation_IsNotSwallowedAsFailure()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var service = new OcrService([new FakeProvider("one")]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RecognizeAsync([1], cts.Token));
    }
}

public class OcrHistoryTests
{
    private static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "PrintSyncTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void SetOcrText_PersistsAcrossStoreReopen()
    {
        string dir = TempDir();
        try
        {
            var store = new HistoryStore(100, dir);
            CaptureRecord record = store.Add([1, 2, 3], 10, 10, "Region", "");
            Assert.Equal("", record.OcrText);

            store.SetOcrText(record.Id, "Olá mundo\nsegunda linha");

            var reopened = new HistoryStore(100, dir);
            CaptureRecord loaded = Assert.Single(reopened.GetRecent());
            Assert.Equal("Olá mundo\nsegunda linha", loaded.OcrText);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void LegacyDatabaseWithoutOcrColumn_IsMigrated()
    {
        string dir = TempDir();
        try
        {
            string dbPath = Path.Combine(dir, "history.db");
            using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath};Pooling=False"))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE captures (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        timestamp TEXT NOT NULL,
                        file_path TEXT NOT NULL,
                        width INTEGER NOT NULL,
                        height INTEGER NOT NULL,
                        mode TEXT NOT NULL,
                        title TEXT NOT NULL
                    );
                    INSERT INTO captures (timestamp, file_path, width, height, mode, title)
                    VALUES ('2026-01-01T00:00:00+00:00', 'x.png', 4, 4, 'Region', '');
                    """;
                cmd.ExecuteNonQuery();
            }

            var store = new HistoryStore(100, dir);
            store.SetOcrText(1, "migrated");

            CaptureRecord loaded = Assert.Single(store.GetRecent());
            Assert.Equal("migrated", loaded.OcrText);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}

public class RapidOcrProviderTests
{
    [Fact]
    public async Task Recognize_ReadsRenderedPortugueseText()
    {
        using var bmp = new Bitmap(720, 140, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.White);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var font = new Font("Segoe UI", 42, FontStyle.Regular, GraphicsUnit.Pixel);
            g.DrawString("Olá PrintSync", font, Brushes.Black, 20, 35);
        }
        byte[] png = ScreenCapture.ToPng(bmp);

        using var provider = new RapidOcrProvider();
        OcrResult result = await provider.RecognizeAsync(png);

        Assert.Equal("RapidOCR", result.ProviderName);
        Assert.Contains("PrintSync", result.Text, StringComparison.OrdinalIgnoreCase);
    }
}
