using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using PrintSync.Services;
using PrintSync.Services.Export;
using PrintSync.Services.Integrations;

namespace PrintSync.Tests;

public sealed class M15FormatsTests
{
    private static byte[] MakeColorSwatchPng(IReadOnlyList<Color> colors)
    {
        using var bmp = new Bitmap(60, 40, PixelFormat.Format32bppArgb);
        for (int y = 0; y < bmp.Height; y++)
            for (int x = 0; x < bmp.Width; x++)
                bmp.SetPixel(x, y, colors[(y * 60 + x) % colors.Count]);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return PngSanitizer.Strip(ms.ToArray());
    }

    private static HashSet<int> UniqueColors(byte[] png)
    {
        using var bmp = new Bitmap(new MemoryStream(png, false));
        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        int stride = Math.Abs(data.Stride);
        int[] row = new int[stride / 4];
        var set = new HashSet<int>();
        try
        {
            for (int y = 0; y < bmp.Height; y++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                for (int x = 0; x < bmp.Width; x++) set.Add(row[x]);
            }
        }
        finally { bmp.UnlockBits(data); }
        return set;
    }

    [Fact]
    public void SaveDialogFormats_AllFiveFormatsRoundtripWithoutIndexDrift()
    {
        Assert.Equal(5, SaveDialogFormats.Available.Length);
        Assert.Equal(10, SaveDialogFormats.BuildFilter().Split('|').Length);
        foreach (ExportFormat format in SaveDialogFormats.Available)
        {
            int idx = SaveDialogFormats.GetFilterIndex(format);
            Assert.Equal(format, SaveDialogFormats.GetFormatAtFilterIndex(idx));
        }
        Assert.Equal(ExportFormat.Png, SaveDialogFormats.GetFormatAtFilterIndex(99));

        Assert.Equal(ExportFormat.Bmp, ImageEncoder.Parse("bmp"));
        Assert.Equal(ExportFormat.Tiff, ImageEncoder.Parse("tif"));
        Assert.Equal("image/bmp", ImageEncoder.MimeType(ExportFormat.Bmp));
        Assert.Equal("image/tiff", ImageEncoder.MimeType(ExportFormat.Tiff));

        Assert.Equal(@"C:\tmp\shot.bmp", SaveDialogFormats.NormalizePath(@"C:\tmp\shot", ExportFormat.Bmp));
        Assert.Equal(@"C:\tmp\shot.png", SaveDialogFormats.NormalizePath(@"C:\tmp\shot.png", ExportFormat.Bmp));
        Assert.Equal(@"C:\tmp\shot.jpg", SaveDialogFormats.NormalizePath(@"C:\tmp\shot.jpg", ExportFormat.Tiff));
        Assert.Equal("bmp", AppSettings.NormalizeExportFormat("BMP"));
        Assert.Equal("tiff", AppSettings.NormalizeExportFormat("tif"));
    }

    [Fact]
    public void ImageEncoder_JpegWebpQuality_BmpAndTiffProduceValidImages()
    {
        using var noisy = new Bitmap(200, 150);
        var rng = new Random(42);
        for (int y = 0; y < noisy.Height; y++)
            for (int x = 0; x < noisy.Width; x++)
                noisy.SetPixel(x, y, Color.FromArgb(rng.Next(256), rng.Next(256), rng.Next(256)));
        using var ms = new MemoryStream();
        noisy.Save(ms, ImageFormat.Png);
        byte[] png = PngSanitizer.Strip(ms.ToArray());

        byte[] j90 = ImageEncoder.Encode(png, ExportFormat.Jpeg, new ImageEncodeOptions { JpegQuality = 90 });
        byte[] j30 = ImageEncoder.Encode(png, ExportFormat.Jpeg, new ImageEncodeOptions { JpegQuality = 30 });
        Assert.True(j90.Length > j30.Length);

        byte[] webp = ImageEncoder.Encode(png, ExportFormat.Webp, new ImageEncodeOptions { WebpQuality = 80 });
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(webp, 0, 4));
        Assert.Equal("WEBP", System.Text.Encoding.ASCII.GetString(webp, 8, 4));

        byte[] bmp = ImageEncoder.Encode(png, ExportFormat.Bmp);
        Assert.Equal((byte)'B', bmp[0]);
        Assert.Equal((byte)'M', bmp[1]);
        using (var b = new Bitmap(new MemoryStream(bmp))) { Assert.Equal(200, b.Width); Assert.Equal(150, b.Height); }

        byte[] tiff = ImageEncoder.Encode(png, ExportFormat.Tiff);
        Assert.True((tiff[0] == 'I' && tiff[1] == 'I') || (tiff[0] == 'M' && tiff[1] == 'M'));
        using (var t = new Bitmap(new MemoryStream(tiff))) { Assert.Equal(200, t.Width); Assert.Equal(150, t.Height); }
    }

    [Fact]
    public void PngCompression_IsLosslessAndLevelNineSmallerOrEqualToLevelZero()
    {
        using var noisy = new Bitmap(160, 120);
        var rng = new Random(7);
        for (int y = 0; y < noisy.Height; y++)
            for (int x = 0; x < noisy.Width; x++)
                noisy.SetPixel(x, y, Color.FromArgb(255, rng.Next(256), rng.Next(256), rng.Next(256)));
        using var ms = new MemoryStream();
        noisy.Save(ms, ImageFormat.Png);
        byte[] png = ms.ToArray();

        byte[] c0 = PngCompressor.Compress(png, 0);
        byte[] c9 = PngCompressor.Compress(png, 9);
        Assert.True(c9.Length < c0.Length, $"Expected level 9 ({c9.Length}) < level 0 ({c0.Length}).");
        Assert.Equal(png[24], c0[24]);
        Assert.Equal(png[25], c0[25]);
        Assert.Equal(png[25], c9[25]);
        Assert.Equal(UniqueColors(png), UniqueColors(c0));
        Assert.Equal(UniqueColors(png), UniqueColors(c9));
    }

    [Fact]
    public void PaletteQuantizer_ExactColorsWhenUnder256_AndIndexedPngHeader()
    {
        var colors = Enumerable.Range(0, 12).Select(i => Color.FromArgb(255, 20 + i * 18, 30 + i * 7, 200 - i * 11)).ToList();
        byte[] png = MakeColorSwatchPng(colors);

        var forceOptions = new ImageEncodeOptions { ReduceColorsTo256 = true };
        byte[] reduced = ImageEncoder.Encode(png, ExportFormat.Png, forceOptions);
        Assert.Equal(3, reduced[25]); // IHDR color type 3 = indexed palette
        Assert.Equal(UniqueColors(png), UniqueColors(reduced));

        var autoOptions = new ImageEncodeOptions { AutoReduceColors = true };
        byte[] autoReduced = ImageEncoder.Encode(png, ExportFormat.Png, autoOptions);
        Assert.Equal(3, autoReduced[25]);
        Assert.Equal(UniqueColors(png), UniqueColors(autoReduced));

        // Gradient with > 256 distinct colours.
        using var gradient = new Bitmap(260, 200);
        for (int y = 0; y < 200; y++)
            for (int x = 0; x < 260; x++)
            {
                int i = y * 260 + x;
                gradient.SetPixel(x, y, Color.FromArgb(255, i & 0xFF, (i >> 8) & 0xFF, 0));
            }
        using var gms = new MemoryStream();
        gradient.Save(gms, ImageFormat.Png);
        byte[] gradPng = gms.ToArray();

        Assert.False(PaletteQuantizer.TryEncodeIndexed(gradPng, 256, force: false, out _));
        byte[] autoOnMany = ImageEncoder.Encode(gradPng, ExportFormat.Png, autoOptions);
        Assert.NotEqual(3, autoOnMany[25]);

        byte[] forcedMany = ImageEncoder.Encode(gradPng, ExportFormat.Png, forceOptions);
        Assert.Equal(3, forcedMany[25]);
        Assert.InRange(UniqueColors(forcedMany).Count, 2, 256);

        // Palette survives IDAT recompression without losing 8-bit index color type.
        byte[] recompressed = PngCompressor.Compress(forcedMany, 9);
        Assert.Equal(3, recompressed[25]);
        Assert.Equal(UniqueColors(forcedMany), UniqueColors(recompressed));
    }

    [Fact]
    public void Tokenizer_HandlesQuotesBackslashesAndPlaceholders()
    {
        var tokens = CommandLineTokenizer.Tokenize("--name \"My File\" \"C:\\Program Files\\App\\\\\" \"a\"\"b\" \"\"");
        Assert.Equal(["--name", "My File", "C:\\Program Files\\App\\", "a\"b", ""], tokens);

        var withMetachars = CommandLineTokenizer.Tokenize("--arg \"a & b; c | d\" {0} prefix-{0}");
        Assert.Equal(["--arg", "a & b; c | d", "C:\\temp\\a&b.png", "prefix-C:\\temp\\a&b.png"],
            CommandLineTokenizer.BuildArguments("--arg \"a & b; c | d\" {0} prefix-{0}", "C:\\temp\\a&b.png"));

        Assert.Equal(["C:\\out.png"], CommandLineTokenizer.BuildArguments("", "C:\\out.png"));
        Assert.Equal(["--force", "--output", "C:\\out.png", "C:\\out.png"],
            CommandLineTokenizer.BuildArguments("--force --output {0} {0}", "C:\\out.png"));
    }

    [Fact]
    public void UrlExtraction_AndShellBlocking_WorkSafely()
    {
        Assert.Equal("https://example.com/img.png", CommandLineTokenizer.ExtractFirstHttpUrl("Done! https://example.com/img.png.\n"));
        Assert.Equal("https://example.com/a_(b)", CommandLineTokenizer.ExtractFirstHttpUrl("See (https://example.com/a_(b))"));
        Assert.Null(CommandLineTokenizer.ExtractFirstHttpUrl("javascript:alert(1) file:///c:/x.exe"));
        Assert.Null(CommandLineTokenizer.ExtractFirstHttpUrl(""));

        Assert.True(ProcessRunner.IsShellInterpreter("cmd.exe"));
        Assert.True(ProcessRunner.IsShellInterpreter("C:\\Windows\\System32\\WindowsPowerShell\\v1.0\\powershell.exe"));
        Assert.True(ProcessRunner.IsShellInterpreter("pwsh"));
        Assert.False(ProcessRunner.IsShellInterpreter("mspaint.exe"));
        Assert.False(ProcessRunner.IsShellInterpreter("C:\\Tools\\pbrush.exe"));
    }

    private sealed class FakeRunner(Func<ProcessRunRequest, ProcessRunResult> behavior) : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(behavior(request));
    }

    [Fact]
    public async Task OptimizePngHook_OnlyAcceptsValidExitZeroPngsAndCleansUp()
    {
        byte[] sourcePng = MakeColorSwatchPng([Color.Red, Color.Blue]);
        byte[] smallerPng = MakeColorSwatchPng([Color.Red]);

        // Valid optimization accepted.
        var okRunner = new FakeRunner(req =>
        {
            string file = req.Arguments.Last();
            File.WriteAllBytes(file, smallerPng);
            return new ProcessRunResult(0, "", "", false);
        });
        byte[] optimized = await OptimizePngHook.ApplyAsync(sourcePng, "optipng", "{0}", okRunner);
        Assert.Equal(UniqueColors(smallerPng), UniqueColors(optimized));

        // Non-zero exit code falls back.
        byte[] failed = await OptimizePngHook.ApplyAsync(sourcePng, "optipng", "{0}",
            new FakeRunner(_ => new ProcessRunResult(1, "err", "", false)));
        Assert.Equal(sourcePng, failed);

        // Corrupted output falls back.
        byte[] corrupt = await OptimizePngHook.ApplyAsync(sourcePng, "optipng", "{0}",
            new FakeRunner(req =>
            {
                File.WriteAllBytes(req.Arguments.Last(), [1, 2, 3, 4, 5]);
                return new ProcessRunResult(0, "", "", false);
            }));
        Assert.Equal(sourcePng, corrupt);

        // Timeout falls back and cleans temp files.
        byte[] timeout = await OptimizePngHook.ApplyAsync(sourcePng, "optipng", "{0}",
            new FakeRunner(_ => new ProcessRunResult(-1, "", "", true)));
        Assert.Equal(sourcePng, timeout);
        Assert.False(Directory.Exists(Path.Combine(Path.GetTempPath(), "PrintSyncOptimize"))
            && Directory.GetFiles(Path.Combine(Path.GetTempPath(), "PrintSyncOptimize")).Length > 0);
    }
}
