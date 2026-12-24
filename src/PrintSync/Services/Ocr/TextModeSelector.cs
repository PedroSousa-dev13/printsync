using System.Text.RegularExpressions;
using PrintSync.Services.Integrations;

namespace PrintSync.Services.Ocr;

/// <summary>Pure selection/ordering logic for screen text mode (OCR blocks → copied text).</summary>
public static class TextModeSelector
{
    public static OcrBlock? FindBlockAt(IReadOnlyList<OcrBlock>? blocks, double x, double y)
    {
        if (blocks is null) return null;
        for (int i = blocks.Count - 1; i >= 0; i--)
        {
            OcrBlock b = blocks[i];
            if (b is null || string.IsNullOrWhiteSpace(b.Text) || b.Width <= 0 || b.Height <= 0) continue;
            if (x >= b.X && x <= b.X + b.Width && y >= b.Y && y <= b.Y + b.Height) return b;
        }
        return null;
    }

    /// <summary>Selects blocks whose center lies inside the rectangle, ordered top-to-bottom then left-to-right.</summary>
    public static List<OcrBlock> SelectByRectangle(IReadOnlyList<OcrBlock>? blocks, double x1, double y1, double x2, double y2)
    {
        if (blocks is null) return [];
        double left = Math.Min(x1, x2), right = Math.Max(x1, x2);
        double top = Math.Min(y1, y2), bottom = Math.Max(y1, y2);
        var selected = new List<OcrBlock>();
        foreach (OcrBlock b in blocks)
        {
            if (b is null || string.IsNullOrWhiteSpace(b.Text)) continue;
            double cx = b.X + b.Width / 2.0;
            double cy = b.Y + b.Height / 2.0;
            if (cx >= left && cx <= right && cy >= top && cy <= bottom) selected.Add(b);
        }
        return OrderBlocks(selected);
    }

    /// <summary>Groups blocks into visual rows (vertical center tolerance based on typical height) and sorts each row by X.</summary>
    public static List<OcrBlock> OrderBlocks(IReadOnlyList<OcrBlock>? blocks)
    {
        var result = new List<OcrBlock>();
        if (blocks is null || blocks.Count == 0) return result;
        List<OcrBlock> valid = blocks.Where(b => b is not null && !string.IsNullOrWhiteSpace(b.Text)).ToList();
        if (valid.Count == 0) return result;

        var heights = valid.Select(b => b.Height).Where(h => h > 0).OrderBy(h => h).ToList();
        double medianHeight = heights.Count > 0 ? heights[heights.Count / 2] : 16;
        double tolerance = Math.Max(8, medianHeight * 0.6);

        var rows = new List<(double CenterY, List<OcrBlock> Items)>();
        foreach (OcrBlock block in valid.OrderBy(b => b.Y + b.Height / 2.0))
        {
            double cy = block.Y + block.Height / 2.0;
            int rowIndex = rows.FindIndex(r => Math.Abs(r.CenterY - cy) <= tolerance);
            if (rowIndex >= 0) rows[rowIndex].Items.Add(block);
            else rows.Add((cy, [block]));
        }
        foreach ((_, List<OcrBlock> items) in rows)
            result.AddRange(items.OrderBy(b => b.X));
        return result;
    }

    public static string BuildText(IReadOnlyList<OcrBlock>? blocks)
    {
        List<OcrBlock> ordered = OrderBlocks(blocks);
        if (ordered.Count == 0) return "";
        var heights = ordered.Select(b => b.Height).Where(h => h > 0).OrderBy(h => h).ToList();
        double medianHeight = heights.Count > 0 ? heights[heights.Count / 2] : 16;
        double tolerance = Math.Max(8, medianHeight * 0.6);

        var lines = new List<string>();
        var currentRow = new List<string>();
        double currentCenterY = double.NaN;
        foreach (OcrBlock block in ordered)
        {
            double cy = block.Y + block.Height / 2.0;
            if (double.IsNaN(currentCenterY) || Math.Abs(cy - currentCenterY) <= tolerance)
            {
                currentRow.Add(block.Text.Trim());
                if (double.IsNaN(currentCenterY)) currentCenterY = cy;
                else currentCenterY = (currentCenterY + cy) / 2.0;
            }
            else
            {
                lines.Add(string.Join(" ", currentRow.Where(s => s.Length > 0)));
                currentRow.Clear();
                currentRow.Add(block.Text.Trim());
                currentCenterY = cy;
            }
        }
        if (currentRow.Count > 0) lines.Add(string.Join(" ", currentRow.Where(s => s.Length > 0)));
        return string.Join(Environment.NewLine, lines.Where(l => l.Length > 0));
    }

    public static string CollapseExtraSpaces(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        return Regex.Replace(text.Trim(), @"\s+", " ");
    }

    public static string? TryExtractHttpUrl(string? text) => CommandLineTokenizer.ExtractFirstHttpUrl(text);
}
