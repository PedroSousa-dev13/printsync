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

    /// <summary>
    /// Groups word-level OCR blocks into visual lines (rows by vertical-center tolerance, each row
    /// sorted left-to-right). Each line exposes one bounding box and the phrase joined with spaces.
    /// </summary>
    public static List<OcrLine> GroupLines(IReadOnlyList<OcrBlock>? blocks)
    {
        var result = new List<OcrLine>();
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
            if (rowIndex >= 0)
            {
                List<OcrBlock> items = rows[rowIndex].Items;
                items.Add(block);
                double sum = 0;
                foreach (OcrBlock item in items) sum += item.Y + item.Height / 2.0;
                rows[rowIndex] = (sum / items.Count, items);
            }
            else
            {
                rows.Add((cy, [block]));
            }
        }

        foreach ((_, List<OcrBlock> items) in rows.OrderBy(r => r.CenterY))
        {
            List<OcrBlock> ordered = items.OrderBy(b => b.X).ToList();
            string text = string.Join(" ", ordered.Select(b => b.Text.Trim()).Where(t => t.Length > 0));
            if (text.Length == 0) continue;

            double left = ordered.Min(b => b.X);
            double top = ordered.Min(b => b.Y);
            double right = ordered.Max(b => b.X + b.Width);
            double bottom = ordered.Max(b => b.Y + b.Height);
            result.Add(new OcrLine
            {
                Text = text,
                Blocks = ordered,
                X = left,
                Y = top,
                Width = Math.Max(0, right - left),
                Height = Math.Max(0, bottom - top)
            });
        }
        return result;
    }

    public static OcrLine? FindLineAt(IReadOnlyList<OcrLine>? lines, double x, double y)
    {
        if (lines is null) return null;
        for (int i = lines.Count - 1; i >= 0; i--)
        {
            OcrLine line = lines[i];
            if (line is null || string.IsNullOrWhiteSpace(line.Text) || line.Width <= 0 || line.Height <= 0) continue;
            if (x >= line.X && x <= line.X + line.Width && y >= line.Y && y <= line.Y + line.Height) return line;
        }
        return null;
    }

    /// <summary>Screen capture selects line centers. The area picker also accepts a narrow drag across text.</summary>
    public static List<OcrLine> SelectLinesByRectangle(IReadOnlyList<OcrLine>? lines, double x1, double y1, double x2, double y2, bool intersect = false)
    {
        var selected = new List<OcrLine>();
        if (lines is null) return selected;
        double left = Math.Min(x1, x2), right = Math.Max(x1, x2);
        double top = Math.Min(y1, y2), bottom = Math.Max(y1, y2);
        foreach (OcrLine line in lines)
        {
            if (line is null || string.IsNullOrWhiteSpace(line.Text)) continue;
            if (intersect)
            {
                if (line.X < right && line.X + line.Width > left && line.Y < bottom && line.Y + line.Height > top)
                    selected.Add(line);
                continue;
            }
            double cx = line.X + line.Width / 2.0;
            double cy = line.Y + line.Height / 2.0;
            if (cx >= left && cx <= right && cy >= top && cy <= bottom) selected.Add(line);
        }
        return selected;
    }

    public static string BuildText(IReadOnlyList<OcrBlock>? blocks)
    {
        List<OcrLine> lines = GroupLines(blocks);
        return lines.Count == 0 ? "" : string.Join(Environment.NewLine, lines.Select(l => l.Text));
    }

    public static string CollapseExtraSpaces(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        return Regex.Replace(text.Trim(), @"\s+", " ");
    }

    public static string? TryExtractHttpUrl(string? text) => CommandLineTokenizer.ExtractFirstHttpUrl(text);
}
