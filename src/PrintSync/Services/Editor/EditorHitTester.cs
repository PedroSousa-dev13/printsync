using System.Drawing;

namespace PrintSync.Services.Editor;

public enum Handle
{
    None,
    Body,
    TopLeft, Top, TopRight,
    Right,
    BottomRight, Bottom, BottomLeft,
    Left,
    Start, End,   // Line / Arrow endpoints
    Rotate,
    Tail          // SpeechBubble tail tip
}

public readonly record struct HandleSpot(Handle Handle, PointF Position);

public readonly record struct EditorHitResult(Guid? AnnotationId, Handle Handle)
{
    public static readonly EditorHitResult Miss = new(null, Handle.None);
    public bool IsHit => AnnotationId.HasValue;
}

/// <summary>
/// Pure geometry hit-testing and selection rules for the editor. No WPF/UI dependencies.
/// Iteration is back-to-front so the topmost drawn object wins overlapping clicks.
/// </summary>
public static class EditorHitTester
{
    public static List<HandleSpot> GetHandles(Annotation a, RectangleF bounds, float rotateOffsetImagePx)
    {
        var spots = new List<HandleSpot>(10);
        if (a.IsLineLike)
        {
            spots.Add(new HandleSpot(Handle.Start, new PointF(a.X, a.Y)));
            spots.Add(new HandleSpot(Handle.End, new PointF(a.X + a.Width, a.Y + a.Height)));
        }
        else
        {
            float l = bounds.Left, t = bounds.Top, r = bounds.Right, b = bounds.Bottom;
            float cx = (l + r) / 2f, cy = (t + b) / 2f;
            Add(Handle.TopLeft, new PointF(l, t));
            Add(Handle.Top, new PointF(cx, t));
            Add(Handle.TopRight, new PointF(r, t));
            Add(Handle.Right, new PointF(r, cy));
            Add(Handle.BottomRight, new PointF(r, b));
            Add(Handle.Bottom, new PointF(cx, b));
            Add(Handle.BottomLeft, new PointF(l, b));
            Add(Handle.Left, new PointF(l, cy));

            if (a.Kind == AnnotationKind.SpeechBubble)
            {
                PointF tip = a.TailPoint is { } tp
                    ? new PointF(tp.X, tp.Y)
                    : EditorDocument.ComputeDefaultTailPoint(a.X, a.Y, Math.Max(8, a.Width), Math.Max(8, a.Height));
                spots.Add(new HandleSpot(Handle.Tail, tip));
            }
        }

        float centerX = a.IsLineLike ? a.X + a.Width / 2f : bounds.X + bounds.Width / 2f;
        spots.Add(new HandleSpot(Handle.Rotate, new PointF(centerX, bounds.Top - rotateOffsetImagePx)));
        return spots;

        void Add(Handle h, PointF pt)
        {
            if (!a.IsLineLike && a.Kind != AnnotationKind.Freehand && a.RotationAngle != 0)
            {
                PointF center = new(bounds.X + bounds.Width / 2f, bounds.Y + bounds.Height / 2f);
                pt = RotatePoint(pt, center, a.RotationAngle);
            }
            spots.Add(new HandleSpot(h, pt));
        }
    }

    /// <summary>
    /// Topmost body hit (or null). Line/Arrow and Freehand use distance-to-segment with tolerance
    /// plus half the stroke width; other objects use their bounds rotated around their center.
    /// </summary>
    public static Guid? HitTest(
        IReadOnlyList<Annotation> annotations,
        PointF imagePoint,
        float toleranceImagePx,
        Func<Guid, RectangleF> getBounds)
    {
        if (annotations is null || annotations.Count == 0) return null;
        float tol = Math.Max(0f, toleranceImagePx);

        for (int i = annotations.Count - 1; i >= 0; i--)
        {
            Annotation a = annotations[i];
            if (HitsBody(a, imagePoint, tol, getBounds)) return a.Id;
        }
        return null;
    }

    /// <summary>
    /// Full hit priority: transform handles of already-selected objects -> body of topmost object.
    /// </summary>
    public static EditorHitResult HitTestHandlesOrBody(
        IReadOnlyList<Annotation> annotations,
        PointF imagePoint,
        float toleranceImagePx,
        Func<Guid, RectangleF> getBounds,
        IReadOnlyCollection<Guid>? selectedIds = null,
        float handleRadiusImagePx = 5f,
        float rotateOffsetImagePx = 20f)
    {
        if (annotations is null || annotations.Count == 0) return EditorHitResult.Miss;

        if (selectedIds is { Count: > 0 })
        {
            var selected = new HashSet<Guid>(selectedIds);
            float handleTol = Math.Max(toleranceImagePx, handleRadiusImagePx);
            for (int i = annotations.Count - 1; i >= 0; i--)
            {
                Annotation a = annotations[i];
                if (!selected.Contains(a.Id)) continue;
                RectangleF bounds = getBounds(a.Id);
                foreach (var spot in GetHandles(a, bounds, rotateOffsetImagePx))
                {
                    if (Distance(imagePoint, spot.Position) <= handleTol)
                        return new EditorHitResult(a.Id, spot.Handle);
                }
            }
        }

        Guid? bodyId = HitTest(annotations, imagePoint, toleranceImagePx, getBounds);
        return bodyId.HasValue ? new EditorHitResult(bodyId.Value, Handle.Body) : EditorHitResult.Miss;
    }

    public static List<Guid> MarqueeSelect(
        IReadOnlyList<Annotation> annotations,
        RectangleF marqueeRect,
        Func<Guid, RectangleF> getBounds)
    {
        var result = new List<Guid>();
        if (annotations is null) return result;
        RectangleF rect = NormalizeRect(marqueeRect);
        if (rect.Width <= 0 || rect.Height <= 0) return result;

        foreach (var a in annotations)
        {
            RectangleF b = NormalizeRect(getBounds(a.Id));
            // Inflate degenerate zero-size lines slightly so thin horizontal/vertical lines are selectable.
            var probe = b;
            if (probe.Width < 1f) { probe.X -= 0.5f; probe.Width = 1f; }
            if (probe.Height < 1f) { probe.Y -= 0.5f; probe.Height = 1f; }
            if (probe.IntersectsWith(rect)) result.Add(a.Id);
        }
        return result;
    }

    public static List<Guid> ApplyClickSelection(IReadOnlyCollection<Guid> current, Guid clickedId, bool shiftPressed)
    {
        var list = current?.ToList() ?? [];
        if (!shiftPressed) return [clickedId];
        if (list.Contains(clickedId)) list.Remove(clickedId);
        else list.Add(clickedId);
        return list;
    }

    public static List<Guid> ApplyMarqueeSelection(IReadOnlyCollection<Guid> current, IEnumerable<Guid> marqueeIds, bool shiftPressed)
    {
        var result = shiftPressed && current is not null ? current.ToList() : new List<Guid>();
        foreach (Guid id in marqueeIds)
            if (!result.Contains(id)) result.Add(id);
        return result;
    }

    public static bool HitsBody(Annotation a, PointF point, float toleranceImagePx, Func<Guid, RectangleF> getBounds)
    {
        float tol = Math.Max(0f, toleranceImagePx);
        if (a.Kind == AnnotationKind.Line || a.Kind == AnnotationKind.Arrow)
        {
            var p1 = new PointF(a.X, a.Y);
            var p2 = new PointF(a.X + a.Width, a.Y + a.Height);
            return DistancePointToSegment(point, p1, p2) <= tol + Math.Max(1, a.StrokeWidth) / 2f;
        }

        if (a.Kind == AnnotationKind.Freehand && a.Points is { Count: > 0 } pts)
        {
            float reach = tol + Math.Max(1, a.StrokeWidth) / 2f;
            if (pts.Count == 1) return Distance(point, new PointF(pts[0].X, pts[0].Y)) <= reach;
            for (int i = 0; i < pts.Count - 1; i++)
            {
                var s1 = new PointF(pts[i].X, pts[i].Y);
                var s2 = new PointF(pts[i + 1].X, pts[i + 1].Y);
                if (DistancePointToSegment(point, s1, s2) <= reach) return true;
            }
            return false;
        }

        RectangleF r = getBounds is not null ? getBounds(a.Id) : EditorDocument.GetBounds(a);
        if (r.Width <= 0 && r.Height <= 0) return false;
        PointF testPoint = point;
        if (a.RotationAngle != 0 && a.Kind != AnnotationKind.Freehand)
        {
            PointF center = new(r.X + r.Width / 2f, r.Y + r.Height / 2f);
            testPoint = RotatePoint(point, center, -a.RotationAngle);
        }
        var inflated = new RectangleF(r.X - tol, r.Y - tol, r.Width + 2 * tol, r.Height + 2 * tol);
        return inflated.Contains(testPoint);
    }

    public static PointF RotatePoint(PointF p, PointF center, double degrees)
    {
        double rad = degrees * Math.PI / 180.0;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        double dx = p.X - center.X, dy = p.Y - center.Y;
        return new PointF((float)(center.X + dx * cos - dy * sin), (float)(center.Y + dx * sin + dy * cos));
    }

    public static float Distance(PointF a, PointF b) =>
        (float)Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    public static float DistancePointToSegment(PointF p, PointF a, PointF b)
    {
        float dx = b.X - a.X, dy = b.Y - a.Y;
        float lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-6f) return Distance(p, a);
        float t = ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq;
        t = Math.Clamp(t, 0f, 1f);
        var proj = new PointF(a.X + t * dx, a.Y + t * dy);
        return Distance(p, proj);
    }

    public static RectangleF NormalizeRect(RectangleF r) =>
        r.Width >= 0 && r.Height >= 0
            ? r
            : new RectangleF(r.Width < 0 ? r.X + r.Width : r.X, r.Height < 0 ? r.Y + r.Height : r.Y, Math.Abs(r.Width), Math.Abs(r.Height));
}
