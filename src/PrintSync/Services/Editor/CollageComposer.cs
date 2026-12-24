using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace PrintSync.Services.Editor;

public sealed record CollageOptions
{
    public string Layout { get; init; } = CollageComposer.LayoutGrid;
    /// <summary>1..4; 0 or null = automatic based on image count.</summary>
    public int? Columns { get; init; }
    /// <summary>Fixed cell width; 0 = min(800, widest image).</summary>
    public int CellWidth { get; init; }
    public int Padding { get; init; } = 16;
    public int Margin { get; init; } = 16;
    public int BorderWidth { get; init; }
    public Color BackgroundColor { get; init; } = Color.FromArgb(255, 255, 255, 255);
    public Color BorderColor { get; init; } = Color.FromArgb(255, 40, 40, 40);
}

public sealed record CollageLayout(
    int CanvasWidth,
    int CanvasHeight,
    IReadOnlyList<Rectangle> Cells,
    IReadOnlyList<Rectangle> ImageRects);

/// <summary>
/// Pure geometry + simple GDI+ rendering for combining captures into one image (M20.2).
/// </summary>
public static class CollageComposer
{
    public const string LayoutGrid = "Grid";
    public const string LayoutStackVertical = "StackVertical";
    public const string LayoutStackHorizontal = "StackHorizontal";
    public const int MaxImages = 24;

    public static string NormalizeLayout(string? layout) => layout?.Trim() switch
    {
        LayoutStackVertical => LayoutStackVertical,
        LayoutStackHorizontal => LayoutStackHorizontal,
        _ => LayoutGrid
    };

    public static int ResolveColumns(int count, int? columns)
    {
        if (columns is > 0) return Math.Clamp(columns.Value, 1, 4);
        return count switch
        {
            <= 1 => 1,
            2 => 2,
            <= 4 => 2,
            <= 6 => 3,
            _ => 4
        };
    }

    /// <summary>Aspect-preserving fit of <paramref name="image"/> inside <paramref name="cell"/> (centered).</summary>
    public static Rectangle Fit(Rectangle cell, Size image)
    {
        if (image.Width <= 0 || image.Height <= 0 || cell.Width <= 0 || cell.Height <= 0) return Rectangle.Empty;
        double scale = Math.Min((double)cell.Width / image.Width, (double)cell.Height / image.Height);
        int w = Math.Max(1, (int)Math.Round(image.Width * scale));
        int h = Math.Max(1, (int)Math.Round(image.Height * scale));
        return new Rectangle(
            cell.X + (cell.Width - w) / 2,
            cell.Y + (cell.Height - h) / 2,
            w, h);
    }

    /// <summary>
    /// Computes cell rectangles, fitted image rectangles and the total canvas size without touching GDI+.
    /// </summary>
    public static CollageLayout ComputeLayout(IReadOnlyList<Size> sizes, CollageOptions options)
    {
        ArgumentNullException.ThrowIfNull(sizes);
        ArgumentNullException.ThrowIfNull(options);
        if (sizes.Count == 0) return new CollageLayout(0, 0, [], []);

        int margin = Math.Clamp(options.Margin, 0, 200);
        int padding = Math.Clamp(options.Padding, 0, 200);
        string layout = NormalizeLayout(options.Layout);
        int cellWidth = options.CellWidth > 0
            ? Math.Clamp(options.CellWidth, 32, 4000)
            : Math.Clamp(sizes.Max(s => s.Width), 32, 800);

        var cells = new List<Rectangle>(sizes.Count);
        var imageRects = new List<Rectangle>(sizes.Count);

        if (layout == LayoutStackVertical)
        {
            int y = margin;
            foreach (Size size in sizes)
            {
                int h = FitHeightForWidth(cellWidth, size);
                var cell = new Rectangle(margin, y, cellWidth, h);
                cells.Add(cell);
                imageRects.Add(Fit(cell, size));
                y += h + padding;
            }
            int totalHeight = Math.Max(margin, y - padding) + margin;
            return new CollageLayout(cellWidth + 2 * margin, totalHeight, cells, imageRects);
        }

        if (layout == LayoutStackHorizontal)
        {
            int x = margin;
            int maxHeight = 1;
            var rawCells = new List<Rectangle>(sizes.Count);
            foreach (Size size in sizes)
            {
                int h = FitHeightForWidth(cellWidth, size);
                rawCells.Add(new Rectangle(x, margin, cellWidth, h));
                maxHeight = Math.Max(maxHeight, h);
                x += cellWidth + padding;
            }
            int totalWidth = Math.Max(margin, x - padding) + margin;
            for (int i = 0; i < rawCells.Count; i++)
            {
                var cell = new Rectangle(rawCells[i].X, margin, rawCells[i].Width, maxHeight);
                cells.Add(cell);
                imageRects.Add(Fit(cell, sizes[i]));
            }
            return new CollageLayout(totalWidth, maxHeight + 2 * margin, cells, imageRects);
        }

        int columns = ResolveColumns(sizes.Count, options.Columns);
        int rowCount = (sizes.Count + columns - 1) / columns;
        var rowHeights = new int[rowCount];
        for (int row = 0; row < rowCount; row++)
        {
            int maxH = 1;
            for (int col = 0; col < columns; col++)
            {
                int idx = row * columns + col;
                if (idx >= sizes.Count) break;
                maxH = Math.Max(maxH, FitHeightForWidth(cellWidth, sizes[idx]));
            }
            rowHeights[row] = maxH;
        }

        int[] rowY = new int[rowCount];
        int cursorY = margin;
        for (int row = 0; row < rowCount; row++)
        {
            rowY[row] = cursorY;
            cursorY += rowHeights[row] + padding;
        }
        int canvasWidth = columns * cellWidth + (columns - 1) * padding + 2 * margin;
        int canvasHeight = Math.Max(margin, cursorY - padding) + margin;

        for (int i = 0; i < sizes.Count; i++)
        {
            int row = i / columns, col = i % columns;
            var cell = new Rectangle(margin + col * (cellWidth + padding), rowY[row], cellWidth, rowHeights[row]);
            cells.Add(cell);
            imageRects.Add(Fit(cell, sizes[i]));
        }
        return new CollageLayout(canvasWidth, canvasHeight, cells, imageRects);
    }

    /// <summary>Renders the composed bitmap. Caller owns the returned <see cref="Bitmap"/>.</summary>
    public static Bitmap Compose(IReadOnlyList<Bitmap> images, CollageOptions options)
    {
        ArgumentNullException.ThrowIfNull(images);
        if (images.Count == 0 || images.Count > MaxImages)
            throw new ArgumentOutOfRangeException(nameof(images), $"Provide 1..{MaxImages} images.");

        var sizes = images.Select(i => i.Size).ToList();
        CollageLayout layout = ComputeLayout(sizes, options);
        var result = new Bitmap(layout.CanvasWidth, layout.CanvasHeight, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(result))
        {
            g.Clear(options.BackgroundColor);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            for (int i = 0; i < images.Count; i++)
            {
                Rectangle dest = layout.ImageRects[i];
                if (dest.Width <= 0 || dest.Height <= 0) continue;
                g.DrawImage(images[i], dest);
                if (options.BorderWidth > 0)
                {
                    using var pen = new Pen(options.BorderColor, options.BorderWidth);
                    g.DrawRectangle(pen, dest.X, dest.Y, dest.Width - 1, dest.Height - 1);
                }
            }
        }
        return result;
    }

    private static int FitHeightForWidth(int cellWidth, Size image)
    {
        if (image.Width <= 0 || image.Height <= 0) return 1;
        return Math.Max(1, (int)Math.Round((double)image.Height * cellWidth / image.Width));
    }
}
