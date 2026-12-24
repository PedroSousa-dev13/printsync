using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using PrintSync.Services;
using PrintSync.Services.Cli;
using PrintSync.Services.Export;

namespace PrintSync.Tests;

public sealed class M18CliV2Tests
{
    [Fact]
    public void Parse_CaptureV2Flags()
    {
        CliOptions region = CliOptions.Parse(["--capture", "region", "--region", "10,20,300,200", "--include-cursor", "--format", "webp", "--quality", "77", "--with-ocr", "--copy-text", "--out", "x.webp"]);
        Assert.Null(region.Error);
        Assert.Equal(CliMode.Capture, region.Mode);
        Assert.Equal("region", region.CaptureTarget);
        Assert.Equal("10,20,300,200", region.RegionSpec);
        Assert.True(region.IncludeCursor);
        Assert.Equal("webp", region.Format);
        Assert.Equal(77, region.Quality);
        Assert.True(region.WithOcr);
        Assert.True(region.CopyText);
        Assert.Equal("x.webp", region.OutputPath);

        CliOptions monitor = CliOptions.Parse(["--capture", "screen", "--monitor", "1", "--format", "tif"]);
        Assert.Null(monitor.Error);
        Assert.Equal(1, monitor.MonitorIndex);
        Assert.Equal("tiff", monitor.Format);

        CliOptions window = CliOptions.Parse(["--capture", "window", "--title-regex", "Notepad", "--process", "notepad.exe", "--delay", "2"]);
        Assert.Null(window.Error);
        Assert.Equal("window", window.CaptureTarget);
        Assert.Equal("Notepad", window.WindowTitleRegex);
        Assert.Equal("notepad.exe", window.WindowProcess);
        Assert.Equal(2, window.DelaySeconds);

        Assert.Equal("window", CliOptions.Parse(["--capture", "active_window"]).CaptureTarget);
        Assert.Equal("last_region", CliOptions.Parse(["--capture", "last"]).CaptureTarget);
        Assert.Equal("clipboard", CliOptions.Parse(["--capture", "clipboard"]).CaptureTarget);
        Assert.Equal("screen", CliOptions.Parse(["--capture", "fullscreen"]).CaptureTarget);
    }

    [Theory]
    [InlineData("--region", "1,2,3")]
    [InlineData("--region", "1,2,0,4")]
    [InlineData("--quality", "150")]
    [InlineData("--quality", "0")]
    [InlineData("--format", "bogus")]
    [InlineData("--monitor", "-1")]
    [InlineData("--title-regex", "(")]
    public void Parse_InvalidArguments_SetError(string flag, string value)
    {
        CliOptions options = CliOptions.Parse(["--capture", "region", flag, value]);
        Assert.NotNull(options.Error);
    }

    [Fact]
    public void Parse_UnknownCaptureTargetAndMissingValues_SetError()
    {
        Assert.NotNull(CliOptions.Parse(["--capture", "bogus"]).Error);
        Assert.Equal("screen", CliOptions.Parse(["--capture", "bogus"]).CaptureTarget);
        Assert.NotNull(CliOptions.Parse(["--capture", "screen", "--recipe"]).Error);
        Assert.NotNull(CliOptions.Parse(["--capture", "screen", "--region"]).Error);
    }

    [Fact]
    public void Parse_HelpListsAndRecipeModes()
    {
        CliOptions help = CliOptions.Parse(["--help"]);
        Assert.Equal(CliMode.Help, help.Mode);
        Assert.True(help.ShowHelp);

        Assert.Equal(CliMode.ListWindows, CliOptions.Parse(["--list-windows"]).Mode);
        Assert.Equal(CliMode.ListRecipes, CliOptions.Parse(["--list-recipes"]).Mode);

        CliOptions recipe = CliOptions.Parse(["--recipe", "Docs", "--no-library", "--copy-text"]);
        Assert.Null(recipe.Error);
        Assert.Equal(CliMode.Recipe, recipe.Mode);
        Assert.Equal("Docs", recipe.RecipeName);
        Assert.True(recipe.NoLibrary);
        Assert.True(recipe.CopyText);
    }

    [Fact]
    public void Parse_LegacyBehaviorPreserved()
    {
        Assert.Equal(CliMode.RunApp, CliOptions.Parse([]).Mode);
        var cap = CliOptions.Parse(["--capture", "window", "--delay", "3", "--out", "shot.png", "--copy"]);
        Assert.Equal(CliMode.Capture, cap.Mode);
        Assert.Equal("window", cap.CaptureTarget);
        Assert.Equal(3, cap.DelaySeconds);
        Assert.Equal("shot.png", cap.OutputPath);
        Assert.True(cap.CopyToClipboard);
        Assert.Null(cap.Error);

        var ocr = CliOptions.Parse(["--ocr", "a b.png"]);
        Assert.Equal(CliMode.Ocr, ocr.Mode);
        Assert.Equal("a b.png", ocr.InputImage);
        Assert.Equal(CliMode.Mcp, CliOptions.Parse(["--mcp"]).Mode);
        Assert.Equal("screen", CliOptions.Parse(["--capture", "screen"]).CaptureTarget);
    }

    [Fact]
    public void HelpText_ContainsFlagsAndExitCodes()
    {
        string help = CliHelp.Build();
        foreach (string token in new[] { "--capture", "--region", "--monitor", "--title-regex", "--process", "--format", "--quality", "--with-ocr", "--json-blocks", "--recipe", "--list-recipes", "--list-windows", "--help", "Exit codes:" })
            Assert.Contains(token, help);
        Assert.Equal(0, CliHelp.ExitOk);
        Assert.Equal(2, CliHelp.ExitInvalidArgs);
        Assert.Equal(3, CliHelp.ExitFileExists);
        Assert.Equal(4, CliHelp.ExitTargetNotFound);
    }

    [Fact]
    public void CliCaptureWriter_FormatAndQualityOverrides()
    {
        string dir = Path.Combine(Path.GetTempPath(), "PrintSync-CliV2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var noisy = new Bitmap(120, 90);
            var rng = new Random(3);
            for (int y = 0; y < noisy.Height; y++)
                for (int x = 0; x < noisy.Width; x++)
                    noisy.SetPixel(x, y, Color.FromArgb(rng.Next(256), rng.Next(256), rng.Next(256)));
            var settings = new AppSettings { ExportFormat = "png", FilenameTemplate = "shot_{counter:000}" };

            var bmpOptions = new CliOptions(CliMode.Capture, "screen", null, 0, null, false) { Format = "bmp" };
            CliCaptureWriteResult bmpResult = CliCaptureWriter.Write(noisy, bmpOptions, settings, dir);
            Assert.True(bmpResult.Written);
            Assert.EndsWith(".bmp", bmpResult.FullPath);
            byte[] bmpBytes = File.ReadAllBytes(bmpResult.FullPath);
            Assert.Equal((byte)'B', bmpBytes[0]);
            Assert.Equal((byte)'M', bmpBytes[1]);

            var tiffOptions = new CliOptions(CliMode.Capture, "screen", null, 0, null, false) { Format = "tiff" };
            CliCaptureWriteResult tiffResult = CliCaptureWriter.Write(noisy, tiffOptions, settings, dir);
            Assert.EndsWith(".tiff", tiffResult.FullPath);
            byte[] tiffBytes = File.ReadAllBytes(tiffResult.FullPath);
            Assert.True((tiffBytes[0] == 'I' && tiffBytes[1] == 'I') || (tiffBytes[0] == 'M' && tiffBytes[1] == 'M'));

            string p20 = Path.Combine(dir, "q20.jpg");
            string p95 = Path.Combine(dir, "q95.jpg");
            var q20 = new CliOptions(CliMode.Capture, "screen", p20, 0, null, false) { Format = "jpg", Quality = 20 };
            var q95 = new CliOptions(CliMode.Capture, "screen", p95, 0, null, false) { Format = "jpg", Quality = 95 };
            Assert.True(CliCaptureWriter.Write(noisy, q20, settings).Written);
            Assert.True(CliCaptureWriter.Write(noisy, q95, settings).Written);
            Assert.True(new FileInfo(p95).Length > new FileInfo(p20).Length);

            Assert.Equal(ExportFormat.Jpeg, CliCaptureWriter.ResolveFormat(Path.Combine(dir, "x.png"), settings, "jpg"));
            Assert.Equal(ExportFormat.Tiff, CliCaptureWriter.ResolveFormat(Path.Combine(dir, "x.png"), settings, "tif"));
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }
}
