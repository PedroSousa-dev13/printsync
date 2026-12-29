using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using PrintSync.Services.Localization;

namespace PrintSync.Services.Editor;

/// <summary>
/// Non-destructive edit session over a captured image: keeps a shared immutable base bitmap,
/// a Z-ordered list of annotations and lightweight undo snapshots that reference the shared
/// base bitmap instead of re-encoding a PNG on every gesture. Undo is capped at
/// <see cref="MaxUndoDepth"/> and old base bitmaps are disposed only once no snapshot
/// (undo, redo, current, clean baseline or open transaction) references them.
/// </summary>
public sealed class EditorDocument : IDisposable
{
    public const int MaxUndoDepth = 50;

    private Bitmap _base;
    private List<Annotation> _annotations = [];
    private readonly Stack<Snapshot> _undo = [];
    private readonly Stack<Snapshot> _redo = [];
    private readonly List<Bitmap> _trackedBases = [];
    private readonly HashSet<Bitmap> _ownedBases = new();
    private readonly Dictionary<string, Bitmap> _images = new(StringComparer.Ordinal);

    private bool _inTransaction;
    private Snapshot? _txBefore;

    private Bitmap? _cleanBaseBitmap;
    private List<Annotation> _cleanAnnotations = [];

    private static readonly object MeasureLock = new();
    private static Bitmap? _measureBmp;
    private static Graphics? _measureG;
    private static readonly Dictionary<TextMeasureKey, SizeF> TextMeasureCache = new();
    private const float MaxMeasureWidth = 10000f;

    private sealed record Snapshot(Bitmap BaseBitmap, List<Annotation> Annotations, string ActionLabel = "");

    private readonly record struct TextMeasureKey(
        string Text, string Family, float Size, bool Bold, bool Italic, float WrapWidth, string HAlign, string VAlign);

    public EditorDocument(byte[] pngBytes)
        : this(Decode(pngBytes), ownBaseBitmap: true)
    {
    }

    /// <summary>
    /// Creates a document over an existing bitmap. When <paramref name="ownBaseBitmap"/> is false the caller
    /// keeps ownership of the initial bitmap (useful for shared-bitmap lifetime tests).
    /// </summary>
    public EditorDocument(Bitmap baseBitmap, bool ownBaseBitmap = true, IReadOnlyList<Annotation>? initialAnnotations = null)
    {
        _base = new Bitmap(Math.Max(1, baseBitmap.Width), Math.Max(1, baseBitmap.Height), PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(_base))
        {
            g.DrawImage(baseBitmap, new Rectangle(0, 0, _base.Width, _base.Height), new Rectangle(0, 0, baseBitmap.Width, baseBitmap.Height), GraphicsUnit.Pixel);
        }
        // _base is always a fresh internal clone, so the document always owns it.
        _ = ownBaseBitmap;
        _trackedBases.Add(_base);
        _ownedBases.Add(_base);

        _cleanBaseBitmap = _base;
        if (initialAnnotations is not null)
            _annotations = initialAnnotations.Select(a => Sanitize(CloneAnnotation(a))).ToList();
        _cleanAnnotations = _annotations.Select(CloneAnnotation).ToList();
    }

    public int Width => _base.Width;
    public int Height => _base.Height;
    public IReadOnlyList<Annotation> Annotations => _annotations;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public bool InTransaction => _inTransaction;
    public int UndoDepth => _undo.Count;
    internal int LiveOwnedBaseCount => _ownedBases.Count;

    public bool IsDirty => !ReferenceEquals(_base, _cleanBaseBitmap)
        || !_annotations.SequenceEqual(_cleanAnnotations, AnnotationComparer.Instance);

    public void MarkClean()
    {
        _cleanBaseBitmap = _base;
        _cleanAnnotations = _annotations.Select(CloneAnnotation).ToList();
        PruneUnreferencedBaseBitmaps();
    }

    public int SuggestedStrokeWidth => Math.Max(2, (int)Math.Round(Math.Min(Width, Height) / 320.0));
    public float SuggestedFontSize => (float)Math.Clamp(Math.Min(Width, Height) / 34.0, 16.0, 64.0);

    // ----- Snapshots, transactions, Undo/Redo -----

    private Snapshot CurrentSnapshot(string actionLabel = "") => new(_base, _annotations.Select(CloneAnnotation).ToList(), actionLabel);

    private static bool SnapshotEquals(Snapshot a, Snapshot b) =>
        ReferenceEquals(a.BaseBitmap, b.BaseBitmap)
        && a.Annotations.SequenceEqual(b.Annotations, AnnotationComparer.Instance);

    private static Snapshot CloneSnapshot(Snapshot s) =>
        new(s.BaseBitmap, s.Annotations.Select(CloneAnnotation).ToList(), s.ActionLabel);

    private static Annotation CloneAnnotation(Annotation a) => AnnotationComparer.Clone(a);

    private void PushUndoSnapshot(Snapshot snapshot)
    {
        _undo.Push(CloneSnapshot(snapshot));
        while (_undo.Count > MaxUndoDepth)
        {
            var items = _undo.ToArray(); // newest first
            var keep = items.Take(MaxUndoDepth).Reverse().ToArray(); // oldest -> newest for re-push
            _undo.Clear();
            foreach (var item in keep) _undo.Push(item);
        }
        PruneUnreferencedBaseBitmaps();
    }

    /// <summary>Records Undo for a non-transactional mutation (or no-ops during an open batch).</summary>
    private void RecordPreMutation([System.Runtime.CompilerServices.CallerMemberName] string label = "")
    {
        if (_inTransaction) return;
        PushUndoSnapshot(CurrentSnapshot(label));
        _redo.Clear();
        PruneUnreferencedBaseBitmaps();
    }

    public void BeginTransaction([System.Runtime.CompilerServices.CallerMemberName] string label = "")
    {
        if (_inTransaction) return;
        _inTransaction = true;
        _txBefore = CurrentSnapshot(label);
    }

    public void CommitTransaction()
    {
        if (!_inTransaction) return;
        _inTransaction = false;
        Snapshot? before = _txBefore;
        _txBefore = null;
        if (before is null) return;

        var after = CurrentSnapshot();
        if (!SnapshotEquals(before, after))
        {
            PushUndoSnapshot(before);
            _redo.Clear();
        }
        PruneUnreferencedBaseBitmaps();
    }

    public void CancelTransaction()
    {
        if (!_inTransaction) return;
        _inTransaction = false;
        Snapshot? before = _txBefore;
        _txBefore = null;
        if (before is not null) RestoreSnapshotValues(before);
        PruneUnreferencedBaseBitmaps();
    }

    public bool Undo()
    {
        if (_inTransaction) CommitTransaction();
        if (_undo.Count == 0) return false;
        Snapshot target = _undo.Pop();
        _redo.Push(CurrentSnapshot(target.ActionLabel));
        while (_redo.Count > MaxUndoDepth)
        {
            var items = _redo.ToArray();
            _redo.Clear();
            foreach (var item in items.Take(MaxUndoDepth).Reverse()) _redo.Push(item);
        }
        RestoreSnapshotValues(target);
        PruneUnreferencedBaseBitmaps();
        return true;
    }

    public bool Redo()
    {
        if (_inTransaction) CommitTransaction();
        if (_redo.Count == 0) return false;
        Snapshot target = _redo.Pop();
        PushUndoSnapshot(CurrentSnapshot(target.ActionLabel));
        RestoreSnapshotValues(target);
        PruneUnreferencedBaseBitmaps();
        return true;
    }

    /// <summary>Labels of undoable steps, newest first (first entry is undone by the next Undo call).</summary>
    public IReadOnlyList<string> GetUndoHistoryLabels()
    {
        if (_inTransaction && _txBefore is not null && !SnapshotEquals(_txBefore, CurrentSnapshot()))
            return [_txBefore.ActionLabel, .. _undo.Select(s => s.ActionLabel)];
        return _undo.Select(s => s.ActionLabel).ToList();
    }

    public int UndoSteps(int count)
    {
        if (count <= 0) return 0;
        int done = 0;
        for (int i = 0; i < count; i++)
        {
            if (!Undo()) break;
            done++;
        }
        return done;
    }

    private void RestoreSnapshotValues(Snapshot snapshot)
    {
        _base = snapshot.BaseBitmap;
        _annotations = snapshot.Annotations.Select(CloneAnnotation).ToList();
    }

    /// <summary>
    /// Disposes tracked base bitmaps that are no longer referenced by the current document, the clean
    /// baseline, an open transaction, or any Undo/Redo snapshot. Never disposes referenced bitmaps.
    /// </summary>
    private void PruneUnreferencedBaseBitmaps()
    {
        var keep = new HashSet<Bitmap> { _base };
        if (_cleanBaseBitmap is not null) keep.Add(_cleanBaseBitmap);
        if (_txBefore is not null) keep.Add(_txBefore.BaseBitmap);
        foreach (var s in _undo) keep.Add(s.BaseBitmap);
        foreach (var s in _redo) keep.Add(s.BaseBitmap);

        for (int i = _trackedBases.Count - 1; i >= 0; i--)
        {
            Bitmap candidate = _trackedBases[i];
            if (keep.Contains(candidate)) continue;
            _trackedBases.RemoveAt(i);
            if (_ownedBases.Remove(candidate)) candidate.Dispose();
        }
    }

    private void AdoptNewBase(Bitmap newBitmap)
    {
        _base = newBitmap;
        _trackedBases.Add(newBitmap);
        _ownedBases.Add(newBitmap);
        PruneUnreferencedBaseBitmaps();
    }

    // ----- Annotation CRUD & transforms -----

    public void AddAnnotation(Annotation annotation)
    {
        if (annotation is null) return;
        RecordPreMutation();
        var copy = Sanitize(CloneAnnotation(annotation));
        if (copy.Id == Guid.Empty) copy = copy with { Id = Guid.NewGuid() };
        _annotations.Add(copy);
        PruneUnreferencedBaseBitmaps();
    }

    /// <summary>Appends cloned copies with fresh IDs (single undo step) and returns the new IDs.</summary>
    public List<Guid> AddAnnotations(IEnumerable<Annotation> source, int offset = 0)
    {
        var list = source?.Where(a => a is not null).ToList() ?? [];
        if (list.Count == 0) return [];
        RecordPreMutation();
        var newIds = new List<Guid>(list.Count);
        foreach (var item in list)
        {
            var clone = Sanitize(CloneAnnotation(item)) with
            {
                Id = Guid.NewGuid(),
                X = item.X + offset,
                Y = item.Y + offset,
                TailPoint = item.TailPoint is { } tp ? new PointFData(tp.X + offset, tp.Y + offset) : null,
                Points = item.Points?.Select(p => new PointFData(p.X + offset, p.Y + offset)).ToArray()
            };
            _annotations.Add(clone);
            newIds.Add(clone.Id);
        }
        PruneUnreferencedBaseBitmaps();
        return newIds;
    }

    /// <summary>Inserts annotations and their embedded images as a single undoable action.</summary>
    public List<Guid> AddAnnotationsWithImages(
        IReadOnlyList<Annotation> annotations,
        IReadOnlyDictionary<string, byte[]> images)
    {
        ArgumentNullException.ThrowIfNull(annotations);
        ArgumentNullException.ThrowIfNull(images);
        if (annotations.Count == 0) return [];
        if (_inTransaction) throw new InvalidOperationException(Localizer.Instance.Get("Editor_Error_TransactionInProgress"));

        var imageKeys = annotations.Where(a => a.Kind == AnnotationKind.Image)
            .Select(a => a.ImageKey ?? throw new InvalidDataException(Localizer.Instance.Get("Editor_Error_AnnotationImageKeyMissing")))
            .Distinct(StringComparer.Ordinal).ToArray();
        var keyMap = new Dictionary<string, string>(StringComparer.Ordinal);
        var stagedImages = new Dictionary<string, Bitmap>(StringComparer.Ordinal);
        var insertedImageKeys = new List<string>();
        bool transactionStarted = false;
        try
        {
            foreach (string key in imageKeys)
            {
                if (!images.TryGetValue(key, out byte[]? png))
                    throw new InvalidDataException(Localizer.Instance.Get("Editor_Error_AnnotationImageMissing"));
                AnnotationTemplateService.ValidatePngImage(png);
                using var stream = new MemoryStream(png, writable: false);
                using var source = new Bitmap(stream);
                var copy = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
                try
                {
                    using Graphics graphics = Graphics.FromImage(copy);
                    graphics.DrawImage(source, new Rectangle(0, 0, copy.Width, copy.Height),
                        new Rectangle(0, 0, source.Width, source.Height), GraphicsUnit.Pixel);
                }
                catch { copy.Dispose(); throw; }
                string newKey = Guid.NewGuid().ToString("N");
                keyMap.Add(key, newKey);
                stagedImages.Add(newKey, copy);
            }

            List<Annotation> remapped = annotations.Select(a => a.Kind == AnnotationKind.Image
                ? a with { ImageKey = keyMap[a.ImageKey!] }
                : a with { ImageKey = null }).ToList();
            BeginTransaction();
            transactionStarted = true;
            foreach ((string key, Bitmap bitmap) in stagedImages)
            {
                _images.Add(key, bitmap);
                insertedImageKeys.Add(key);
            }
            List<Guid> result = AddAnnotations(remapped);
            CommitTransaction();
            return result;
        }
        catch
        {
            if (transactionStarted) CancelTransaction();
            foreach (string key in insertedImageKeys) _images.Remove(key);
            foreach (Bitmap bitmap in stagedImages.Values) bitmap.Dispose();
            throw;
        }
    }

    public bool MoveAnnotations(IReadOnlyCollection<Guid> ids, int dx, int dy)
    {
        if (ids is null || ids.Count == 0 || (dx == 0 && dy == 0)) return false;
        var set = new HashSet<Guid>(ids);
        bool any = _annotations.Any(a => set.Contains(a.Id));
        if (!any) return false;

        RecordPreMutation();
        for (int i = 0; i < _annotations.Count; i++)
        {
            var a = _annotations[i];
            if (!set.Contains(a.Id)) continue;
            _annotations[i] = a with
            {
                X = a.X + dx,
                Y = a.Y + dy,
                Points = a.Points?.Select(p => new PointFData(p.X + dx, p.Y + dy)).ToArray(),
                TailPoint = a.TailPoint is { } tp ? new PointFData(tp.X + dx, tp.Y + dy) : null
            };
        }
        PruneUnreferencedBaseBitmaps();
        return true;
    }

    public bool ResizeAnnotation(Guid id, Rectangle newBounds, bool keepAspect = false)
    {
        if (newBounds.Width < 1 || newBounds.Height < 1) return false;
        int idx = IndexOf(id);
        if (idx < 0) return false;

        var a = _annotations[idx];
        if (a.IsLineLike)
        {
            // Preserve endpoint orientation when resizing a line/arrow by bounds.
            int sx = a.Width < 0 ? -1 : 1, sy = a.Height < 0 ? -1 : 1;
            return ApplyAnnotationChange(idx, a with { X = newBounds.X, Y = newBounds.Y, Width = newBounds.Width * sx, Height = newBounds.Height * sy });
        }

        int w = newBounds.Width, h = newBounds.Height;
        if (keepAspect && a.Width > 0 && a.Height > 0 && !a.IsTextual)
        {
            double ratio = (double)a.Height / a.Width;
            h = Math.Max(1, (int)Math.Round(w * ratio));
        }

        int oldX = a.X, oldY = a.Y;
        double scaleX = a.Width > 0 ? (double)w / a.Width : 1.0;
        double scaleY = a.Height > 0 ? (double)h / a.Height : 1.0;

        IReadOnlyList<PointFData>? newPoints = a.Points?
            .Select(p => new PointFData(
                (float)(newBounds.X + (p.X - oldX) * scaleX),
                (float)(newBounds.Y + (p.Y - oldY) * scaleY)))
            .ToArray();
        PointFData? newTail = a.TailPoint is { } tp
            ? new PointFData((float)(newBounds.X + (tp.X - oldX) * scaleX), (float)(newBounds.Y + (tp.Y - oldY) * scaleY))
            : null;

        return ApplyAnnotationChange(idx, a with
        {
            X = newBounds.X,
            Y = newBounds.Y,
            Width = w,
            Height = h,
            Points = newPoints ?? a.Points,
            TailPoint = newTail,
            WrapWidth = a.WrapWidth > 0 ? (float)Math.Max(8.0, a.WrapWidth * scaleX) : 0
        });
    }

    /// <summary>Moves one endpoint of a Line/Arrow while keeping the opposite endpoint fixed.</summary>
    public bool MoveLineEndpoint(Guid id, bool moveStart, int newX, int newY)
    {
        int idx = IndexOf(id);
        if (idx < 0 || !_annotations[idx].IsLineLike) return false;
        var a = _annotations[idx];
        if (moveStart)
        {
            int endX = a.X + a.Width, endY = a.Y + a.Height;
            if (newX == a.X && newY == a.Y) return false;
            return ApplyAnnotationChange(idx, a with { X = newX, Y = newY, Width = endX - newX, Height = endY - newY });
        }
        else
        {
            int curEndX = a.X + a.Width, curEndY = a.Y + a.Height;
            if (newX == curEndX && newY == curEndY) return false;
            return ApplyAnnotationChange(idx, a with { Width = newX - a.X, Height = newY - a.Y });
        }
    }

    public bool UpdateTailPoint(Guid id, PointF tipImagePoint)
    {
        int idx = IndexOf(id);
        if (idx < 0 || _annotations[idx].Kind != AnnotationKind.SpeechBubble) return false;
        return ApplyAnnotationChange(idx, _annotations[idx] with
        {
            TailPoint = new PointFData((float)tipImagePoint.X, (float)tipImagePoint.Y)
        });
    }

    public bool RotateAnnotations(IReadOnlyCollection<Guid> ids, double deltaDegrees)
    {
        if (ids is null || ids.Count == 0 || !double.IsFinite(deltaDegrees) || Math.Abs(deltaDegrees) < 1e-9) return false;
        var set = new HashSet<Guid>(ids);
        bool any = _annotations.Any(a => set.Contains(a.Id));
        if (!any) return false;

        RecordPreMutation();
        for (int i = 0; i < _annotations.Count; i++)
        {
            var a = _annotations[i];
            if (set.Contains(a.Id)) _annotations[i] = RotateOne(a, deltaDegrees);
        }
        PruneUnreferencedBaseBitmaps();
        return true;
    }

    public bool SetRotation(Guid id, double angleDegrees)
    {
        int idx = IndexOf(id);
        if (idx < 0 || !double.IsFinite(angleDegrees)) return false;
        var a = _annotations[idx];
        double normalized = NormalizeAngle(angleDegrees);

        if (a.IsLineLike)
        {
            double current = Math.Atan2(a.Height, a.Width) * 180.0 / Math.PI;
            return ApplyAnnotationChange(idx, RotateOne(a, normalized - current));
        }
        if (a.Kind == AnnotationKind.Freehand && a.Points is { Count: >= 2 } pts)
        {
            double current = a.RotationAngle;
            var rotated = RotatePoints(pts, new PointF(a.X + a.Width / 2f, a.Y + a.Height / 2f), normalized - current);
            return ApplyAnnotationChange(idx, a.WithPoints(rotated) with { RotationAngle = 0 });
        }
        return ApplyAnnotationChange(idx, a with { RotationAngle = normalized });
    }

    private static Annotation RotateOne(Annotation a, double deltaDegrees)
    {
        double rad = deltaDegrees * Math.PI / 180.0;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        if (a.IsLineLike)
        {
            double x1 = a.X, y1 = a.Y, x2 = a.X + a.Width, y2 = a.Y + a.Height;
            double cx = (x1 + x2) / 2.0, cy = (y1 + y2) / 2.0;
            double nx1 = cx + (x1 - cx) * cos - (y1 - cy) * sin;
            double ny1 = cy + (x1 - cx) * sin + (y1 - cy) * cos;
            double nx2 = cx + (x2 - cx) * cos - (y2 - cy) * sin;
            double ny2 = cy + (x2 - cx) * sin + (y2 - cy) * cos;
            int ix1 = (int)Math.Round(nx1), iy1 = (int)Math.Round(ny1);
            int ix2 = (int)Math.Round(nx2), iy2 = (int)Math.Round(ny2);
            return a with { X = ix1, Y = iy1, Width = ix2 - ix1, Height = iy2 - iy1 };
        }
        if (a.Kind == AnnotationKind.Freehand && a.Points is { Count: >= 2 } pts)
        {
            var center = new PointF(a.X + a.Width / 2f, a.Y + a.Height / 2f);
            return a.WithPoints(RotatePoints(pts, center, deltaDegrees));
        }
        return a with { RotationAngle = NormalizeAngle(a.RotationAngle + deltaDegrees) };
    }

    private static List<PointFData> RotatePoints(IReadOnlyList<PointFData> pts, PointF center, double degrees)
    {
        double rad = degrees * Math.PI / 180.0;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        var result = new List<PointFData>(pts.Count);
        foreach (var p in pts)
        {
            double dx = p.X - center.X, dy = p.Y - center.Y;
            result.Add(new PointFData((float)(center.X + dx * cos - dy * sin), (float)(center.Y + dx * sin + dy * cos)));
        }
        return result;
    }

    public int DeleteAnnotations(IEnumerable<Guid> ids)
    {
        if (ids is null) return 0;
        var set = new HashSet<Guid>(ids);
        if (set.Count == 0) return 0;
        int removed = _annotations.Count(a => set.Contains(a.Id));
        if (removed == 0) return 0;

        RecordPreMutation();
        _annotations.RemoveAll(a => set.Contains(a.Id));
        PruneUnreferencedBaseBitmaps();
        return removed;
    }

    public List<Guid> DuplicateAnnotations(IEnumerable<Guid> ids, int offset = 16)
    {
        if (ids is null) return [];
        var set = new HashSet<Guid>(ids);
        if (set.Count == 0) return [];
        // Preserve Z-order of source items in the document.
        var clones = _annotations.Where(a => set.Contains(a.Id)).ToList();
        return AddAnnotations(clones, offset);
    }

    public bool UpdateAnnotation(Guid id, Func<Annotation, Annotation> edit)
    {
        if (edit is null) return false;
        int idx = IndexOf(id);
        if (idx < 0) return false;

        Annotation updated = edit(CloneAnnotation(_annotations[idx]));
        if (updated is null) return false;
        updated = Sanitize(CloneAnnotation(updated)) with { Id = id };
        return ApplyAnnotationChange(idx, updated);
    }

    private bool ApplyAnnotationChange(int index, Annotation updated)
    {
        if (AnnotationComparer.Instance.Equals(_annotations[index], updated)) return false;
        RecordPreMutation();
        _annotations[index] = updated;
        PruneUnreferencedBaseBitmaps();
        return true;
    }

    private int IndexOf(Guid id) => _annotations.FindIndex(a => a.Id == id);

    // ----- Z-order (order in _annotations = draw order: last is on top) -----

    public bool BringToFront(IEnumerable<Guid> ids) => ReorderSelected(ids, static (list, selected) =>
    {
        var chosen = list.Where(a => selected.Contains(a.Id)).ToList();
        var rest = list.Where(a => !selected.Contains(a.Id)).ToList();
        rest.AddRange(chosen);
        return rest;
    });

    public bool SendToBack(IEnumerable<Guid> ids) => ReorderSelected(ids, static (list, selected) =>
    {
        var chosen = list.Where(a => selected.Contains(a.Id)).ToList();
        var rest = list.Where(a => !selected.Contains(a.Id)).ToList();
        chosen.AddRange(rest);
        return chosen;
    });

    public bool BringForward(IEnumerable<Guid> ids) => ReorderSelected(ids, static (list, selected) =>
    {
        var result = new List<Annotation>(list);
        for (int i = result.Count - 2; i >= 0; i--)
        {
            if (selected.Contains(result[i].Id) && !selected.Contains(result[i + 1].Id))
                (result[i], result[i + 1]) = (result[i + 1], result[i]);
        }
        return result;
    });

    public bool SendBackward(IEnumerable<Guid> ids) => ReorderSelected(ids, static (list, selected) =>
    {
        var result = new List<Annotation>(list);
        for (int i = 1; i < result.Count; i++)
        {
            if (selected.Contains(result[i].Id) && !selected.Contains(result[i - 1].Id))
                (result[i], result[i - 1]) = (result[i - 1], result[i]);
        }
        return result;
    });

    private bool ReorderSelected(IEnumerable<Guid> ids, Func<List<Annotation>, HashSet<Guid>, List<Annotation>> reorder)
    {
        if (ids is null) return false;
        var set = new HashSet<Guid>(ids);
        if (set.Count == 0) return false;
        var next = reorder(_annotations.ToList(), set);
        if (next.SequenceEqual(_annotations)) return false;
        RecordPreMutation();
        _annotations = next;
        PruneUnreferencedBaseBitmaps();
        return true;
    }

    // ----- Base image operations (all undoable, share base bitmap references safely) -----

    public bool Crop(int x, int y, int width, int height)
    {
        x = Math.Clamp(x, 0, Math.Max(0, Width - 1));
        y = Math.Clamp(y, 0, Math.Max(0, Height - 1));
        width = Math.Clamp(width, 1, Width - x);
        height = Math.Clamp(height, 1, Height - y);
        if (x == 0 && y == 0 && width == Width && height == Height) return false;

        RecordPreMutation();

        var cropped = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(cropped))
        {
            g.DrawImage(_base, new Rectangle(0, 0, width, height), new Rectangle(x, y, width, height), GraphicsUnit.Pixel);
        }

        var transformed = new List<Annotation>(_annotations.Count);
        foreach (Annotation annotation in _annotations)
        {
            Annotation? moved = annotation.TransformForCrop(x, y, width, height);
            if (moved is not null) transformed.Add(Sanitize(moved));
        }
        _annotations = transformed;
        AdoptNewBase(cropped);
        return true;
    }

    public bool ResizeBase(int newWidth, int newHeight)
    {
        newWidth = Math.Clamp(newWidth, 1, 16384);
        newHeight = Math.Clamp(newHeight, 1, 16384);
        int oldW = Width, oldH = Height;
        if (newWidth == oldW && newHeight == oldH) return false;

        RecordPreMutation();
        var resized = new Bitmap(newWidth, newHeight, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(resized))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(_base, new Rectangle(0, 0, newWidth, newHeight), new Rectangle(0, 0, oldW, oldH), GraphicsUnit.Pixel);
        }

        double sx = (double)newWidth / oldW, sy = (double)newHeight / oldH;
        _annotations = _annotations.Select(a => Sanitize(a with
        {
            X = (int)Math.Round(a.X * sx),
            Y = (int)Math.Round(a.Y * sy),
            Width = Math.Max(a.IsLineLike ? 0 : 1, (int)Math.Round(a.Width * sx)),
            Height = Math.Max(a.IsLineLike ? 0 : 1, (int)Math.Round(a.Height * sy)),
            FontSize = Math.Clamp(a.FontSize * (float)((sx + sy) / 2), 6f, 200f),
            WrapWidth = a.WrapWidth > 0 ? a.WrapWidth * (float)sx : 0,
            Points = a.Points?.Select(p => new PointFData((float)(p.X * sx), (float)(p.Y * sy))).ToArray(),
            TailPoint = a.TailPoint is { } tp ? new PointFData((float)(tp.X * sx), (float)(tp.Y * sy)) : null
        })).ToList();
        AdoptNewBase(resized);
        return true;
    }

    public bool RotateBase90(bool clockwise)
    {
        RecordPreMutation();
        int oldW = Width, oldH = Height;
        var rotated = new Bitmap(oldH, oldW, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(rotated))
        {
            g.DrawImage(_base, 0, 0);
        }
        rotated.RotateFlip(clockwise ? RotateFlipType.Rotate90FlipNone : RotateFlipType.Rotate270FlipNone);

        _annotations = _annotations.Select(a => TransformRotate90(a, oldW, oldH, clockwise)).ToList();
        AdoptNewBase(rotated);
        return true;
    }

    private static Annotation TransformRotate90(Annotation a, int oldW, int oldH, bool cw)
    {
        int MapX(int x, int y) => cw ? oldH - y : y;
        int MapY(int x, int y) => cw ? x : oldW - x;
        if (a.IsLineLike)
        {
            int x1 = a.X, y1 = a.Y, x2 = a.X + a.Width, y2 = a.Y + a.Height;
            int nx1 = MapX(x1, y1), ny1 = MapY(x1, y1);
            int nx2 = MapX(x2, y2), ny2 = MapY(x2, y2);
            return Sanitize(a with { X = nx1, Y = ny1, Width = nx2 - nx1, Height = ny2 - ny1 });
        }
        int nx = cw ? oldH - (a.Y + a.Height) : a.Y;
        int ny = cw ? a.X : oldW - (a.X + a.Width);
        IReadOnlyList<PointFData>? pts = a.Points?.Select(p =>
        {
            float px = cw ? oldH - p.Y : p.Y;
            float py = cw ? p.X : oldW - p.X;
            return new PointFData(px, py);
        }).ToArray();
        PointFData? tail = a.TailPoint is { } tp
            ? new PointFData(cw ? oldH - tp.Y : tp.Y, cw ? tp.X : oldW - tp.X)
            : null;
        var result = a with { X = nx, Y = ny, Width = a.Height, Height = a.Width, Points = pts, TailPoint = tail };
        return result.Kind == AnnotationKind.Freehand && pts is not null ? result.WithPoints(pts) : Sanitize(result);
    }

    public bool FlipBase(bool horizontal, bool vertical)
    {
        if (!horizontal && !vertical) return false;
        RecordPreMutation();
        int w = Width, h = Height;
        var flipped = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(flipped))
        {
            g.DrawImage(_base, new Rectangle(0, 0, w, h), new Rectangle(0, 0, w, h), GraphicsUnit.Pixel);
        }
        RotateFlipType type = (horizontal, vertical) switch
        {
            (true, true) => RotateFlipType.Rotate180FlipNone,
            (true, false) => RotateFlipType.RotateNoneFlipX,
            _ => RotateFlipType.RotateNoneFlipY
        };
        flipped.RotateFlip(type);

        _annotations = _annotations.Select(a =>
        {
            float Fx(float x) => horizontal ? w - x : x;
            float Fy(float y) => vertical ? h - y : y;
            var copy = a with
            {
                Points = a.Points?.Select(p => new PointFData(Fx(p.X), Fy(p.Y))).ToArray(),
                TailPoint = a.TailPoint is { } tp ? new PointFData(Fx(tp.X), Fy(tp.Y)) : null
            };
            if (copy.IsLineLike)
            {
                float x1 = Fx(a.X), y1 = Fy(a.Y), x2 = Fx(a.X + a.Width), y2 = Fy(a.Y + a.Height);
                int ix1 = (int)Math.Round(x1), iy1 = (int)Math.Round(y1);
                copy = copy with { X = ix1, Y = iy1, Width = (int)Math.Round(x2) - ix1, Height = (int)Math.Round(y2) - iy1 };
            }
            else
            {
                int nx = horizontal ? w - a.X - a.Width : a.X;
                int ny = vertical ? h - a.Y - a.Height : a.Y;
                copy = copy with { X = nx, Y = ny };
                if (copy.Kind == AnnotationKind.Freehand && copy.Points is { } pts) copy = copy.WithPoints(pts);
            }
            return Sanitize(copy);
        }).ToList();

        AdoptNewBase(flipped);
        return true;
    }

    public bool ApplyBaseFilter(string filter)
    {
        if (filter is not ("grayscale" or "invert")) return false;
        RecordPreMutation();
        var transformed = (Bitmap)_base.Clone();
        Rectangle all = new(0, 0, transformed.Width, transformed.Height);
        if (filter == "grayscale") ImageEffects.Grayscale(transformed, all);
        else ImageEffects.Invert(transformed, all);
        AdoptNewBase(transformed);
        return true;
    }

    /// <summary>Applies an undoable base-image transform and shifts all live annotations with the image.</summary>
    public bool TransformBase(Func<Bitmap, Bitmap> transform, int offsetX = 0, int offsetY = 0)
    {
        ArgumentNullException.ThrowIfNull(transform);
        using var source = (Bitmap)_base.Clone();
        Bitmap transformed = transform(source) ?? throw new InvalidOperationException(Localizer.Instance.Get("Editor_Error_TransformReturnedNull"));
        if (ReferenceEquals(transformed, source))
            throw new InvalidOperationException(Localizer.Instance.Get("Editor_Error_TransformReturnedSource"));

        try
        {
            if (transformed.Width is < 1 or > 20_000 || transformed.Height is < 1 or > 20_000
                || (long)transformed.Width * transformed.Height > 100_000_000)
                throw new InvalidOperationException(Localizer.Instance.Get("Editor_Error_TransformTooLarge"));

            RecordPreMutation();
            if (offsetX != 0 || offsetY != 0)
            {
                _annotations = _annotations.Select(annotation => Sanitize(annotation with
                {
                    X = annotation.X + offsetX,
                    Y = annotation.Y + offsetY,
                    Points = annotation.Points?.Select(point => new PointFData(point.X + offsetX, point.Y + offsetY)).ToArray(),
                    TailPoint = annotation.TailPoint is { } tail
                        ? new PointFData(tail.X + offsetX, tail.Y + offsetY)
                        : null
                })).ToList();
            }
            AdoptNewBase(transformed);
            return true;
        }
        catch
        {
            transformed.Dispose();
            throw;
        }
    }

    // ----- Embedded images (Kind == Image) -----

    public string AddImageBitmap(Bitmap source)
    {
        string key = Guid.NewGuid().ToString("N");
        var copy = new Bitmap(Math.Max(1, source.Width), Math.Max(1, source.Height), PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(copy))
            g.DrawImage(source, new Rectangle(0, 0, copy.Width, copy.Height), new Rectangle(0, 0, source.Width, source.Height), GraphicsUnit.Pixel);
        _images[key] = copy;
        return key;
    }

    public Guid AddImageAnnotation(Bitmap source, Rectangle targetRect)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        int w = Math.Max(1, targetRect.Width), h = Math.Max(1, targetRect.Height);
        string key = AddImageBitmap(source);
        var ann = new Annotation { Kind = AnnotationKind.Image, ImageKey = key, X = targetRect.X, Y = targetRect.Y, Width = w, Height = h };
        AddAnnotation(ann);
        return ann.Id;
    }

    public Bitmap? GetImageBitmap(string? key) =>
        key is not null && _images.TryGetValue(key, out Bitmap? bmp) ? bmp : null;

    /// <summary>Returns a detached snapshot of the editable base, annotations and embedded images.</summary>
    public EditorProjectData ExportProjectData()
    {
        using var baseStream = new MemoryStream();
        _base.Save(baseStream, ImageFormat.Png);
        var images = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var usedImageKeys = _annotations
            .Where(annotation => annotation.Kind == AnnotationKind.Image && annotation.ImageKey is not null)
            .Select(annotation => annotation.ImageKey!)
            .ToHashSet(StringComparer.Ordinal);
        foreach ((string key, Bitmap bitmap) in _images)
        {
            if (!usedImageKeys.Contains(key)) continue;
            using var imageStream = new MemoryStream();
            bitmap.Save(imageStream, ImageFormat.Png);
            images.Add(key, imageStream.ToArray());
        }
        return new EditorProjectData(baseStream.ToArray(), _annotations.Select(CloneAnnotation).ToArray(), images);
    }

    /// <summary>Creates a document from a validated project snapshot.</summary>
    public static EditorDocument FromProject(EditorProjectData project)
    {
        ArgumentNullException.ThrowIfNull(project);
        using var stream = new MemoryStream(project.BasePng, writable: false);
        using var baseBitmap = new Bitmap(stream);
        var document = new EditorDocument(baseBitmap, initialAnnotations: project.Annotations);
        try
        {
            foreach ((string key, byte[] png) in project.Images)
            {
                using var imageStream = new MemoryStream(png, writable: false);
                using var image = new Bitmap(imageStream);
                var copy = new Bitmap(Math.Max(1, image.Width), Math.Max(1, image.Height), PixelFormat.Format32bppArgb);
                using (var graphics = Graphics.FromImage(copy))
                    graphics.DrawImage(image, new Rectangle(0, 0, copy.Width, copy.Height), new Rectangle(0, 0, image.Width, image.Height), GraphicsUnit.Pixel);
                document._images.Add(key, copy);
            }
            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    // ----- Rendering -----

    public Bitmap Render()
    {
        var result = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(result))
        {
            g.DrawImage(_base, new Rectangle(0, 0, Width, Height), new Rectangle(0, 0, Width, Height), GraphicsUnit.Pixel);
        }

        foreach (Annotation annotation in _annotations)
        {
            if (annotation.Kind == AnnotationKind.Highlight)
            {
                var region = ClampRectToImage(new Rectangle(annotation.X, annotation.Y, Math.Max(1, annotation.Width), Math.Max(1, annotation.Height)));
                string mode = EditorToolStyle.NormalizeHighlightMode(annotation.HighlightMode);
                if (mode == "Grayscale")
                {
                    ImageEffects.Grayscale(result, region);
                    continue;
                }
                if (mode == "Spotlight")
                {
                    Rectangle[] preserve = _annotations
                        .Where(a => a.Kind == AnnotationKind.Highlight && EditorToolStyle.NormalizeHighlightMode(a.HighlightMode) == "Spotlight")
                        .Select(a => ClampRectToImage(new Rectangle(a.X, a.Y, Math.Max(1, a.Width), Math.Max(1, a.Height))))
                        .ToArray();
                    ImageEffects.Spotlight(result, preserve);
                    continue;
                }
                if (mode == "Text")
                {
                    Color baseColor = ColorParser.Parse(annotation.FillColor, Color.Transparent);
                    if (baseColor.A == 0) baseColor = ColorParser.Parse(annotation.Color);
                    int alpha = baseColor.A < 255 ? baseColor.A : 110;
                    ImageEffects.HighlightText(result, region, Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B));
                    continue;
                }
            }

            // Pixel effects use LockBits: never run them while a Graphics on `result` is alive.
            if (annotation.Kind == AnnotationKind.Pixelate)
            {
                var region = ClampRectToImage(new Rectangle(annotation.X, annotation.Y, Math.Max(1, annotation.Width), Math.Max(1, annotation.Height)));
                int block = Math.Clamp(annotation.PixelSize ?? Math.Clamp(Math.Min(region.Width, region.Height) / 8, 8, 28), 2, 200);
                ImageEffects.Pixelate(result, region, block);
                continue;
            }
            if (annotation.Kind == AnnotationKind.Blur)
            {
                var region = ClampRectToImage(new Rectangle(annotation.X, annotation.Y, Math.Max(1, annotation.Width), Math.Max(1, annotation.Height)));
                int radius = Math.Clamp(annotation.BlurRadius ?? Math.Clamp(Math.Min(region.Width, region.Height) / 10, 4, 24), 1, 120);
                ImageEffects.Blur(result, region, radius);
                continue;
            }

            using Graphics g = Graphics.FromImage(result);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            Draw(g, annotation);
        }

        return result;
    }

    private Rectangle ClampRectToImage(Rectangle r)
    {
        int x = Math.Clamp(r.X, 0, Math.Max(0, Width - 1));
        int y = Math.Clamp(r.Y, 0, Math.Max(0, Height - 1));
        int right = Math.Clamp(r.Right, x + 1, Width);
        int bottom = Math.Clamp(r.Bottom, y + 1, Height);
        return new Rectangle(x, y, right - x, bottom - y);
    }

    private void Draw(Graphics g, Annotation a)
    {
        Color color = ColorParser.Parse(a.Color);
        Color fillColor = ColorParser.Parse(a.FillColor, Color.Transparent);
        int stroke = Math.Max(1, a.StrokeWidth);

        bool applyRotation = a.RotationAngle != 0 && !a.IsLineLike && a.Kind != AnnotationKind.Freehand;
        GraphicsState state = g.Save();
        try
        {
            if (applyRotation)
            {
                PointF center = GetVisualCenter(a, g);
                g.TranslateTransform(center.X, center.Y);
                g.RotateTransform((float)a.RotationAngle);
                g.TranslateTransform(-center.X, -center.Y);
            }

            switch (a.Kind)
            {
                case AnnotationKind.Blackout:
                    using (var brush = new SolidBrush(Color.Black))
                        g.FillRectangle(brush, a.X, a.Y, Math.Max(1, a.Width), Math.Max(1, a.Height));
                    break;

                case AnnotationKind.Highlight:
                {
                    Color baseCol = fillColor.A > 0 ? fillColor : color;
                    int alpha = baseCol.A < 255 ? baseCol.A : 110;
                    using var brush = new SolidBrush(Color.FromArgb(alpha, baseCol.R, baseCol.G, baseCol.B));
                    g.FillRectangle(brush, a.X, a.Y, Math.Max(1, a.Width), Math.Max(1, a.Height));
                    break;
                }

                case AnnotationKind.Rectangle:
                {
                    var r = new Rectangle(a.X, a.Y, Math.Max(1, a.Width), Math.Max(1, a.Height));
                    if (a.Shadow) DrawBoxShadow(g, r, stroke, fillColor.A > 0, radius: 0);
                    if (fillColor.A > 0)
                        using (var fb = new SolidBrush(fillColor)) g.FillRectangle(fb, r);
                    using (var pen = MakePen(color, stroke)) g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
                    break;
                }

                case AnnotationKind.Ellipse:
                {
                    var r = new Rectangle(a.X, a.Y, Math.Max(1, a.Width), Math.Max(1, a.Height));
                    if (a.Shadow) DrawEllipseShadow(g, r, stroke, fillColor.A > 0);
                    if (fillColor.A > 0)
                        using (var fb = new SolidBrush(fillColor)) g.FillEllipse(fb, r);
                    using (var pen = MakePen(color, stroke)) g.DrawEllipse(pen, r.X, r.Y, r.Width, r.Height);
                    break;
                }

                case AnnotationKind.Line:
                case AnnotationKind.Arrow:
                    DrawLineOrArrow(g, a, color, stroke);
                    break;

                case AnnotationKind.Text:
                    DrawText(g, a, color, applyShadow: a.Shadow);
                    break;

                case AnnotationKind.Freehand:
                    DrawFreehand(g, a, color, stroke);
                    break;

                case AnnotationKind.SpeechBubble:
                    DrawSpeechBubble(g, a, color, fillColor, stroke);
                    break;

                case AnnotationKind.StepLabel:
                    DrawStepLabel(g, a, color, fillColor);
                    break;

                case AnnotationKind.Image:
                {
                    Bitmap? img = GetImageBitmap(a.ImageKey);
                    var r = new Rectangle(a.X, a.Y, Math.Max(1, a.Width), Math.Max(1, a.Height));
                    if (a.Shadow) DrawBoxShadow(g, r, stroke, true, radius: 4);
                    if (img is not null) g.DrawImage(img, r);
                    break;
                }

                case AnnotationKind.Magnify:
                    DrawMagnify(g, a, color, stroke);
                    break;
            }
        }
        finally
        {
            g.Restore(state);
        }
    }

    private static void DrawBoxShadow(Graphics g, Rectangle r, int stroke, bool filled, int radius)
    {
        int off = Math.Max(2, stroke);
        using var sb = new SolidBrush(Color.FromArgb(110, 0, 0, 0));
        using var sp = MakePen(Color.FromArgb(110, 0, 0, 0), stroke);
        var shifted = new Rectangle(r.X + off, r.Y + off, r.Width, r.Height);
        if (filled || radius > 0) g.FillRectangle(sb, shifted);
        else g.DrawRectangle(sp, shifted);
    }

    private static void DrawEllipseShadow(Graphics g, Rectangle r, int stroke, bool filled)
    {
        int off = Math.Max(2, stroke);
        using var sb = new SolidBrush(Color.FromArgb(110, 0, 0, 0));
        using var sp = MakePen(Color.FromArgb(110, 0, 0, 0), stroke);
        var shifted = new Rectangle(r.X + off, r.Y + off, r.Width, r.Height);
        if (filled) g.FillEllipse(sb, shifted);
        else g.DrawEllipse(sp, shifted);
    }

    private static void DrawLineOrArrow(Graphics g, Annotation a, Color color, int stroke)
    {
        PointF start = new(a.X, a.Y);
        PointF end = new(a.X + a.Width, a.Y + a.Height);
        string headStyle = ResolveArrowHeadStyle(a);
        bool startHead = headStyle is "Start" or "Both";
        bool endHead = headStyle is "End" or "Both";
        double length = Math.Sqrt((end.X - start.X) * (end.X - start.X) + (end.Y - start.Y) * (end.Y - start.Y));
        float headLen = (float)Math.Min(Math.Max(stroke * 4.5, 14), Math.Max(0.0, length));

        if (a.Shadow)
        {
            int off = Math.Max(2, stroke);
            using var sp = MakePen(Color.FromArgb(110, 0, 0, 0), stroke);
            g.DrawLine(sp, start.X + off, start.Y + off, end.X + off, end.Y + off);
            if (startHead) DrawArrowHead(g, new PointF(start.X + off, start.Y + off), new PointF(end.X + off, end.Y + off), headLen, Color.FromArgb(110, 0, 0, 0));
            if (endHead) DrawArrowHead(g, new PointF(end.X + off, end.Y + off), new PointF(start.X + off, start.Y + off), headLen, Color.FromArgb(110, 0, 0, 0));
        }

        using (var pen = MakePen(color, stroke))
            g.DrawLine(pen, start.X, start.Y, end.X, end.Y);

        if (startHead) DrawArrowHead(g, start, end, headLen, color);
        if (endHead) DrawArrowHead(g, end, start, headLen, color);
    }

    public static string ResolveArrowHeadStyle(Annotation a)
    {
        string s = a.ArrowHeadStyle?.Trim() ?? "Auto";
        if (s.Equals("Auto", StringComparison.OrdinalIgnoreCase))
            return a.Kind == AnnotationKind.Arrow ? "End" : "None";
        if (s.Equals("None", StringComparison.OrdinalIgnoreCase)) return "None";
        if (s.Equals("Start", StringComparison.OrdinalIgnoreCase)) return "Start";
        if (s.Equals("End", StringComparison.OrdinalIgnoreCase)) return "End";
        if (s.Equals("Both", StringComparison.OrdinalIgnoreCase)) return "Both";
        return a.Kind == AnnotationKind.Arrow ? "End" : "None";
    }

    /// <summary>Draws an arrowhead at <paramref name="tip"/> pointing away from <paramref name="tailDirection"/>.</summary>
    public static void DrawArrowHead(Graphics g, PointF tip, PointF tailDirection, float size, Color color)
    {
        double dx = tip.X - tailDirection.X, dy = tip.Y - tailDirection.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 0.5 || size <= 0) return;

        double headLength = Math.Min(size, length);
        double angle = Math.Atan2(dy, dx);
        const double spread = Math.PI / 7.0;

        var left = new PointF(
            (float)(tip.X - headLength * Math.Cos(angle - spread)),
            (float)(tip.Y - headLength * Math.Sin(angle - spread)));
        var right = new PointF(
            (float)(tip.X - headLength * Math.Cos(angle + spread)),
            (float)(tip.Y - headLength * Math.Sin(angle + spread)));

        using var brush = new SolidBrush(color);
        g.FillPolygon(brush, [tip, left, right]);
    }

    private static Font CreateFont(Annotation a, float? overrideSize = null, bool forceBold = false)
    {
        FontStyle style = FontStyle.Regular;
        if (a.FontBold || forceBold) style |= FontStyle.Bold;
        if (a.FontItalic) style |= FontStyle.Italic;
        float size = Math.Max(6f, overrideSize ?? a.FontSize);
        try
        {
            string family = string.IsNullOrWhiteSpace(a.FontFamily) ? "Segoe UI" : a.FontFamily;
            return new Font(family, size, style, GraphicsUnit.Pixel);
        }
        catch (ArgumentException)
        {
            return new Font(FontFamily.GenericSansSerif, size, style, GraphicsUnit.Pixel);
        }
    }

    private static StringAlignment ParseAlignment(string? value) => value switch
    {
        "Center" => StringAlignment.Center,
        "Far" => StringAlignment.Far,
        _ => StringAlignment.Near
    };

    private static StringFormat BuildStringFormat(Annotation a) => new()
    {
        Alignment = ParseAlignment(a.TextHAlign),
        LineAlignment = ParseAlignment(a.TextVAlign)
    };

    private static SizeF MeasureTextSize(Annotation a, Graphics? graphics, out float layoutWidth)
    {
        string text = string.IsNullOrEmpty(a.Text) ? " " : a.Text;
        var key = new TextMeasureKey(text, a.FontFamily, a.FontSize, a.FontBold, a.FontItalic, a.WrapWidth, a.TextHAlign, a.TextVAlign);
        lock (MeasureLock)
        {
            if (TextMeasureCache.TryGetValue(key, out SizeF cached))
            {
                layoutWidth = a.WrapWidth > 0 ? a.WrapWidth : Math.Min(MaxMeasureWidth, cached.Width + 2f);
                return cached;
            }

            using Font font = CreateFont(a);
            using var format = BuildStringFormat(a);
            SizeF natural;
            if (graphics is not null)
            {
                natural = graphics.MeasureString(text, font, (int)MaxMeasureWidth, format);
            }
            else
            {
                _measureBmp ??= new Bitmap(1, 1, PixelFormat.Format32bppArgb);
                _measureG ??= Graphics.FromImage(_measureBmp);
                natural = _measureG.MeasureString(text, font, (int)MaxMeasureWidth, format);
            }

            layoutWidth = a.WrapWidth > 0 ? a.WrapWidth : Math.Min(MaxMeasureWidth, natural.Width + 2f);
            SizeF finalSize;
            if (a.WrapWidth > 0)
            {
                int wrapInt = Math.Max(1, (int)Math.Ceiling(a.WrapWidth));
                if (graphics is not null) finalSize = graphics.MeasureString(text, font, wrapInt, format);
                else finalSize = _measureG!.MeasureString(text, font, wrapInt, format);
            }
            else
            {
                finalSize = natural;
            }

            if (TextMeasureCache.Count > 512) TextMeasureCache.Clear();
            TextMeasureCache[key] = finalSize;
            return finalSize;
        }
    }

    private static void DrawText(Graphics g, Annotation a, Color color, bool applyShadow)
    {
        if (string.IsNullOrEmpty(a.Text)) return;
        using Font font = CreateFont(a);
        using var format = BuildStringFormat(a);
        SizeF size = MeasureTextSize(a, g, out float layoutW);
        float boxH = Math.Max(size.Height, a.FontSize * 1.2f);
        var box = new RectangleF(a.X, a.Y, layoutW, boxH);

        if (a.ShowTextBackground)
        {
            float pad = Math.Max(3f, a.FontSize * 0.18f);
            using var bg = new SolidBrush(ColorParser.Parse(a.TextBackgroundColor, Color.FromArgb(150, 0, 0, 0)));
            g.FillRectangle(bg, box.X - pad, box.Y - pad, box.Width + pad * 2, box.Height + pad * 2);
        }
        if (applyShadow)
        {
            float off = Math.Max(2f, Math.Min(8f, a.StrokeWidth));
            using var sb = new SolidBrush(Color.FromArgb(110, 0, 0, 0));
            var shadowBox = new RectangleF(box.X + off, box.Y + off, box.Width, box.Height);
            g.DrawString(a.Text, font, sb, shadowBox, format);
        }
        using var brush = new SolidBrush(color);
        g.DrawString(a.Text, font, brush, box, format);
    }

    private static void DrawFreehand(Graphics g, Annotation a, Color color, int stroke)
    {
        var pts = a.Points?.Select(p => new PointF(p.X, p.Y)).ToList();
        using var pen = MakePen(color, stroke);
        if (pts is null || pts.Count == 0)
        {
            g.DrawLine(pen, a.X, a.Y, a.X + a.Width, a.Y + a.Height);
            return;
        }
        if (pts.Count == 1)
        {
            g.FillEllipse(new SolidBrush(color), pts[0].X - stroke / 2f, pts[0].Y - stroke / 2f, stroke, stroke);
            return;
        }
        if (a.Shadow)
        {
            int off = Math.Max(2, stroke);
            using var sp = MakePen(Color.FromArgb(110, 0, 0, 0), stroke);
            using var shadowPath = BuildFreehandPath(pts.Select(p => new PointF(p.X + off, p.Y + off)).ToList());
            if (shadowPath is not null) g.DrawPath(sp, shadowPath); else g.DrawLines(sp, pts.Select(p => new PointF(p.X + off, p.Y + off)).ToArray());
        }
        using var path = BuildFreehandPath(pts);
        if (path is not null) g.DrawPath(pen, path);
        else g.DrawLines(pen, pts.ToArray());
    }

    private static GraphicsPath? BuildFreehandPath(List<PointF> pts)
    {
        if (pts.Count < 3) return null;
        var path = new GraphicsPath();
        path.AddCurve(pts.ToArray(), 0.5f);
        return path;
    }

    public static PointF ComputeDefaultTailPoint(float x, float y, float w, float h) =>
        new(x + w * 0.3f, y + h + Math.Max(14f, h * 0.25f));

    /// <summary>
    /// Builds a single continuous outer outline of a rounded speech bubble + triangular tail,
    /// so filling and stroking produce no visible seam where the tail joins the body.
    /// </summary>
    public static GraphicsPath BuildSpeechBubblePath(float x, float y, float w, float h, float radius, PointF tipPoint)
    {
        w = Math.Max(8f, w);
        h = Math.Max(8f, h);
        radius = Math.Max(0f, Math.Min(radius, Math.Min(w, h) / 2f));
        float d = radius * 2f;

        float tailW = Math.Min(Math.Max(16f, w * 0.22f), w * 0.4f);
        float minCenter = x + radius + 4f + tailW / 2f;
        float maxCenter = x + w - radius - 4f - tailW / 2f;
        float centerX = maxCenter >= minCenter ? Math.Clamp(x + w * 0.3f, minCenter, maxCenter) : x + w / 2f;
        float bx1 = centerX - tailW / 2f, bx2 = centerX + tailW / 2f;

        var path = new GraphicsPath();
        if (radius > 0.1f)
        {
            path.AddArc(x, y, d, d, 180, 90);
            path.AddLine(x + radius, y, x + w - radius, y);
            path.AddArc(x + w - d, y, d, d, 270, 90);
            path.AddLine(x + w, y + radius, x + w, y + h - radius);
            path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            path.AddLine(x + w - radius, y + h, bx2, y + h);
            path.AddLine(bx2, y + h, tipPoint.X, tipPoint.Y);
            path.AddLine(tipPoint.X, tipPoint.Y, bx1, y + h);
            path.AddLine(bx1, y + h, x + radius, y + h);
            path.AddArc(x, y + h - d, d, d, 90, 90);
            path.AddLine(x, y + h - radius, x, y + radius);
        }
        else
        {
            path.AddLine(x, y, x + w, y);
            path.AddLine(x + w, y, x + w, y + h);
            path.AddLine(x + w, y + h, bx2, y + h);
            path.AddLine(bx2, y + h, tipPoint.X, tipPoint.Y);
            path.AddLine(tipPoint.X, tipPoint.Y, bx1, y + h);
            path.AddLine(bx1, y + h, x, y + h);
        }
        path.CloseFigure();
        return path;
    }

    private void DrawSpeechBubble(Graphics g, Annotation a, Color color, Color fillColor, int stroke)
    {
        float x = a.X, y = a.Y, w = Math.Max(8, a.Width), h = Math.Max(8, a.Height);
        PointF tip = a.TailPoint is { } tp ? new PointF(tp.X, tp.Y) : ComputeDefaultTailPoint(x, y, w, h);
        using GraphicsPath path = BuildSpeechBubblePath(x, y, w, h, 12f, tip);
        Color bodyFill = fillColor.A > 0 ? fillColor : Color.FromArgb(255, 255, 255, 255);

        if (a.Shadow)
        {
            int off = Math.Max(2, stroke);
            GraphicsState st = g.Save();
            try
            {
                g.TranslateTransform(off, off);
                using var sb = new SolidBrush(Color.FromArgb(110, 0, 0, 0));
                g.FillPath(sb, path);
            }
            finally { g.Restore(st); }
        }

        using (var fb = new SolidBrush(bodyFill)) g.FillPath(fb, path);
        using (var pen = MakePen(color, stroke)) g.DrawPath(pen, path);

        if (!string.IsNullOrEmpty(a.Text))
        {
            float pad = Math.Max(6f, stroke + 4f);
            // Wrap inside body box (not into the tail).
            using Font font = CreateFont(a);
            using var format = BuildStringFormat(a);
            var bodyBox = new RectangleF(x + pad, y + pad * 0.6f, Math.Max(10f, w - pad * 2f), Math.Max(10f, h - pad * 1.2f));
            if (a.Shadow)
            {
                using var sb = new SolidBrush(Color.FromArgb(110, 0, 0, 0));
                var sbBox = bodyBox; sbBox.Offset(2f, 2f);
                g.DrawString(a.Text, font, sb, sbBox, format);
            }
            using var tb = new SolidBrush(color);
            g.DrawString(a.Text, font, tb, bodyBox, format);
        }
    }

    private static void DrawStepLabel(Graphics g, Annotation a, Color color, Color fillColor)
    {
        float d = Math.Max(Math.Max(a.Width, a.Height), a.FontSize * 1.8f);
        d = Math.Max(16f, d);
        var rect = new RectangleF(a.X, a.Y, d, d);
        Color bg = fillColor.A > 0 ? fillColor : color;

        if (a.Shadow)
        {
            using var sb = new SolidBrush(Color.FromArgb(110, 0, 0, 0));
            g.FillEllipse(sb, rect.X + 3f, rect.Y + 3f, rect.Width, rect.Height);
        }
        using (var fb = new SolidBrush(bg)) g.FillEllipse(fb, rect);
        using (var pen = MakePen(color, Math.Max(1, Math.Min(3, a.StrokeWidth)))) g.DrawEllipse(pen, rect.X, rect.Y, rect.Width, rect.Height);

        int num = a.StepNumber > 0 ? a.StepNumber : 1;
        string label = num.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using Font font = CreateFont(a, a.FontSize, forceBold: true);
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var tb = new SolidBrush(ColorParser.ContrastTextColor(bg));
        g.DrawString(label, font, tb, rect, fmt);
    }

    private void DrawMagnify(Graphics g, Annotation a, Color color, int stroke)
    {
        float factor = (float)Math.Clamp(a.MagnificationFactor, 1.25, 5.0);
        int w = Math.Max(2, a.Width), h = Math.Max(2, a.Height);
        float srcW = Math.Max(2f, w / factor), srcH = Math.Max(2f, h / factor);
        // Source region sampled around the visual center of the lens target.
        float cx = a.X + w / 2f, cy = a.Y + h / 2f;
        RectangleF srcRect = new(cx - srcW / 2f, cy - srcH / 2f, srcW, srcH);
        srcRect.Intersect(new RectangleF(0, 0, Width, Height));
        if (srcRect.Width < 1 || srcRect.Height < 1) return;

        var dest = new RectangleF(a.X, a.Y, w, h);
        g.DrawImage(_base, dest, srcRect, GraphicsUnit.Pixel);
        using var pen = MakePen(color, Math.Max(2, stroke));
        g.DrawRectangle(pen, dest.X, dest.Y, dest.Width, dest.Height);
    }

    private static Pen MakePen(Color color, int stroke) => new(color, stroke)
    {
        LineJoin = LineJoin.Round,
        StartCap = LineCap.Round,
        EndCap = LineCap.Round
    };

    // ----- Geometry & hit-test bounds -----

    public static float StepDiameter(Annotation a) => Math.Max(16f, Math.Max(Math.Max(a.Width, a.Height), a.FontSize * 1.8f));

    /// <summary>
    /// Unrotated bounds in image pixels used for selection boxes, handles and hit-testing.
    /// For Text, measured dimensions (cached per text/font) are returned; pass a Graphics to
    /// measure with a specific device's DPI if needed (cached reference graphics used otherwise).
    /// </summary>
    public static RectangleF GetBounds(Annotation a, Graphics? measure = null)
    {
        switch (a.Kind)
        {
            case AnnotationKind.Line:
            case AnnotationKind.Arrow:
            {
                float x1 = a.X, y1 = a.Y, x2 = a.X + a.Width, y2 = a.Y + a.Height;
                return new RectangleF(Math.Min(x1, x2), Math.Min(y1, y2), Math.Abs(x2 - x1), Math.Abs(y2 - y1));
            }
            case AnnotationKind.Freehand when a.Points is { Count: > 0 } pts:
            {
                float minX = pts.Min(p => p.X), maxX = pts.Max(p => p.X);
                float minY = pts.Min(p => p.Y), maxY = pts.Max(p => p.Y);
                return new RectangleF(minX, minY, maxX - minX, maxY - minY);
            }
            case AnnotationKind.Text:
            {
                SizeF size = MeasureTextSize(a, measure, out float layoutW);
                return new RectangleF(a.X, a.Y, a.WrapWidth > 0 ? Math.Max(layoutW, 1f) : Math.Max(size.Width, 1f), Math.Max(size.Height, 1f));
            }
            case AnnotationKind.StepLabel:
            {
                float d = StepDiameter(a);
                return new RectangleF(a.X, a.Y, d, d);
            }
            default:
                return new RectangleF(a.X, a.Y, Math.Max(1, a.Width), Math.Max(1, a.Height));
        }
    }

    public static PointF GetVisualCenter(Annotation a, Graphics? measure = null)
    {
        RectangleF b = GetBounds(a, measure);
        if (a.IsLineLike) return new PointF(a.X + a.Width / 2f, a.Y + a.Height / 2f);
        return new PointF(b.X + b.Width / 2f, b.Y + b.Height / 2f);
    }

    public RectangleF GetBounds(Guid id)
    {
        var a = _annotations.FirstOrDefault(x => x.Id == id);
        return a is null ? RectangleF.Empty : GetBounds(a);
    }

    private static double NormalizeAngle(double angle)
    {
        if (!double.IsFinite(angle)) return 0;
        double n = angle % 360.0;
        if (n < 0) n += 360.0;
        return Math.Abs(n - 360.0) < 1e-9 || Math.Abs(n) < 1e-9 ? 0 : n;
    }

    public static Annotation Sanitize(Annotation a)
    {
        string color = string.IsNullOrWhiteSpace(a.Color) ? ColorParser.ToHex(ColorParser.DefaultColor) : a.Color;
        string fill = string.IsNullOrWhiteSpace(a.FillColor) ? "#00000000" : a.FillColor;
        string family = string.IsNullOrWhiteSpace(a.FontFamily) ? "Segoe UI" : a.FontFamily;
        string hAlign = a.TextHAlign is "Near" or "Center" or "Far" ? a.TextHAlign : "Near";
        string vAlign = a.TextVAlign is "Near" or "Center" or "Far" ? a.TextVAlign : "Near";
        string arrowStyle = a.ArrowHeadStyle switch
        {
            "Auto" or "auto" => "Auto",
            "None" or "none" => "None",
            "Start" or "start" => "Start",
            "End" or "end" => "End",
            "Both" or "both" => "Both",
            _ => "Auto"
        };

        return a with
        {
            Id = a.Id == Guid.Empty ? Guid.NewGuid() : a.Id,
            Color = color,
            FillColor = fill,
            FontFamily = family,
            Text = a.Text ?? "",
            FontSize = float.IsFinite(a.FontSize) ? Math.Clamp(a.FontSize, 6f, 200f) : 28f,
            StrokeWidth = Math.Clamp(a.StrokeWidth, 1, 200),
            TextHAlign = hAlign,
            TextVAlign = vAlign,
            ArrowHeadStyle = arrowStyle,
            RotationAngle = NormalizeAngle(a.RotationAngle),
            TextBackgroundColor = string.IsNullOrWhiteSpace(a.TextBackgroundColor) ? "#96000000" : a.TextBackgroundColor,
            HighlightMode = EditorToolStyle.NormalizeHighlightMode(a.HighlightMode),
            MagnificationFactor = double.IsFinite(a.MagnificationFactor) ? Math.Clamp(a.MagnificationFactor, 1.25, 5.0) : 2.0,
            WrapWidth = float.IsFinite(a.WrapWidth) && a.WrapWidth > 0 ? a.WrapWidth : 0,
            Points = a.Points?.ToArray()
        };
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

    public void Dispose()
    {
        _inTransaction = false;
        _txBefore = null;
        _undo.Clear();
        _redo.Clear();
        foreach (Bitmap bmp in _ownedBases.ToArray())
        {
            try { bmp.Dispose(); } catch { }
        }
        _ownedBases.Clear();
        _trackedBases.Clear();
        _cleanBaseBitmap = null;
        foreach (Bitmap bmp in _images.Values)
        {
            try { bmp.Dispose(); } catch { }
        }
        _images.Clear();
    }
}
