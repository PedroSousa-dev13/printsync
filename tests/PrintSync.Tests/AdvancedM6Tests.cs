using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Text.Json;
using PrintSync.Services;
using PrintSync.Services.Capture;
using PrintSync.Services.Cli;
using PrintSync.Services.Export;
using PrintSync.Services.Mcp;

namespace PrintSync.Tests;

public sealed class AdvancedM6Tests
{
    private static Bitmap MakeRowPattern(int width, int height, int seed = 42)
    {
        var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        var rng = new Random(seed);
        using var g = Graphics.FromImage(bmp);
        for (int y = 0; y < height; y++)
        {
            int r = rng.Next(256), gr = rng.Next(256), b = rng.Next(256);
            using var brush = new SolidBrush(Color.FromArgb(r, gr, b));
            g.FillRectangle(brush, 0, y, width, 1);
        }
        return bmp;
    }

    [Fact]
    public void ScrollingStitcherFindsOverlapAndAppendsOnlyNewRows()
    {
        using var source = MakeRowPattern(140, 1000, seed: 7);
        using var f1 = source.Clone(new Rectangle(0, 0, 140, 320), source.PixelFormat);
        // Scroll offset = 210 -> overlap = 320 - 210 = 110 rows.
        using var f2 = source.Clone(new Rectangle(0, 210, 140, 320), source.PixelFormat);

        int? overlap = ScrollingStitcher.FindOverlap(f1, f2);
        Assert.NotNull(overlap);
        Assert.Equal(110, overlap!.Value);

        using Bitmap combined = ScrollingStitcher.Append(f1, f2, overlap.Value);
        Assert.Equal(140, combined.Width);
        Assert.Equal(320 + (320 - 110), combined.Height);

        using Bitmap expected = source.Clone(new Rectangle(0, 0, 140, 530), source.PixelFormat);
        Assert.Equal(PixelChecksum(expected), PixelChecksum(combined));
    }

    [Fact]
    public void ScrollingStitcherRejectsUnrelatedFrames()
    {
        // Random unrelated noise should not align cleanly.
        using var noise1 = new Bitmap(120, 200);
        using var noise2 = new Bitmap(120, 200);
        var rng = new Random(5);
        for (int y = 0; y < 200; y++)
            for (int x = 0; x < 120; x++)
            {
                noise1.SetPixel(x, y, Color.FromArgb(rng.Next(256), rng.Next(256), rng.Next(256)));
                noise2.SetPixel(x, y, Color.FromArgb(rng.Next(256), rng.Next(256), rng.Next(256)));
            }
        Assert.Null(ScrollingStitcher.FindOverlap(noise1, noise2));
    }

    [Fact]
    public void GifEncoderProducesValidContainerAndRoundtripLzw()
    {
        using var f1 = new Bitmap(40, 24);
        using var f2 = new Bitmap(40, 24);
        using (var g = Graphics.FromImage(f1)) { g.Clear(Color.DarkBlue); g.FillRectangle(Brushes.Gold, 4, 4, 12, 12); }
        using (var g = Graphics.FromImage(f2)) { g.Clear(Color.DarkBlue); g.FillRectangle(Brushes.Gold, 18, 4, 12, 12); }

        byte[] gif = GifEncoder.Encode([f1, f2], delayCentiseconds: 12);
        Assert.Equal("GIF89a", Encoding.ASCII.GetString(gif, 0, 6));
        Assert.Equal(0x3B, gif[^1]);
        Assert.True(Encoding.ASCII.GetString(gif).Contains("NETSCAPE2.0", StringComparison.Ordinal));
        // Two Image Separators (0x2C) preceded by GCEs.
        int firstSep = Array.IndexOf(gif, (byte)0x2C);
        Assert.True(firstSep > 0);

        // LZW stress roundtrip including dictionary resets.
        var rng = new Random(123);
        var data = new byte[45_000];
        for (int i = 0; i < data.Length; i++)
            data[i] = (byte)(i % 997 < 500 ? (i % 32) : rng.Next(256));
        byte[] compressed = GifEncoder.LzwCompress(data, 8);
        byte[] decompressed = LzwDecompress(compressed, 8);
        Assert.Equal(data, decompressed);
    }

    [Fact]
    public void CaptureRecipeSanitizeAndNormalizeDeduplicate()
    {
        var input = new List<CaptureRecipe>
        {
            new() { Name = " Docs ", Mode = "weird", DelaySeconds = 7, PostAction = CaptureRecipe.PostCopy },
            new() { Name = "docs", Mode = CaptureRecipe.ModeWindow, DelaySeconds = 2, PostAction = "bad" },
            new() { Name = "   ", Mode = CaptureRecipe.ModeRegion }
        };
        var list = CaptureRecipe.NormalizeList(input);
        Assert.Single(list);
        Assert.Equal("Docs", list[0].Name);
        Assert.Equal(CaptureRecipe.ModeRegion, list[0].Mode);
        Assert.Equal(0, list[0].DelaySeconds);
        Assert.Equal(CaptureRecipe.PostCopy, list[0].PostAction);

        string json = JsonSerializer.Serialize(new AppSettings { Recipes = list, GifDurationSeconds = 8 });
        var loaded = JsonSerializer.Deserialize<AppSettings>(json)!;
        Assert.Single(loaded.Recipes);
        Assert.Equal(8, loaded.GifDurationSeconds);
    }

    [Fact]
    public void CliOptionsParsesSupportedModes()
    {
        Assert.Equal(CliMode.RunApp, CliOptions.Parse([]).Mode);
        var cap = CliOptions.Parse(["--capture", "window", "--delay", "3", "--out", "shot.png", "--copy"]);
        Assert.Equal(CliMode.Capture, cap.Mode);
        Assert.Equal("window", cap.CaptureTarget);
        Assert.Equal(3, cap.DelaySeconds);
        Assert.Equal("shot.png", cap.OutputPath);
        Assert.True(cap.CopyToClipboard);

        var ocr = CliOptions.Parse(["--ocr", "a b.png"]);
        Assert.Equal(CliMode.Ocr, ocr.Mode);
        Assert.Equal("a b.png", ocr.InputImage);
        Assert.Equal(CliMode.Mcp, CliOptions.Parse(["--mcp"]).Mode);
    }

    [Fact]
    public void McpProtocolHandlesLifecycleToolsAndErrors()
    {
        string toolsJson = """[{"name":"fake","description":"t","inputSchema":{"type":"object"}}]""";
        var mcp = new McpProtocol((name, args) =>
        {
            if (name == "fake") return Task.FromResult(System.Text.Json.Nodes.JsonNode.Parse("{\"content\":[{\"type\":\"text\",\"text\":\"ok\"}]}")!);
            if (name == "boom") throw new InvalidOperationException("exploded");
            return Task.FromResult(System.Text.Json.Nodes.JsonNode.Parse("{\"isError\":true}")!);
        }, toolsJson);

        string init = mcp.HandleLine("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""")!;
        Assert.Contains("\"protocolVersion\":\"2025-06-18\"", init);
        Assert.Contains("\"name\":\"printsync\"", init);
        Assert.Contains($"\"version\":\"{PrintSync.Services.AppVersion.Current}\"", init);

        Assert.Null(mcp.HandleLine("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""));
        Assert.NotNull(mcp.HandleLine("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}"""));

        string call = mcp.HandleLine("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"fake","arguments":{}}}""")!;
        Assert.Contains("\"text\":\"ok\"", call);

        string boom = mcp.HandleLine("""{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"boom"}}""")!;
        Assert.Contains("\"isError\":true", boom);
        Assert.Contains("exploded", boom);

        Assert.Contains("-32601", mcp.HandleLine("""{"jsonrpc":"2.0","id":5,"method":"nope"}""")!);
        Assert.Contains("-32700", mcp.HandleLine("not json")!);

        var output = new StringWriter();
        mcp.Run(new StringReader("{\"jsonrpc\":\"2.0\",\"method\":\"ping\"}\n{\"jsonrpc\":\"2.0\",\"id\":9,\"method\":\"ping\"}\n"), output);
        Assert.Single(output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    private static long PixelChecksum(Bitmap bmp)
    {
        long sum = 0;
        for (int y = 0; y < bmp.Height; y += 7)
            for (int x = 0; x < bmp.Width; x += 11)
            {
                Color c = bmp.GetPixel(x, y);
                sum = sum * 31 + c.R * 3 + c.G * 5 + c.B * 7;
            }
        return sum;
    }

    /// <summary>Reference GIF LZW decoder used to verify the encoder bitstream.</summary>
    private static byte[] LzwDecompress(byte[] input, int minCodeSize)
    {
        int clear = 1 << minCodeSize, eoi = clear + 1;
        var table = new List<byte[]>();
        for (int i = 0; i < clear; i++) table.Add([ (byte)i ]);
        table.Add([]); table.Add([]);
        int next = eoi + 1, codeSize = minCodeSize + 1;
        var output = new List<byte>();
        byte[]? previous = null;
        int bitPos = 0;

        while (bitPos + codeSize <= input.Length * 8)
        {
            int code = 0;
            for (int b = 0; b < codeSize; b++)
            {
                int bitIndex = bitPos++;
                if ((input[bitIndex / 8] & (1 << (bitIndex % 8))) != 0) code |= 1 << b;
            }
            if (code == clear)
            {
                table = new List<byte[]>();
                for (int i = 0; i < clear; i++) table.Add([(byte)i]);
                table.Add([]); table.Add([]);
                next = eoi + 1;
                codeSize = minCodeSize + 1;
                previous = null;
                continue;
            }
            if (code == eoi) break;

            byte[] entry = code < table.Count && table[code].Length > 0
                ? table[code]
                : previous is not null ? [.. previous, previous[0]] : throw new InvalidOperationException("Bad code");

            output.AddRange(entry);
            if (previous is not null && next < 4096)
            {
                table.Add([.. previous, entry[0]]);
                next++;
                if (next == (1 << codeSize) && codeSize < 12) codeSize++;
            }
            previous = entry;
        }
        return output.ToArray();
    }
}
