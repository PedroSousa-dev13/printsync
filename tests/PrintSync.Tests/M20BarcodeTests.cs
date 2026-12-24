using System.Drawing;
using PrintSync.Services.Scan;

namespace PrintSync.Tests;

public class M20BarcodeTests
{
    [Theory]
    [InlineData("https://exemplo.pt/teste-123")]
    [InlineData("Olá 123")]
    [InlineData("Ação 123 çãõ — UTF-8")]
    public void GenerateQr_Decode_RoundTripsExactly(string text)
    {
        using Bitmap qr = BarcodeService.GenerateQr(text, 240, 4);
        Assert.Equal(240, qr.Width);
        Assert.Equal(240, qr.Height);

        IReadOnlyList<DecodedCode> codes = BarcodeService.Decode(qr);
        Assert.Single(codes);
        Assert.Equal("QR_CODE", codes[0].Format);
        Assert.Equal(text, codes[0].Text);
        Assert.True(codes[0].BoundsInImage.Width > 0);
        Assert.True(codes[0].BoundsInImage.Height > 0);
        Assert.True(codes[0].BoundsInImage.Right <= qr.Width + 1);
        Assert.True(codes[0].BoundsInImage.Bottom <= qr.Height + 1);
    }

    [Fact]
    public void Decode_NoQr_ReturnsEmptyWithoutThrowing()
    {
        using var blank = new Bitmap(320, 200);
        using (var g = Graphics.FromImage(blank)) g.Clear(Color.White);
        Assert.Empty(BarcodeService.Decode(blank));
    }

    [Fact]
    public void Decode_DownscaledImage_RescalesBoundsToOriginalCoordinates()
    {
        // Generate a 200px QR, embed it at a known offset in a 3200px wide white canvas.
        using Bitmap qr = BarcodeService.GenerateQr("https://exemplo.pt/escala", 200, 4);
        using var canvas = new Bitmap(3200, 240);
        using (var g = Graphics.FromImage(canvas))
        {
            g.Clear(Color.White);
            g.DrawImage(qr, 1000, 20);
        }

        IReadOnlyList<DecodedCode> codes = BarcodeService.Decode(canvas, BarcodeService.FormatQr, 1600);
        Assert.Single(codes);
        Assert.Equal("https://exemplo.pt/escala", codes[0].Text);
        // Bounds must be in original 3200px coordinates, not in the 1600px scan coordinates.
        Assert.InRange(codes[0].BoundsInImage.X, 950, 1250);
        Assert.InRange(codes[0].BoundsInImage.Y, 0, 120);
        Assert.InRange(codes[0].BoundsInImage.Width, 80, 260);
    }

    [Fact]
    public void GenerateQr_RespectsQuietZoneAndColors()
    {
        using Bitmap qr = BarcodeService.GenerateQr(
            "quiet", 200, 4,
            Color.FromArgb(255, 20, 40, 60),
            Color.FromArgb(255, 250, 245, 240));
        // Top-left corner lies inside the quiet zone.
        Assert.Equal(Color.FromArgb(255, 250, 245, 240), qr.GetPixel(0, 0));
        IReadOnlyList<DecodedCode> codes = BarcodeService.Decode(qr);
        Assert.Single(codes);
        Assert.Equal("quiet", codes[0].Text);
    }

    [Fact]
    public void NormalizeFormats_And_SafeUrlValidation()
    {
        Assert.Equal(BarcodeService.FormatQr, BarcodeService.NormalizeFormats(null));
        Assert.Equal(BarcodeService.FormatQr, BarcodeService.NormalizeFormats("qr"));
        Assert.Equal(BarcodeService.FormatAll, BarcodeService.NormalizeFormats("ALL"));

        Assert.True(BarcodeService.TryGetSafeHttpUrl(" https://exemplo.pt/a ", out string url));
        Assert.Equal("https://exemplo.pt/a", url);
        Assert.False(BarcodeService.TryGetSafeHttpUrl("javascript:alert(1)", out _));
        Assert.False(BarcodeService.TryGetSafeHttpUrl("file:///C:/Windows/win.ini", out _));
        Assert.False(BarcodeService.TryGetSafeHttpUrl("not a url", out _));
    }
}
