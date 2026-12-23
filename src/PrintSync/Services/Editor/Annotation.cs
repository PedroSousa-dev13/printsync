using System.Text.Json.Serialization;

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
    Blackout,
    Freehand,
    SpeechBubble,
    StepLabel,
    Image,
    Magnify
}

/// <summary>Serializable 2D point used for freehand paths and speech bubble tail tips (absolute image px).</summary>
public readonly record struct PointFData(float X, float Y);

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

    // M13 additions — defaults preserve legacy visuals except the text box (spec: ShowTextBackground=false).
    public Guid Id { get; init; } = Guid.NewGuid();
    public string FillColor { get; init; } = "#00000000";
    public string FontFamily { get; init; } = "Segoe UI";
    public bool FontBold { get; init; } = true;
    public bool FontItalic { get; init; }
    public string TextHAlign { get; init; } = "Near";   // Near | Center | Far
    public string TextVAlign { get; init; } = "Near";   // Near | Center | Far
    public bool ShowTextBackground { get; init; }        // false by default: no fixed dark text box
    public string TextBackgroundColor { get; init; } = "#96000000";
    public bool Shadow { get; init; }
    public string ArrowHeadStyle { get; init; } = "Auto"; // Auto | None | Start | End | Both
    public double RotationAngle { get; init; }           // degrees around object center (0..360)
    public int? BlurRadius { get; init; }                // explicit override when != null
    public int? PixelSize { get; init; }                 // explicit override when != null
    public string HighlightMode { get; init; } = "Area"; // Area | Text | Spotlight (more modes in M14)
    public double MagnificationFactor { get; init; } = 2.0;
    public IReadOnlyList<PointFData>? Points { get; init; } // Freehand points in absolute image px
    public int StepNumber { get; init; }                 // StepLabel number
    public float WrapWidth { get; init; }                // >0 enables text wrapping
    public string? ImageKey { get; init; }               // key into EditorDocument image store for Kind == Image
    public PointFData? TailPoint { get; init; }          // SpeechBubble tail tip in absolute image px

    [JsonIgnore]
    public bool IsLineLike => Kind is AnnotationKind.Line or AnnotationKind.Arrow;

    [JsonIgnore]
    public bool IsTextual => Kind is AnnotationKind.Text or AnnotationKind.SpeechBubble;

    /// <summary>Rectangle-like kinds that are drawn by dragging a box (as opposed to click-to-place text).</summary>
    [JsonIgnore]
    public bool IsRegionLike => Kind is AnnotationKind.Rectangle or AnnotationKind.Ellipse
        or AnnotationKind.Highlight or AnnotationKind.Blur or AnnotationKind.Pixelate or AnnotationKind.Blackout;

    public Annotation? TransformForCrop(int cropX, int cropY, int cropWidth, int cropHeight)
    {
        if (cropWidth <= 0 || cropHeight <= 0) return null;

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

        if (Kind == AnnotationKind.Freehand && Points is { Count: > 0 } pts)
        {
            var kept = pts
                .Where(p => p.X >= cropX && p.Y >= cropY && p.X < cropX + cropWidth && p.Y < cropY + cropHeight)
                .Select(p => new PointFData(p.X - cropX, p.Y - cropY))
                .ToList();
            if (kept.Count < 2) return null;
            return WithPoints(kept);
        }

        if (Kind == AnnotationKind.Text)
        {
            int nx = X - cropX, ny = Y - cropY;
            if (nx >= cropWidth || ny >= cropHeight || nx < -cropWidth / 2 || ny < -cropHeight / 2) return null;
            float newWrap = WrapWidth > 0 ? Math.Min(WrapWidth, Math.Max(8f, cropWidth - Math.Max(0, nx))) : 0;
            return this with { X = Math.Max(0, nx), Y = Math.Max(0, ny), WrapWidth = newWrap };
        }

        if (Kind == AnnotationKind.SpeechBubble)
        {
            int nx = X - cropX, ny = Y - cropY;
            if (nx >= cropWidth || ny >= cropHeight || nx < -cropWidth / 2 || ny < -cropHeight / 2) return null;
            int clampedX = Math.Clamp(nx, 0, Math.Max(0, cropWidth - 1));
            int clampedY = Math.Clamp(ny, 0, Math.Max(0, cropHeight - 1));
            int w = Math.Clamp(Width - (clampedX - nx), 1, cropWidth - clampedX);
            int h = Math.Clamp(Height - (clampedY - ny), 1, cropHeight - clampedY);
            PointFData? newTail = TailPoint is { } tp
                ? new PointFData(
                    Math.Clamp(tp.X - cropX, 0, cropWidth - 1),
                    Math.Clamp(tp.Y - cropY, 0, cropHeight - 1))
                : null;
            float newWrap = WrapWidth > 0 ? Math.Min(WrapWidth, w) : 0;
            return this with { X = clampedX, Y = clampedY, Width = w, Height = h, TailPoint = newTail, WrapWidth = newWrap };
        }

        int left = Math.Max(X, cropX);
        int top = Math.Max(Y, cropY);
        int right = Math.Min(X + Width, cropX + cropWidth);
        int bottom = Math.Min(Y + Height, cropY + cropHeight);
        if (right <= left || bottom <= top) return null;
        return this with { X = left - cropX, Y = top - cropY, Width = right - left, Height = bottom - top };
    }

    internal Annotation WithPoints(IReadOnlyList<PointFData> points)
    {
        if (points.Count == 0) return this with { Points = Array.Empty<PointFData>(), Width = 0, Height = 0 };
        float minX = points.Min(p => p.X), maxX = points.Max(p => p.X);
        float minY = points.Min(p => p.Y), maxY = points.Max(p => p.Y);
        return this with
        {
            Points = points.ToArray(),
            X = (int)Math.Round(minX),
            Y = (int)Math.Round(minY),
            Width = (int)Math.Round(maxX - minX),
            Height = (int)Math.Round(maxY - minY)
        };
    }
}
