using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using PrintSync.Services;
using PrintSync.Services.Ocr;

namespace PrintSync.Tests;

public sealed class TextAreaSelectionTests
{
    [Fact]
    public void FromDisplayRect_MapsDisplayCoordinatesToImagePixels()
    {
        Rectangle? rect = TextAreaSelection.FromDisplayRect(10, 10, 50, 30, 100, 50, 200, 100);
        Assert.Equal(new Rectangle(20, 20, 80, 40), rect);
    }

    [Fact]
    public void FromDisplayRect_ReversedDragIsEquivalent()
    {
        Rectangle? forward = TextAreaSelection.FromDisplayRect(10, 10, 50, 30, 100, 50, 200, 100);
        Rectangle? reversed = TextAreaSelection.FromDisplayRect(50, 30, 10, 10, 100, 50, 200, 100);
        Assert.Equal(forward, reversed);
    }

    [Fact]
    public void FromDisplayRect_ClampsToImageBounds()
    {
        Rectangle? rect = TextAreaSelection.FromDisplayRect(-20, -10, 250, 90, 100, 50, 200, 100);
        Assert.Equal(new Rectangle(0, 0, 200, 100), rect);
    }

    [Fact]
    public void FromDisplayRect_RejectsTinyOrInvalidSelections()
    {
        Assert.Null(TextAreaSelection.FromDisplayRect(10, 10, 10.2, 10.2, 100, 50, 200, 100));
        Assert.Null(TextAreaSelection.FromDisplayRect(10, 10, 50, 30, 0, 50, 200, 100));
        Assert.Null(TextAreaSelection.FromDisplayRect(10, 10, 50, 30, 100, 50, 0, 100));
    }

    [Fact]
    public void CropPng_ReturnsOnlyTheSelectedRegion()
    {
        using var source = new Bitmap(100, 80);
        using (Graphics g = Graphics.FromImage(source))
        {
            g.Clear(Color.FromArgb(255, 220, 40, 40));
            g.FillRectangle(Brushes.LimeGreen, 10, 20, 30, 15);
        }
        byte[] png = ScreenCapture.ToPng(source);

        byte[] croppedPng = TextAreaSelection.CropPng(png, new Rectangle(10, 20, 30, 15));
        using var ms = new MemoryStream(croppedPng);
        using var cropped = new Bitmap(ms);
        Assert.Equal(30, cropped.Width);
        Assert.Equal(15, cropped.Height);
        Color center = cropped.GetPixel(15, 7);
        Assert.Equal(Color.LimeGreen.R, center.R);
        Assert.Equal(Color.LimeGreen.G, center.G);
        Assert.Equal(Color.LimeGreen.B, center.B);
    }

    [Fact]
    public async Task RecognizeAreaAsync_SendsOnlyCroppedPngToOcrProvider()
    {
        using var source = new Bitmap(120, 60);
        using (Graphics g = Graphics.FromImage(source)) g.Clear(Color.White);
        byte[] png = ScreenCapture.ToPng(source);

        var provider = new RecordingOcrProvider();
        using var ocr = new OcrService([provider]);
        await TextAreaSelection.RecognizeAreaAsync(ocr, png, new Rectangle(15, 10, 40, 20));

        Assert.Equal(1, provider.Calls);
        Assert.Equal(40, provider.LastWidth);
        Assert.Equal(20, provider.LastHeight);
    }

    private sealed class RecordingOcrProvider : IOcrProvider
    {
        public string Name => "RecordingOCR";
        public int Calls;
        public int LastWidth;
        public int LastHeight;

        public Task<OcrResult> RecognizeAsync(byte[] pngBytes, CancellationToken cancellationToken = default)
        {
            Calls++;
            using var ms = new MemoryStream(pngBytes);
            using var bmp = new Bitmap(ms);
            LastWidth = bmp.Width;
            LastHeight = bmp.Height;
            return Task.FromResult(new OcrResult { Text = "area text", Lines = ["area text"], ProviderName = Name });
        }
    }
}
