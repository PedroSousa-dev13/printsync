using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using PrintSync.Services.Localization;

namespace PrintSync.Services.Editor;

/// <summary>Options for deterministic paper-tear clipping.</summary>
public sealed record TornEdgeOptions
{
    public int ToothHeight { get; init; } = 12;
    public int HorizontalToothRange { get; init; } = 20;
    public int VerticalToothRange { get; init; } = 20;
    public bool Left { get; init; } = true;
    public bool Right { get; init; } = true;
    public bool Top { get; init; } = true;
    public bool Bottom { get; init; } = true;
    public bool GenerateShadow { get; init; } = true;
    public int Seed { get; init; } = 1729;
}

/// <summary>Base-image effects used by the Editor Image menu.</summary>
public static class EditorImageTransforms
{
    private const int MaxCanvasDimension = 20_000;
    private const long MaxCanvasPixels = 100_000_000;

    public static Bitmap AddBorder(Bitmap source, int width, Color color)
    {
        ArgumentNullException.ThrowIfNull(source);
        width = Math.Clamp(width, 1, 40);
        var result = NewCanvas(checked(source.Width + width * 2), checked(source.Height + width * 2));
        using Graphics graphics = Graphics.FromImage(result);
        graphics.Clear(color);
        graphics.DrawImage(source, new Rectangle(width, width, source.Width, source.Height),
            new Rectangle(0, 0, source.Width, source.Height), GraphicsUnit.Pixel);
        return result;
    }

    public static Bitmap AddDropShadow(Bitmap source, int offsetX = 6, int offsetY = 6, int blurRadius = 12, float darkness = 0.5f)
    {
        ArgumentNullException.ThrowIfNull(source);
        offsetX = Math.Clamp(offsetX, -30, 30);
        offsetY = Math.Clamp(offsetY, -30, 30);
        blurRadius = Math.Clamp(blurRadius, 2, 50);
        darkness = float.IsFinite(darkness) ? Math.Clamp(darkness, 0f, 1f) : 0.5f;

        int padding = blurRadius * 2;
        int left = checked(padding + Math.Max(0, -offsetX));
        int top = checked(padding + Math.Max(0, -offsetY));
        int right = checked(padding + Math.Max(0, offsetX));
        int bottom = checked(padding + Math.Max(0, offsetY));
        int width = checked(source.Width + left + right);
        int height = checked(source.Height + top + bottom);
        using var shadow = NewCanvas(width, height);

        var matrix = new ColorMatrix(new[]
        {
            new[] { 0f, 0f, 0f, 0f, 0f },
            new[] { 0f, 0f, 0f, 0f, 0f },
            new[] { 0f, 0f, 0f, 0f, 0f },
            new[] { 0f, 0f, 0f, darkness, 0f },
            new[] { 0f, 0f, 0f, 0f, 1f }
        });
        using (var attributes = new ImageAttributes())
        using (Graphics graphics = Graphics.FromImage(shadow))
        {
            attributes.SetColorMatrix(matrix);
            graphics.DrawImage(source,
                new Rectangle(left + offsetX, top + offsetY, source.Width, source.Height),
                0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
        }
        ImageEffects.Blur(shadow, new Rectangle(0, 0, width, height), blurRadius, passes: 2);

        var result = NewCanvas(width, height);
        using (Graphics graphics = Graphics.FromImage(result))
        {
            graphics.DrawImage(shadow, 0, 0, width, height);
            graphics.DrawImage(source, new Rectangle(left, top, source.Width, source.Height),
                new Rectangle(0, 0, source.Width, source.Height), GraphicsUnit.Pixel);
        }
        return result;
    }

    public static Bitmap ApplyTornEdges(Bitmap source, TornEdgeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        TornEdgeOptions opts = options ?? new TornEdgeOptions();
        int toothHeight = Math.Clamp(opts.ToothHeight, 1, Math.Max(1, Math.Min(source.Width, source.Height) / 3));
        int horizontalRange = Math.Clamp(opts.HorizontalToothRange, 4, 100);
        int verticalRange = Math.Clamp(opts.VerticalToothRange, 4, 100);
        if (!opts.Left && !opts.Right && !opts.Top && !opts.Bottom)
            return Copy(source);

        var random = new Random(opts.Seed);
        using var path = new GraphicsPath();
        var points = new List<PointF>(Math.Max(16, (source.Width + source.Height) / 4));
        if (opts.Top) AddEdge(points, horizontal: true, reverse: false, source.Width, source.Height, toothHeight, horizontalRange, random);
        else { points.Add(new PointF(0, 0)); points.Add(new PointF(source.Width, 0)); }
        if (opts.Right) AddEdge(points, horizontal: false, reverse: false, source.Width, source.Height, toothHeight, verticalRange, random);
        else points.Add(new PointF(source.Width, source.Height));
        if (opts.Bottom) AddEdge(points, horizontal: true, reverse: true, source.Width, source.Height, toothHeight, horizontalRange, random);
        else points.Add(new PointF(0, source.Height));
        if (opts.Left) AddEdge(points, horizontal: false, reverse: true, source.Width, source.Height, toothHeight, verticalRange, random);

        path.AddPolygon(points.ToArray());
        var result = NewCanvas(source.Width, source.Height);
        using (Graphics graphics = Graphics.FromImage(result))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.SetClip(path);
            graphics.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height),
                new Rectangle(0, 0, source.Width, source.Height), GraphicsUnit.Pixel);
            if (opts.GenerateShadow)
            {
                using var edge = new Pen(Color.FromArgb(90, 0, 0, 0), Math.Clamp(toothHeight / 3f, 1.5f, 5f));
                graphics.DrawPath(edge, path);
            }
        }
        return result;
    }

    private static void AddEdge(List<PointF> points, bool horizontal, bool reverse, int width, int height,
        int depth, int stepRange, Random random)
    {
        int extent = horizontal ? width : height;
        int edge = horizontal ? height : width;
        int direction = reverse ? -1 : 1;
        int start = reverse ? extent : 0;
        int end = reverse ? 0 : extent;
        int current = start;
        while (reverse ? current >= end : current <= end)
        {
            int inward = current == start || current == end ? 0 : random.Next(0, depth + 1);
            float along = current;
            float across = horizontal
                ? (reverse ? edge - inward : inward)
                : (reverse ? inward : edge - inward);
            if (!horizontal) (along, across) = (across, along);
            points.Add(new PointF(along, across));
            if (current == end) break;
            int step = random.Next(Math.Max(2, stepRange / 2), stepRange + 1);
            current += direction * step;
            current = reverse ? Math.Max(end, current) : Math.Min(end, current);
        }
    }

    private static Bitmap Copy(Bitmap source)
    {
        var copy = NewCanvas(source.Width, source.Height);
        using Graphics graphics = Graphics.FromImage(copy);
        graphics.DrawImage(source, new Rectangle(0, 0, copy.Width, copy.Height),
            new Rectangle(0, 0, source.Width, source.Height), GraphicsUnit.Pixel);
        return copy;
    }

    private static Bitmap NewCanvas(int width, int height)
    {
        if (width is < 1 or > MaxCanvasDimension || height is < 1 or > MaxCanvasDimension
            || (long)width * height > MaxCanvasPixels)
            throw new InvalidOperationException(Localizer.Instance.Get("Editor_Error_EffectCanvasTooLarge"));
        return new Bitmap(width, height, PixelFormat.Format32bppArgb);
    }
}
