namespace PrintSync.Services.Editor;

/// <summary>
/// Value equality for <see cref="Annotation"/> including deep sequence comparison of
/// <see cref="Annotation.Points"/> (record default equality would compare the list reference).
/// </summary>
public sealed class AnnotationComparer : IEqualityComparer<Annotation>
{
    public static readonly AnnotationComparer Instance = new();

    public bool Equals(Annotation? x, Annotation? y)
    {
        if (ReferenceEquals(x, y)) return true;
        if (x is null || y is null) return false;

        if (x.Kind != y.Kind || x.X != y.X || x.Y != y.Y || x.Width != y.Width || x.Height != y.Height
            || x.Color != y.Color || x.StrokeWidth != y.StrokeWidth || x.Text != y.Text
            || x.FontSize != y.FontSize || x.FillColor != y.FillColor || x.FontFamily != y.FontFamily
            || x.FontBold != y.FontBold || x.FontItalic != y.FontItalic
            || x.TextHAlign != y.TextHAlign || x.TextVAlign != y.TextVAlign
            || x.ShowTextBackground != y.ShowTextBackground || x.TextBackgroundColor != y.TextBackgroundColor
            || x.Shadow != y.Shadow || x.ArrowHeadStyle != y.ArrowHeadStyle
            || x.RotationAngle != y.RotationAngle || x.BlurRadius != y.BlurRadius || x.PixelSize != y.PixelSize
            || x.HighlightMode != y.HighlightMode || x.MagnificationFactor != y.MagnificationFactor
            || x.StepNumber != y.StepNumber || x.WrapWidth != y.WrapWidth || x.ImageKey != y.ImageKey)
        {
            return false;
        }

        // Id is intentionally compared so replacing an object with a fresh clone counts as a change.
        if (x.Id != y.Id) return false;

        if (x.TailPoint is { } t1)
        {
            if (y.TailPoint is not { } t2 || t1.X != t2.X || t1.Y != t2.Y) return false;
        }
        else if (y.TailPoint is not null)
        {
            return false;
        }

        if (x.Points is null) return y.Points is null || y.Points.Count == 0;
        if (y.Points is null || x.Points.Count != y.Points.Count) return false;
        for (int i = 0; i < x.Points.Count; i++)
        {
            if (x.Points[i].X != y.Points[i].X || x.Points[i].Y != y.Points[i].Y) return false;
        }
        return true;
    }

    public int GetHashCode(Annotation obj)
    {
        int h = HashCode.Combine(obj.Kind, obj.X, obj.Y, obj.Width, obj.Height, obj.Color, obj.StrokeWidth);
        h = HashCode.Combine(h, obj.Text, obj.FontSize, obj.FillColor, obj.RotationAngle, obj.Id);
        if (obj.Points is not null)
        {
            foreach (var p in obj.Points) h = HashCode.Combine(h, p.X, p.Y);
        }
        return h;
    }

    public static bool AnnotationsEqual(Annotation a, Annotation b) => Instance.Equals(a, b);

    public static Annotation Clone(Annotation a) => a with
    {
        Points = a.Points?.ToArray()
    };
}
