using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using Microsoft.Data.Sqlite;
using PrintSync.Services;
using PrintSync.Services.Ocr;

namespace PrintSync.Tests;

public sealed class M17OcrTests
{
    private static byte[] RenderTextPng(int width, int height, string text, float x, float y, float fontSize)
    {
        using var bmp = new Bitmap(width, height);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.White);
            using var font = new Font("Arial", fontSize, FontStyle.Bold);
            g.DrawString(text, font, Brushes.Black, x, y);
        }
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    private static bool WaitUntil(Func<bool> condition, int timeoutMs = 6000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            Thread.Sleep(25);
        }
        return condition();
    }

    [Fact]
    public async Task RapidOcr_ReturnsBlocksInOriginalImageCoordinates_Including4K()
    {
        using var provider = new RapidOcrProvider();

        byte[] hd = RenderTextPng(1920, 1080, "HELLO", 1200, 700, 48);
        OcrResult hdResult = await provider.RecognizeAsync(hd);
        Assert.Equal(hdResult.Lines.Count, hdResult.Blocks.Count);
        OcrBlock? hdBlock = hdResult.Blocks.FirstOrDefault(b => b.Text.Contains("HELLO", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(hdBlock);
        Assert.InRange(hdBlock!.X, 1100, 1300);
        Assert.InRange(hdBlock.Y, 620, 800);
        Assert.InRange(hdBlock.Width, 80, 500);
        Assert.InRange(hdBlock.Height, 25, 160);
        Assert.NotNull(hdBlock.Confidence);
        Assert.InRange(hdBlock.Confidence!.Value, 0.2, 1.0);

        // 4K check: catches any internal downscale that would leave box points in scaled coordinates.
        byte[] uhd = RenderTextPng(3840, 2160, "HELLO", 2900, 1700, 64);
        OcrResult uhdResult = await provider.RecognizeAsync(uhd);
        OcrBlock? uhdBlock = uhdResult.Blocks.FirstOrDefault(b => b.Text.Contains("HELLO", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(uhdBlock);
        Assert.True(uhdBlock!.X > 2500, $"Expected 4K block X in original coordinates (>2500) but got X={uhdBlock.X}, Y={uhdBlock.Y}, W={uhdBlock.Width}, H={uhdBlock.Height}.");
        Assert.True(uhdBlock.Y > 1400, $"Expected 4K block Y in original coordinates (>1400) but got Y={uhdBlock.Y}.");
    }

    [Fact]
    public void OcrResult_DefaultsToEmptyBlocks()
    {
        var result = new OcrResult();
        Assert.Empty(result.Blocks);
        Assert.Empty(result.Lines);
        Assert.Equal("", result.Text);
    }

    private sealed class FakeOcrProvider : IOcrProvider
    {
        public string Name => "FakeOCR";
        public int Calls;
        public Task<OcrResult> RecognizeAsync(byte[] pngBytes, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new OcrResult
            {
                Text = "texto reconhecido",
                Lines = ["texto reconhecido"],
                Blocks = [new OcrBlock { Text = "texto reconhecido", X = 1, Y = 2, Width = 3, Height = 4, Confidence = 0.9 }],
                ProviderName = Name
            });
        }
    }

    private sealed class BlockingOcrProvider : IOcrProvider
    {
        public string Name => "BlockingOCR";
        public TaskCompletionSource<bool> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<OcrResult> RecognizeAsync(byte[] pngBytes, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult(true);
            return CompleteAsync();
        }

        private async Task<OcrResult> CompleteAsync()
        {
            await Release.Task.ConfigureAwait(false);
            return new OcrResult
            {
                Text = "depois de dispose",
                Lines = ["depois de dispose"],
                Blocks = [],
                ProviderName = Name
            };
        }
    }

    private sealed class TempLibrary : IDisposable
    {
        public string Dir { get; } = Path.Combine(Path.GetTempPath(), "PrintSync-OcrIdx-" + Guid.NewGuid().ToString("N"));
        public HistoryStore History { get; }
        public TempLibrary() { Directory.CreateDirectory(Dir); History = new HistoryStore(50, Dir); }
        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(Dir)) Directory.Delete(Dir, true); } catch { }
        }
    }

    private static byte[] TinyPng()
    {
        using var bmp = new Bitmap(8, 8);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    [Fact]
    public async Task BackgroundIndexer_IndexesLiveCaptureUpdatesHistoryAndCallback()
    {
        using var lib = new TempLibrary();
        using var ocr = new OcrService([new FakeOcrProvider()]);
        var indexed = new List<(long Id, string Text)>();
        using var indexer = new BackgroundOcrIndexer(lib.History, ocr, (id, text) => { lock (indexed) indexed.Add((id, text)); });

        CaptureRecord record = lib.History.Add(TinyPng(), 8, 8, "region", "Test");
        Assert.Equal("", lib.History.GetById(record.Id)!.OcrText);
        indexer.Enqueue(record.Id, record.FilePath);

        Assert.True(WaitUntil(() => indexer.CompletedCount == 1));
        Assert.Equal("texto reconhecido", lib.History.GetById(record.Id)!.OcrText);
        lock (indexed)
        {
            Assert.Single(indexed);
            Assert.Equal(record.Id, indexed[0].Id);
            Assert.Equal("texto reconhecido", indexed[0].Text);
        }
    }

    [Fact]
    public async Task BackgroundIndexer_PauseScopeSuspendsUntilDisposed()
    {
        using var lib = new TempLibrary();
        using var ocr = new OcrService([new FakeOcrProvider()]);
        using var indexer = new BackgroundOcrIndexer(lib.History, ocr);
        CaptureRecord r1 = lib.History.Add(TinyPng(), 8, 8, "region", "One");
        CaptureRecord r2 = lib.History.Add(TinyPng(), 8, 8, "region", "Two");

        IDisposable pause = indexer.PauseScope();
        indexer.Enqueue(r1.Id, r1.FilePath);
        indexer.Enqueue(r2.Id, r2.FilePath);
        await Task.Delay(350);
        Assert.Equal(0, indexer.CompletedCount);

        pause.Dispose();
        Assert.True(WaitUntil(() => indexer.CompletedCount == 2));
        Assert.Equal("texto reconhecido", lib.History.GetById(r1.Id)!.OcrText);
        Assert.Equal("texto reconhecido", lib.History.GetById(r2.Id)!.OcrText);
    }

    [Fact]
    public void PrivacyRules_AndSettings_ExcludeSensitiveProcessesAndRespectExplicitEmptyList()
    {
        var settings = new AppSettings();
        Assert.Contains("KeePass", settings.PrivacyExcludedProcesses);
        Assert.True(PrivacyRules.IsExcludedFromAutoOcr(settings, "KeePassXC", "Vault"));
        Assert.True(PrivacyRules.IsExcludedFromAutoOcr(settings, "chrome", "1Password — Login"));
        Assert.False(PrivacyRules.IsExcludedFromAutoOcr(settings, "chrome", "Documentation"));

        settings.ExcludeSensitiveFromOcr = false;
        Assert.False(PrivacyRules.IsExcludedFromAutoOcr(settings, "KeePassXC", "Vault"));

        var empty = new AppSettings { PrivacyExcludedProcesses = [] };
        Assert.False(PrivacyRules.IsExcludedFromAutoOcr(empty, "KeePassXC", "Vault"));

        Assert.Equal(["KeePass", "Bitwarden"], AppSettings.NormalizePrivacyExcludedProcesses([" KeePass.exe ", "keepass", "Bitwarden", ""]));
        Assert.Empty(AppSettings.NormalizePrivacyExcludedProcesses([], useDefaultsWhenNull: false));
        Assert.Contains("KeePass", AppSettings.NormalizePrivacyExcludedProcesses(null, useDefaultsWhenNull: true));
    }

    [Fact]
    public void HistoryStore_StoresProcessNameAndListsUnindexedExcludingIgnoredAndIndexed()
    {
        using var lib = new TempLibrary();
        CaptureRecord r1 = lib.History.Add(TinyPng(), 8, 8, "region", "Chrome page", "chrome");
        CaptureRecord r2 = lib.History.Add(TinyPng(), 8, 8, "window", "Vault", "KeePassXC");
        CaptureRecord ignored = lib.History.Add(TinyPng(), 8, 8, "Ignored", "Ignored entry", "x");
        CaptureRecord r3 = lib.History.Add(TinyPng(), 8, 8, "region", "Indexed", "code");
        lib.History.SetOcrText(r3.Id, "já tem texto");

        Assert.Equal("KeePassXC", lib.History.GetById(r2.Id)!.ProcessName);
        var unindexed = lib.History.GetUnindexedRecords(50).Select(r => r.Id).ToList();
        Assert.Contains(r1.Id, unindexed);
        Assert.Contains(r2.Id, unindexed);
        Assert.DoesNotContain(ignored.Id, unindexed);
        Assert.DoesNotContain(r3.Id, unindexed);
    }

    [Fact]
    public async Task BackgroundIndexer_SkipsSensitiveProcessesAndRespectsAutoOcrSetting()
    {
        using var lib = new TempLibrary();
        using var ocr = new OcrService([new FakeOcrProvider()]);
        var settings = new AppSettings { PrivacyExcludedProcesses = ["KeePass"] };
        using var indexer = new BackgroundOcrIndexer(lib.History, ocr, settingsProvider: () => settings);

        CaptureRecord sensitive = lib.History.Add(TinyPng(), 8, 8, "window", "My Vault", "KeePassXC");
        CaptureRecord normal = lib.History.Add(TinyPng(), 8, 8, "window", "Docs", "chrome");
        indexer.Enqueue(sensitive.Id, sensitive.FilePath);
        indexer.Enqueue(normal.Id, normal.FilePath);

        Assert.True(WaitUntil(() => indexer.CompletedCount == 1));
        Assert.True(await indexer.WaitUntilIdleAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal("", lib.History.GetById(sensitive.Id)!.OcrText);
        Assert.Equal("texto reconhecido", lib.History.GetById(normal.Id)!.OcrText);

        settings.AutoOcrIndexing = false;
        CaptureRecord another = lib.History.Add(TinyPng(), 8, 8, "region", "Another", "notepad");
        indexer.Enqueue(another.Id, another.FilePath);
        Assert.True(await indexer.WaitUntilIdleAsync(TimeSpan.FromSeconds(1)));
        await Task.Delay(150);
        Assert.Equal("", lib.History.GetById(another.Id)!.OcrText);
    }

    [Fact]
    public async Task BackgroundIndexer_DisposeDoesNotBlockWhileOcrIsInFlight()
    {
        using var lib = new TempLibrary();
        var provider = new BlockingOcrProvider();
        using var ocr = new OcrService([provider]);
        var indexer = new BackgroundOcrIndexer(lib.History, ocr);
        try
        {
            CaptureRecord record = lib.History.Add(TinyPng(), 8, 8, "region", "Slow");
            indexer.Enqueue(record.Id, record.FilePath);

            Assert.True(await provider.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3)));
            var sw = Stopwatch.StartNew();
            indexer.Dispose();
            sw.Stop();
            Assert.True(sw.ElapsedMilliseconds < 1000, $"Dispose blocked for {sw.ElapsedMilliseconds} ms.");
            indexer.Dispose(); // Idempotent; must not cancel/dispose the CTS while the loop is finishing.

            provider.Release.TrySetResult(true);
            Assert.True(WaitUntil(() => indexer.CompletedCount == 1));
            Assert.Equal("depois de dispose", lib.History.GetById(record.Id)!.OcrText);
        }
        finally
        {
            provider.Release.TrySetResult(true);
            indexer.Dispose();
        }
    }

    [Fact]
    public async Task BackgroundIndexer_BackfillSkipsMissingFileAndContinues()
    {
        using var lib = new TempLibrary();
        using var ocr = new OcrService([new FakeOcrProvider()]);
        using var indexer = new BackgroundOcrIndexer(lib.History, ocr);
        CaptureRecord r1 = lib.History.Add(TinyPng(), 8, 8, "region", "Backfill1");
        CaptureRecord r2 = lib.History.Add(TinyPng(), 8, 8, "region", "Backfill2");

        indexer.Enqueue(999_999, Path.Combine(lib.Dir, "missing.png"));
        indexer.EnqueueBackfill([(r1.Id, r1.FilePath), (r2.Id, r2.FilePath)]);

        Assert.True(WaitUntil(() => indexer.CompletedCount == 2));
        Assert.True(await indexer.WaitUntilIdleAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal("texto reconhecido", lib.History.GetById(r1.Id)!.OcrText);
        Assert.Equal("texto reconhecido", lib.History.GetById(r2.Id)!.OcrText);
    }
}
