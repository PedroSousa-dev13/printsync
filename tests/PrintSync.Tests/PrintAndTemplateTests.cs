using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using PrintSync.Services.Destinations;
using PrintSync.Services.Editor;

namespace PrintSync.Tests;

public sealed class PrintAndTemplateTests
{
    [Fact]
    public void PrintLayout_FitByWidthAndHeight_RespectsEnlargeShrinkAndFooter()
    {
        var page = new RectangleF(50, 50, 700, 1000);
        var noFooter = new PrintOptions { Footer = false };
        var wide = PrintLayoutCalculator.Compute(1000, 500, page, noFooter);
        Assert.False(wide.RotateImage);
        Assert.Equal(700f, wide.ImageBounds.Width, 2);
        Assert.Equal(350f, wide.ImageBounds.Height, 2);
        Assert.Equal(50f, wide.ImageBounds.X, 2);
        Assert.Equal(375f, wide.ImageBounds.Y, 2);

        var tallFit = PrintLayoutCalculator.Compute(500, 2000, page, noFooter with { AllowEnlarge = true });
        Assert.False(tallFit.RotateImage);
        Assert.Equal(250f, tallFit.ImageBounds.Width, 2);
        Assert.Equal(1000f, tallFit.ImageBounds.Height, 2);

        var footer = PrintLayoutCalculator.Compute(1000, 1000, page, noFooter with { Footer = true });
        Assert.True(footer.FooterBounds.Height > 0);
        Assert.True(footer.ImageBounds.Bottom <= footer.FooterBounds.Top + 0.5f);

        var noShrink = PrintLayoutCalculator.Compute(5000, 5000, page, new PrintOptions { AllowShrink = false, Center = true, Footer = false });
        Assert.Equal(1f, noShrink.Scale);
        Assert.True(noShrink.ImageBounds.X < page.X);
    }

    [Fact]
    public void PrintLayout_RotationImprovesFitAndCentering()
    {
        var page = new RectangleF(0, 0, 1000, 700);
        var rotated = PrintLayoutCalculator.Compute(600, 1800, page, new PrintOptions { AllowRotate = true, AllowEnlarge = true, Footer = false });
        Assert.True(rotated.RotateImage);
        Assert.Equal(1000f, rotated.ImageBounds.Width, 1);
        Assert.Equal(333.33f, rotated.ImageBounds.Height, 1);
        Assert.Equal(0f, rotated.ImageBounds.X, 1);

        var noRotate = PrintLayoutCalculator.Compute(600, 1800, page, new PrintOptions { AllowRotate = false, AllowEnlarge = true, Footer = false });
        Assert.False(noRotate.RotateImage);
        Assert.True(rotated.Scale > noRotate.Scale);
    }

    [Fact]
    public void PrintPrepareBitmap_MonochromeInvertGrayscalePixels()
    {
        using var source = new Bitmap(3, 1, PixelFormat.Format32bppArgb);
        source.SetPixel(0, 0, Color.FromArgb(255, 100, 100, 100));
        source.SetPixel(1, 0, Color.FromArgb(255, 150, 150, 150));
        source.SetPixel(2, 0, Color.Red);
        using var ms = new MemoryStream();
        source.Save(ms, ImageFormat.Png);

        using var mono = PrintService.PrepareBitmap(ms.ToArray(), new PrintOptions { Monochrome = true, MonochromeThreshold = 127 });
        Assert.Equal(Color.FromArgb(255, 0, 0, 0), mono.GetPixel(0, 0));
        Assert.Equal(Color.FromArgb(255, 255, 255, 255), mono.GetPixel(1, 0));
        Assert.Equal(Color.FromArgb(255, 0, 0, 0), mono.GetPixel(2, 0)); // red luma ~76 is below threshold -> black

        using var inverted = PrintService.PrepareBitmap(ms.ToArray(), new PrintOptions { Invert = true });
        Assert.Equal(155, inverted.GetPixel(0, 0).R);
        Assert.Equal(105, inverted.GetPixel(1, 0).G);
    }

    [Fact]
    public void PrintFooter_FormatTokensSupportsDateDAndDateT()
    {
        var now = new DateTime(2026, 12, 23, 14, 5, 9);
        string result = PrintService.FormatFooter("{date:D} {date:T} - {title}", "Janela", now);
        Assert.EndsWith(" - Janela", result);
        Assert.Contains(now.ToString("D"), result);
        Assert.Contains(now.ToString("T"), result);
    }

    [Fact]
    public void TemplateThumbnail_RendersNonEmptyPreviewAndCachesByFileVersion()
    {
        string dir = Path.Combine(Path.GetTempPath(), "PrintSync-TplThumb-" + Guid.NewGuid().ToString("N"));
        try
        {
            string path = Path.Combine(dir, "Demo.pstemplate");
            var annotations = new List<Annotation>
            {
                new() { Kind = AnnotationKind.Rectangle, X = 50, Y = 40, Width = 100, Height = 60, Color = "#FFFF0000", FillColor = "#00000000", StrokeWidth = 4 },
                new() { Kind = AnnotationKind.Text, X = 60, Y = 50, Width = 80, Height = 24, Text = "Hi", Color = "#FFFFFFFF", FontSize = 18f }
            };
            AnnotationTemplateService.SaveToDirectory(dir, "Demo", 800, 600, annotations, new Dictionary<string, byte[]>());

            byte[]? thumb = AnnotationTemplateService.GetThumbnailPng(path);
            Assert.NotNull(thumb);
            using var bmp = new Bitmap(new MemoryStream(thumb!, false));
            Assert.Equal(320, bmp.Width);
            Assert.Equal(200, bmp.Height);
            // Find at least one reddish stroke pixel from the red rectangle.
            bool foundRed = false;
            for (int y = 0; y < bmp.Height && !foundRed; y += 2)
                for (int x = 0; x < bmp.Width; x += 2)
                {
                    Color c = bmp.GetPixel(x, y);
                    if (c.R > 180 && c.G < 90) { foundRed = true; break; }
                }
            Assert.True(foundRed, "Expected red rectangle stroke in thumbnail");

            // Corrupt template returns null without throwing, and cache invalidates after file rewrite.
            File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
            Assert.Null(AnnotationTemplateService.GetThumbnailPng(path));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    [Trait("Category", "ManualSmoke")]
    public void Smoke_MicrosoftPrintToPdf_WritesValidPdfFile()
    {
        if (Environment.GetEnvironmentVariable("PRINTSYNC_PRINT_SMOKE") != "1") return;
        string outPath = Path.Combine(Path.GetTempPath(), "PrintSync-PrintSmoke-" + Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            using var bmp = new Bitmap(900, 500);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                g.DrawRectangle(new Pen(Color.Navy, 4), 30, 30, 840, 440);
                g.DrawString("PrintSync print smoke test 2026", new Font("Segoe UI", 28), Brushes.Black, 80, 200);
            }
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);

            byte[] png = ms.ToArray();
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    PrintService.PrintToFile(png, "Microsoft Print to PDF", outPath,
                        new PrintOptions { PrinterName = "Microsoft Print to PDF", Footer = true, Center = true });
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure is not null) throw failure;

            Assert.True(File.Exists(outPath), "PDF output was not created.");
            byte[] bytes = File.ReadAllBytes(outPath);
            Assert.True(bytes.Length > 2048, $"PDF too small ({bytes.Length} bytes).");
            Assert.Equal("%PDF-"u8.ToArray(), bytes.Take(5).ToArray());
        }
        finally
        {
            try { if (File.Exists(outPath)) File.Delete(outPath); } catch { }
        }
    }
}
