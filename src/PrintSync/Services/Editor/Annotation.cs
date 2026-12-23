namespace PrintSync.Services.Editor;

public enum AnnotationKind
{
    Rectangle,
    Ellipse,
    Line,
    Arrow,
    Text,
    Highlight,
    Blur,
    Pixelate,
    Blackout
}

/// <summary>
/// One non-destructive edit instruction in image pixel coordinates.
/// Rectangle-like shapes use X/Y as the top-left corner and positive Width/Height.
/// Line and Arrow use X/Y as the start point and Width/Height as signed deltas.
/// Text uses X/Y as the top-left corner of the text box.
/// </summary>
public sealed record Annotation
{
    public AnnotationKind Kind { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public string Color { get; init; } = "#E8D8A6";
    public int StrokeWidth { get; init; } = 4;
    public string Text { get; init; } = "";
    public float FontSize { get; init; } = 28f;

    public bool IsLineLike => Kind is AnnotationKind.Line or AnnotationKind.Arrow;

    /// <summary>Rectangle-like kinds that are drawn by dragging a box (as opposed to click-to-place text).</summary>
    public bool IsRegionLike => Kind is AnnotationKind.Rectangle or AnnotationKind.Ellipse
        or AnnotationKind.Highlight or AnnotationKind.Blur or AnnotationKind.Pixelate or AnnotationKind.Blackout;

    public Annotation? TransformForCrop(int cropX, int cropY, int cropWidth, int cropHeight)
    {
        if (IsLineLike)
        {
            int x1 = X - cropX, y1 = Y - cropY;
            int x2 = X + Width - cropX, y2 = Y + Height - cropY;
            bool in1 = x1 >= 0 && y1 >= 0 && x1 < cropWidth && y1 < cropHeight;
            bool in2 = x2 >= 0 && y2 >= 0 && x2 < cropWidth && y2 < cropHeight;
            if (!in1 && !in2) return null;
            x1 = Math.Clamp(x1, 0, cropWidth - 1);
            y1 = Math.Clamp(y1, 0, cropHeight - 1);
            x2 = Math.Clamp(x2, 0, cropWidth - 1);
            y2 = Math.Clamp(y2, 0, cropHeight - 1);
            return this with { X = x1, Y = y1, Width = x2 - x1, Height = y2 - y1 };
        }

        if (Kind == AnnotationKind.Text)
        {
            int nx = X - cropX, ny = Y - cropY;
            if (nx >= cropWidth || ny >= cropHeight || nx < -cropWidth / 2 || ny < -cropHeight / 2) return null;
            return this with { X = Math.Max(0, nx), Y = Math.Max(0, ny) };
        }

        int left = Math.Max(X, cropX);
        int top = Math.Max(Y, cropY);
        int right = Math.Min(X + Width, cropX + cropWidth);
        int bottom = Math.Min(Y + Height, cropY + cropHeight);
        if (right <= left || bottom <= top) return null;
        return this with { X = left - cropX, Y = top - cropY, Width = right - left, Height = bottom - top };
    }
}
