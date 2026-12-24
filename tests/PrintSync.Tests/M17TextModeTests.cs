using System.IO;
using PrintSync.Services;
using PrintSync.Services.Ocr;

namespace PrintSync.Tests;

public sealed class M17TextModeTests
{
    private static OcrBlock B(string text, double x, double y, double w, double h) =>
        new() { Text = text, X = x, Y = y, Width = w, Height = h, Confidence = 0.9 };

    [Fact]
    public void FindBlockAt_ReturnsContainingBlockAndNullOutside()
    {
        var blocks = new List<OcrBlock> { B("Alpha", 10, 10, 100, 20), B("Beta", 200, 10, 80, 20) };
        Assert.Same(blocks[0], TextModeSelector.FindBlockAt(blocks, 50, 20));
        Assert.Same(blocks[1], TextModeSelector.FindBlockAt(blocks, 280, 15));
        Assert.Null(TextModeSelector.FindBlockAt(blocks, 150, 20));
        Assert.Null(TextModeSelector.FindBlockAt(blocks, 5, 5));
        Assert.Null(TextModeSelector.FindBlockAt([], 10, 10));
    }

    [Fact]
    public void SelectByRectangle_UsesCenterCriterion_AndOrdersRowsLeftToRight()
    {
        var a = B("Alpha", 10, 10, 100, 20);   // center (60, 20)
        var b = B("Beta", 200, 12, 80, 20);    // center (240, 22)
        var c = B("Gamma", 20, 100, 150, 20);  // center (95, 110)
        var d = B("Delta", 250, 104, 60, 20);  // center (280, 114)
        var blocks = new List<OcrBlock> { d, c, b, a };

        // Covers only the left edge of Gamma (box intersects, center outside) -> excluded.
        Assert.Empty(TextModeSelector.SelectByRectangle(blocks, 20, 90, 50, 130));

        var row1 = TextModeSelector.SelectByRectangle(blocks, 0, 0, 260, 60);
        Assert.Equal(["Alpha", "Beta"], row1.Select(x => x.Text));

        var all = TextModeSelector.SelectByRectangle(blocks, 0, 0, 400, 200);
        Assert.Equal(["Alpha", "Beta", "Gamma", "Delta"], all.Select(x => x.Text));

        // Reversed drag coordinates behave identically.
        var reversed = TextModeSelector.SelectByRectangle(blocks, 400, 200, 0, 0);
        Assert.Equal(4, reversed.Count);

        Assert.Equal("Alpha Beta" + Environment.NewLine + "Gamma Delta", TextModeSelector.BuildText([d, c, b, a]));
    }

    [Fact]
    public void OrderBlocks_GroupsNearbyRowsByMedianHeightTolerance()
    {
        var blocks = new List<OcrBlock>
        {
            B("Right", 300, 102, 60, 20),
            B("Left", 10, 100, 60, 20),
            B("Below", 15, 140, 80, 20),
            B("Top", 40, 10, 50, 20)
        };
        var ordered = TextModeSelector.OrderBlocks(blocks);
        Assert.Equal(["Top", "Left", "Right", "Below"], ordered.Select(x => x.Text));
    }

    [Fact]
    public void CollapseExtraSpaces_AndTryExtractHttpUrl_WorkSafely()
    {
        Assert.Equal("hello world 123", TextModeSelector.CollapseExtraSpaces("  hello   world\t123 \n"));
        Assert.Equal("", TextModeSelector.CollapseExtraSpaces(null));

        Assert.Equal("https://example.com/a_(b)", TextModeSelector.TryExtractHttpUrl("See (https://example.com/a_(b))"));
        Assert.Null(TextModeSelector.TryExtractHttpUrl("javascript:alert(1)"));
        Assert.Null(TextModeSelector.TryExtractHttpUrl("plain text without link"));
    }

    [Fact]
    public void AppSettings_TextModePostActionNormalizes()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ps-textmode-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, "{\"TextModePostAction\":\"copy_and_show\"}");
            Assert.Equal(AppSettings.TextModeCopyAndShow, AppSettings.Load(path).TextModePostAction);

            File.WriteAllText(path, "{\"TextModePostAction\":\"bogus\"}");
            Assert.Equal(AppSettings.TextModeCopyAndClose, AppSettings.Load(path).TextModePostAction);

            Assert.Contains("capture_text_mode", AppSettings.SupportedTrayActions);
            Assert.Equal("copy_and_close", new AppSettings().TextModePostAction);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}
