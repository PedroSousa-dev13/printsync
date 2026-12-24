using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using PrintSync.Services;
using PrintSync.Services.Editor;
using PrintSync.Services.Ocr;

namespace PrintSync.Tests;

public sealed class M17RedactionTests
{
    private static OcrResult MakeOcr(params OcrBlock[] blocks) => new()
    {
        Text = string.Join("\n", blocks.Select(b => b.Text)),
        Lines = blocks.Select(b => b.Text).ToList(),
        Blocks = blocks,
        ImageWidth = 1000,
        ImageHeight = 600,
        ProviderName = "Fake"
    };

    private static OcrBlock Block(string text, double x, double y, double w, double h) => new()
    {
        Text = text, X = x, Y = y, Width = w, Height = h, Confidence = 0.9
    };

    [Fact]
    public void IbanAndLuhnValidators_AcceptValidAndRejectInvalid()
    {
        Assert.True(IbanValidator.IsValidPtIban("PT77000200000123456789015"));
        Assert.True(IbanValidator.IsValidPtIban("pt77 0002 0000 0123456789015"));
        Assert.False(IbanValidator.IsValidPtIban("PT76000200000123456789015")); // wrong check digits
        Assert.False(IbanValidator.IsValidPtIban("PT7700020000012345678901"));  // too short
        Assert.False(IbanValidator.IsValidPtIban("ES77000200000123456789015")); // wrong country
        Assert.False(IbanValidator.IsValidPtIban(""));

        Assert.True(LuhnValidator.IsValid("4111 1111 1111 1111"));
        Assert.True(LuhnValidator.IsValid("4111-1111-1111-1111"));
        Assert.False(LuhnValidator.IsValid("4111 1111 1111 1112"));
        Assert.False(LuhnValidator.IsValid("4111 1111 1111"));
        Assert.False(LuhnValidator.IsValid("4111 1111 1111 111a"));
    }

    [Fact]
    public void FindMatches_EmailPhoneIbanCardPresets_WithGeometryAndNoFalsePositives()
    {
        var emailBlock = Block("Segredo: teste@exemplo.pt", 100, 100, 400, 30);
        var phoneBlock = Block("Tel: +351 912 345 678", 100, 160, 420, 30);
        var ibanBlock = Block("IBAN PT77 0002 0000 0123456789015 fim", 100, 220, 700, 30);
        var cardBlock = Block("Cartão 4111 1111 1111 1111 ok", 100, 280, 520, 30);
        var negativeBlock = Block("12345 123456789012345 PT76 0002 0000 0123456789015 4111 1111 1111 1112 912 345 6789", 100, 340, 900, 30);
        OcrResult ocr = MakeOcr(emailBlock, phoneBlock, ibanBlock, cardBlock, negativeBlock);

        var email = TextRedactionService.FindMatches(ocr, RedactionPresets.Email.Request);
        Assert.Null(email.Warning);
        RedactionMatch emailMatch = Assert.Single(email.Matches);
        Assert.Equal("teste@exemplo.pt", emailMatch.MatchedText);
        Assert.Equal(225.0, emailMatch.Box.X, 1);
        Assert.Equal(97.0, emailMatch.Box.Y, 1);
        Assert.Equal(278.0, emailMatch.Box.Width, 1);
        Assert.Equal(36.0, emailMatch.Box.Height, 1);

        var phone = TextRedactionService.FindMatches(ocr, RedactionPresets.PhonePt.Request);
        Assert.Contains(phone.Matches, m => m.MatchedText == "+351 912 345 678");

        var iban = TextRedactionService.FindMatches(ocr, RedactionPresets.Iban.Request);
        Assert.Single(iban.Matches);
        Assert.Equal("PT77 0002 0000 0123456789015", iban.Matches[0].MatchedText);

        var card = TextRedactionService.FindMatches(ocr, RedactionPresets.CreditCard.Request);
        Assert.Single(card.Matches);
        Assert.Equal("4111 1111 1111 1111", card.Matches[0].MatchedText);

        // Combined presets: no matches from the negative block, and dedup keeps one per zone.
        var combined = TextRedactionService.FindMatchesForPresets(ocr, RedactionPresets.All);
        Assert.Equal(4, combined.Matches.Count);
        Assert.DoesNotContain(combined.Matches, m => m.MatchedText is "12345" or "123456789012345" or "912 345 6789" or "4111 1111 1111 1112"
            || m.MatchedText.Contains("PT76"));
    }

    [Fact]
    public void FindMatches_LiteralOptions_WholeWordCaseAndPartialGeometry()
    {
        var block = Block("João Silva works", 50, 20, 300, 20);
        OcrResult ocr = MakeOcr(block);

        var insensitive = TextRedactionService.FindMatches(ocr, new RedactionRequest { Pattern = "joão", PaddingPx = 0 });
        Assert.Single(insensitive.Matches);
        Assert.Equal("João", insensitive.Matches[0].MatchedText);
        Assert.True(insensitive.Matches[0].Box.Width < block.Width);
        Assert.Equal(block.X, insensitive.Matches[0].Box.X, 1); // starts at line start, clamped to block bounds

        var middle = TextRedactionService.FindMatches(ocr, new RedactionRequest { Pattern = "Silva", PaddingPx = 0 });
        Assert.Single(middle.Matches);
        Assert.True(middle.Matches[0].Box.X > block.X);
        Assert.True(middle.Matches[0].Box.X + middle.Matches[0].Box.Width < block.X + block.Width);

        var sensitive = TextRedactionService.FindMatches(ocr, new RedactionRequest { Pattern = "joão", CaseSensitive = true });
        Assert.Empty(sensitive.Matches);

        var wholeWordMiss = TextRedactionService.FindMatches(ocr, new RedactionRequest { Pattern = "Silv", MatchWholeWord = true });
        Assert.Empty(wholeWordMiss.Matches);

        var wholeWordHit = TextRedactionService.FindMatches(ocr, new RedactionRequest { Pattern = "Silva", MatchWholeWord = true });
        Assert.Single(wholeWordHit.Matches);

        // Full-line match uses the whole block box (expanded by padding, clamped to image).
        var full = TextRedactionService.FindMatches(ocr, new RedactionRequest { Pattern = "João Silva works", PaddingPx = 5 });
        Assert.Single(full.Matches);
        Assert.Equal(45, full.Matches[0].Box.X, 1);
        Assert.Equal(15, full.Matches[0].Box.Y, 1);
        Assert.Equal(310, full.Matches[0].Box.Width, 1);
        Assert.Equal(30, full.Matches[0].Box.Height, 1);
    }

    [Fact]
    public void FindMatches_InvalidRegexAndTimeout_ReturnWarningsWithoutHanging()
    {
        OcrResult ocr = MakeOcr(Block("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa!", 10, 10, 300, 20));

        var invalid = TextRedactionService.FindMatches(ocr, new RedactionRequest { Pattern = "(", UseRegex = true });
        Assert.Equal(TextRedactionService.WarningInvalidRegex, invalid.Warning);
        Assert.Empty(invalid.Matches);

        var sw = Stopwatch.StartNew();
        var timeout = TextRedactionService.FindMatches(ocr, new RedactionRequest { Pattern = "(a+)+$", UseRegex = true });
        sw.Stop();
        Assert.Equal(TextRedactionService.WarningRegexTimeout, timeout.Warning);
        Assert.Empty(timeout.Matches);
        Assert.True(sw.ElapsedMilliseconds < 3000, $"Regex timeout took too long: {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void FindMatchesCombined_DeduplicatesOverlappingMatches()
    {
        OcrResult ocr = MakeOcr(Block("mail teste@exemplo.pt", 20, 20, 300, 20));
        var combined = TextRedactionService.FindMatchesCombined(ocr,
        [
            RedactionPresets.Email.Request,
            new RedactionRequest { Pattern = "teste@exemplo.pt", PaddingPx = 3 }
        ]);
        Assert.Single(combined.Matches);
    }

    private static byte[] RenderSecretPng()
    {
        using var bmp = new Bitmap(1100, 260);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.White);
            using var font = new Font("Arial", 32, FontStyle.Bold);
            g.DrawString("Segredo: teste@exemplo.pt", font, Brushes.Black, 60, 110);
        }
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    [Theory]
    [InlineData("Blackout")]
    [InlineData("Pixelate")]
    [InlineData("Blur")]
    public async Task Redaction_PreventsOcrFromReadingSecretInRenderedOutput(string effect)
    {
        byte[] png = RenderSecretPng();
        using var provider = new RapidOcrProvider();
        OcrResult before = await provider.RecognizeAsync(png);
        Assert.Contains("exemplo.pt", before.Text, StringComparison.OrdinalIgnoreCase);

        var request = RedactionPresets.Email.Request with { Effect = effect, PaddingPx = 3, PixelSize = 16, BlurRadius = 18 };
        RedactionSearchResult search = TextRedactionService.FindMatches(before, request);
        Assert.NotEmpty(search.Matches);
        Assert.Contains(search.Matches, m => m.MatchedText.Contains("exemplo.pt", StringComparison.OrdinalIgnoreCase));

        using var doc = new EditorDocument(png);
        foreach (RedactionMatch match in search.Matches)
            doc.AddAnnotation(TextRedactionService.CreateAnnotation(match, request, doc.Width, doc.Height));

        using Bitmap rendered = doc.Render();
        if (effect == "Blackout")
        {
            RedactionMatch first = search.Matches[0];
            int cx = Math.Clamp((int)(first.Box.X + first.Box.Width / 2), 0, rendered.Width - 1);
            int cy = Math.Clamp((int)(first.Box.Y + first.Box.Height / 2), 0, rendered.Height - 1);
            Color center = rendered.GetPixel(cx, cy);
            Assert.Equal(Color.FromArgb(255, 0, 0, 0), center);
        }

        byte[] renderedPng = ScreenCapture.ToPng(rendered);
        OcrResult after = await provider.RecognizeAsync(renderedPng);
        Assert.DoesNotContain("teste@exemplo.pt", after.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("exemplo.pt", after.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("@exemplo", after.Text, StringComparison.OrdinalIgnoreCase);
    }
}
