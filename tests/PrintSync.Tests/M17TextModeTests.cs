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
    public void GroupLines_JoinsWordBlocksIntoOnePhraseBoxPerRow()
    {
        var blocks = new List<OcrBlock>
        {
            B("resultados", 170, 10, 150, 30),
            B("Ainda", 10, 10, 80, 30),
            B("sem", 100, 12, 60, 28),
            B("provider", 130, 60, 80, 20),
            B("escolhe", 20, 60, 70, 20),
            B("um", 95, 60, 30, 20)
        };

        List<OcrLine> lines = TextModeSelector.GroupLines(blocks);

        Assert.Equal(2, lines.Count);
        Assert.Equal("Ainda sem resultados", lines[0].Text);
        Assert.Equal(10, lines[0].X);
        Assert.Equal(10, lines[0].Y);
        Assert.Equal(310, lines[0].Width);
        Assert.Equal(30, lines[0].Height);
        Assert.Equal("escolhe um provider", lines[1].Text);
        Assert.Equal(
            "Ainda sem resultados" + Environment.NewLine + "escolhe um provider",
            TextModeSelector.BuildText(blocks));
    }

    [Fact]
    public void FindLineAt_AndSelectLinesByRectangle_UseGroupedLineBoxes()
    {
        var blocks = new List<OcrBlock>
        {
            B("Ainda", 10, 10, 80, 30),
            B("sem", 100, 12, 60, 28),
            B("resultados", 170, 10, 150, 30),
            B("escolhe", 20, 60, 70, 20),
            B("um", 95, 60, 30, 20),
            B("provider", 130, 60, 80, 20)
        };
        List<OcrLine> lines = TextModeSelector.GroupLines(blocks);

        // Hovering any word (or the gap between words) hits the whole phrase line.
        Assert.Same(lines[0], TextModeSelector.FindLineAt(lines, 50, 25));
        Assert.Same(lines[0], TextModeSelector.FindLineAt(lines, 95, 25));
        Assert.Null(TextModeSelector.FindLineAt(lines, 5, 5));

        var firstOnly = TextModeSelector.SelectLinesByRectangle(lines, 0, 0, 400, 45);
        Assert.Equal(["Ainda sem resultados"], firstOnly.Select(l => l.Text));
        var both = TextModeSelector.SelectLinesByRectangle(lines, 0, 0, 400, 100);
        Assert.Equal(["Ainda sem resultados", "escolhe um provider"], both.Select(l => l.Text));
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
