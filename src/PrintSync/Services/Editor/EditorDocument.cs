using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;

namespace PrintSync.Services.Editor;

/// <summary>
/// Non-destructive edit session over a captured image: keeps the base bitmap, a list of
/// annotations and an undo stack. Rendering is always done from the original capture, so
/// annotations never degrade pixels; privacy effects (blur/pixelate/blackout) are flattened
/// into the exported PNG.
/// </summary>
public sealed class EditorDocument : IDisposable
{
    private Bitmap _base;
    private List<Annotation> _annotations = [];
    private readonly Stack<Snapshot> _undo = [];
    private readonly Stack<Snapshot> _redo = [];
    private int _baseId;
    private int _nextBaseId = 1;
    private int _cleanBaseId;
    private List<Annotation> _cleanAnnotations = [];

    private sealed record Snapshot(int BaseId, byte[] BasePng, List<Annotation> Annotations);

    public EditorDocument(byte[] pngBytes)
    {
        _base = Decode(pngBytes);
        _baseId = 0;
        _cleanBaseId = 0;
        _cleanAnnotations = new List<Annotation>(_annotations);
    }

    public int Width => _base.Width;
    public int Height => _base.Height;
    public IReadOnlyList<Annotation> Annotations => _annotations;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>
    /// True when the current image and annotations differ from the last clean point (initial
    /// load or MarkClean). Undoing back to that point restores IsDirty = false.
    /// </summary>
    public bool IsDirty => _baseId != _cleanBaseId || !_annotations.SequenceEqual(_cleanAnnotations);

    /// <summary>Marks the current state as clean (e.g. after saving or applying).</summary>
    public void MarkClean()
    {
        _cleanBaseId = _baseId;
        _cleanAnnotations = new List<Annotation>(_annotations);
    }

    public int SuggestedStrokeWidth => Math.Max(2, (int)Math.Round(Math.Min(Width, Height) / 320.0));
    public float SuggestedFontSize => (float)Math.Clamp(Math.Min(Width, Height) / 34.0, 16.0, 64.0);

    private Snapshot CurrentSnapshot() =>
        new(_baseId, ScreenCapture.ToPng(_base), new List<Annotation>(_annotations));

    private void PushUndo()
    {
        _undo.Push(CurrentSnapshot());
    }

    public void AddAnnotation(Annotation annotation)
    {
        PushUndo();
        _redo.Clear();
        _annotations.Add(annotation);
    }

    public bool Undo()
    {
        if (_undo.Count == 0) return false;
        _redo.Push(CurrentSnapshot());
        Restore(_undo.Pop());
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0) return false;
        _undo.Push(CurrentSnapshot());
        Restore(_redo.Pop());
        return true;
    }

    private void Restore(Snapshot snapshot)
    {
        Bitmap restored = Decode(snapshot.BasePng);
        _base.Dispose();
        _base = restored;
        _baseId = snapshot.BaseId;
        _annotations = new List<Annotation>(snapshot.Annotations);
    }

    /// <summary>Destructively crops the base image and shifts/clips existing annotations. Undoable.</summary>
    public bool Crop(int x, int y, int width, int height)
    {
        x = Math.Clamp(x, 0, Math.Max(0, Width - 1));
        y = Math.Clamp(y, 0, Math.Max(0, Height - 1));
        width = Math.Clamp(width, 1, Width - x);
        height = Math.Clamp(height, 1, Height - y);
        if (x == 0 && y == 0 && width == Width && height == Height) return false;

        PushUndo();
        _redo.Clear();

        var cropped = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(cropped))
        {
            g.DrawImage(_base, new Rectangle(0, 0, width, height), new Rectangle(x, y, width, height), GraphicsUnit.Pixel);
        }
        _base.Dispose();
        _base = cropped;
        _baseId = _nextBaseId++;

        var transformed = new List<Annotation>(_annotations.Count);
        foreach (Annotation annotation in _annotations)
        {
            Annotation? moved = annotation.TransformForCrop(x, y, width, height);
            if (moved is not null) transformed.Add(moved);
        }
        _annotations = transformed;
        return true;
    }

    /// <summary>Flattens base image + annotations into a new bitmap that the caller owns.</summary>
    public Bitmap Render()
    {
        var result = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(result))
        {
            g.DrawImage(_base, new Rectangle(0, 0, Width, Height), new Rectangle(0, 0, Width, Height), GraphicsUnit.Pixel);
        }

        foreach (Annotation annotation in _annotations)
        {
            // Pixel effects lock the bitmap directly, so they must run without an active Graphics.
            if (annotation.Kind == AnnotationKind.Pixelate)
            {
                var region = new Rectangle(annotation.X, annotation.Y, Math.Max(1, annotation.Width), Math.Max(1, annotation.Height));
                int block = Math.Clamp(Math.Min(region.Width, region.Height) / 8, 8, 28);
                ImageEffects.Pixelate(result, region, block);
                continue;
            }
            if (annotation.Kind == AnnotationKind.Blur)
            {
                var region = new Rectangle(annotation.X, annotation.Y, Math.Max(1, annotation.Width), Math.Max(1, annotation.Height));
                int radius = Math.Clamp(Math.Min(region.Width, region.Height) / 10, 4, 24);
                ImageEffects.Blur(result, region, radius);
                continue;
            }

            using Graphics g = Graphics.FromImage(result);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            Draw(g, result, annotation);
        }

        return result;
    }

    private void Draw(Graphics g, Bitmap target, Annotation a)
    {
        Color color = ParseColor(a.Color);
        int stroke = Math.Max(1, a.StrokeWidth);

        switch (a.Kind)
        {
            case AnnotationKind.Blackout:
                using (var brush = new SolidBrush(Color.Black))
                    g.FillRectangle(brush, a.X, a.Y, Math.Max(1, a.Width), Math.Max(1, a.Height));
                break;

            case AnnotationKind.Pixelate:
            {
                var region = new Rectangle(a.X, a.Y, Math.Max(1, a.Width), Math.Max(1, a.Height));
                int block = Math.Clamp(Math.Min(region.Width, region.Height) / 8, 8, 28);
                ImageEffects.Pixelate(target, region, block);
                break;
            }

            case AnnotationKind.Blur:
            {
                var region = new Rectangle(a.X, a.Y, Math.Max(1, a.Width), Math.Max(1, a.Height));
                int radius = Math.Clamp(Math.Min(region.Width, region.Height) / 10, 4, 24);
                ImageEffects.Blur(target, region, radius);
                break;
            }

            case AnnotationKind.Highlight:
                using (var brush = new SolidBrush(Color.FromArgb(110, color.R, color.G, color.B)))
                    g.FillRectangle(brush, a.X, a.Y, Math.Max(1, a.Width), Math.Max(1, a.Height));
                break;

            case AnnotationKind.Rectangle:
                using (var pen = MakePen(color, stroke))
                    g.DrawRectangle(pen, a.X, a.Y, Math.Max(1, a.Width), Math.Max(1, a.Height));
                break;

            case AnnotationKind.Ellipse:
                using (var pen = MakePen(color, stroke))
                    g.DrawEllipse(pen, a.X, a.Y, Math.Max(1, a.Width), Math.Max(1, a.Height));
                break;

            case AnnotationKind.Line:
                using (var pen = MakePen(color, stroke))
                    g.DrawLine(pen, a.X, a.Y, a.X + a.Width, a.Y + a.Height);
                break;

            case AnnotationKind.Arrow:
                DrawArrow(g, color, stroke, a.X, a.Y, a.X + a.Width, a.Y + a.Height);
                break;

            case AnnotationKind.Text:
                DrawText(g, a, color);
                break;
        }
    }

    private static void DrawArrow(Graphics g, Color color, int stroke, int x1, int y1, int x2, int y2)
    {
        using var pen = MakePen(color, stroke);
        g.DrawLine(pen, x1, y1, x2, y2);

        double dx = x2 - x1, dy = y2 - y1;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1) return;

        double headLength = Math.Max(stroke * 4.5, 14);
        headLength = Math.Min(headLength, length);
        double angle = Math.Atan2(dy, dx);
        const double spread = Math.PI / 7.0;

        var tip = new PointF(x2, y2);
        var left = new PointF(
            (float)(x2 - headLength * Math.Cos(angle - spread)),
            (float)(y2 - headLength * Math.Sin(angle - spread)));
        var right = new PointF(
            (float)(x2 - headLength * Math.Cos(angle + spread)),
            (float)(y2 - headLength * Math.Sin(angle + spread)));

        using var brush = new SolidBrush(color);
        g.FillPolygon(brush, [tip, left, right]);
    }

    private static void DrawText(Graphics g, Annotation a, Color color)
    {
        if (string.IsNullOrEmpty(a.Text)) return;
        using var font = new Font("Segoe UI", Math.Max(6f, a.FontSize), FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Near };
        SizeF size = g.MeasureString(a.Text, font, 10000, format);
        float pad = Math.Max(3f, a.FontSize * 0.18f);

        using (var background = new SolidBrush(Color.FromArgb(150, 0, 0, 0)))
        {
            g.FillRectangle(background, a.X - pad, a.Y - pad, size.Width + pad * 2, size.Height + pad * 2);
        }
        using var brush = new SolidBrush(color);
        g.DrawString(a.Text, font, brush, a.X, a.Y, format);
    }

    private static Pen MakePen(Color color, int stroke) => new(color, stroke)
    {
        LineJoin = LineJoin.Round,
        StartCap = LineCap.Round,
        EndCap = LineCap.Round
    };

    private static Color ParseColor(string hex)
    {
        try
        {
            return ColorTranslator.FromHtml(hex);
        }
        catch
        {
            return Color.FromArgb(232, 216, 166);
        }
    }

    private static Bitmap Decode(byte[] pngBytes)
    {
        using var ms = new MemoryStream(pngBytes, writable: false);
        using var loaded = new Bitmap(ms);
        var copy = new Bitmap(loaded.Width, loaded.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(copy))
        {
            g.DrawImage(loaded, new Rectangle(0, 0, copy.Width, copy.Height), new Rectangle(0, 0, loaded.Width, loaded.Height), GraphicsUnit.Pixel);
        }
        return copy;
    }

    public void Dispose() => _base.Dispose();
}
