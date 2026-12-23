using System.Drawing;

namespace PrintSync.Services.Capture;

public enum SelectionState { Idle, Dragging, Adjusting }

public enum SelectionHandle
{
    None,
    Move,
    TopLeft,
    Top,
    TopRight,
    Right,
    BottomRight,
    Bottom,
    BottomLeft,
    Left
}

public enum AspectRatioPreset { Free, Square11, Widescreen169, Standard43 }

/// <summary>
/// Pure selection state machine for the region capture overlay, working in screenshot pixel
/// coordinates (origin 0,0, size = captured image size). No WPF window or UI types required.
/// Flow: Idle -> Dragging -> Adjusting (or immediate confirm on mouse-up when enabled).
/// First Escape clears an active selection back to Idle; Escape in Idle cancels the overlay.
/// </summary>
public sealed class SelectionSession
{
    private enum DragMode { None, NewDrag, MoveRect, ResizeHandle }

    private readonly Rectangle _bounds;
    private DragMode _mode = DragMode.None;
    private Point _anchor;
    private Rectangle _originalRect;
    private SelectionHandle _activeHandle = SelectionHandle.None;

    public SelectionSession(int imageWidth, int imageHeight)
    {
        int w = Math.Max(1, imageWidth);
        int h = Math.Max(1, imageHeight);
        _bounds = new Rectangle(0, 0, w, h);
    }

    public Rectangle Bounds => _bounds;
    public SelectionState State { get; private set; } = SelectionState.Idle;
    public Rectangle Selection { get; private set; } = Rectangle.Empty;
    public AspectRatioPreset Aspect { get; private set; } = AspectRatioPreset.Free;
    public double HandleRadiusPx { get; set; } = 5;
    public int MinSizePx { get; set; } = 4;
    public SelectionHandle ActiveHandle => _activeHandle;

    public static double? RatioFor(AspectRatioPreset preset) => preset switch
    {
        AspectRatioPreset.Square11 => 1.0,
        AspectRatioPreset.Widescreen169 => 16.0 / 9.0,
        AspectRatioPreset.Standard43 => 4.0 / 3.0,
        _ => null
    };

    public static AspectRatioPreset NextAspect(AspectRatioPreset current) => current switch
    {
        AspectRatioPreset.Free => AspectRatioPreset.Square11,
        AspectRatioPreset.Square11 => AspectRatioPreset.Widescreen169,
        AspectRatioPreset.Widescreen169 => AspectRatioPreset.Standard43,
        _ => AspectRatioPreset.Free
    };

    public AspectRatioPreset CycleAspect()
    {
        Aspect = NextAspect(Aspect);
        if (Aspect != AspectRatioPreset.Free && State != SelectionState.Idle && Selection.Width > 0 && Selection.Height > 0)
            Selection = FitAspect(Selection, RatioFor(Aspect)!.Value, _bounds, MinSizePx);
        return Aspect;
    }

    public void BeginPointerDown(PointF point)
    {
        Point p = ClampToPixel(point, _bounds, inclusiveEdge: true);

        if (State != SelectionState.Idle && Selection.Width > 0 && Selection.Height > 0)
        {
            SelectionHandle hit = HitTest(point, Selection, HandleRadiusPx);
            if (hit != SelectionHandle.None)
            {
                _originalRect = Selection;
                _anchor = p;
                _activeHandle = hit;
                _mode = hit == SelectionHandle.Move ? DragMode.MoveRect : DragMode.ResizeHandle;
                return;
            }
        }

        // Idle click or click outside an existing selection: start a fresh selection.
        _anchor = p;
        _originalRect = Rectangle.Empty;
        _activeHandle = SelectionHandle.Move;
        _mode = DragMode.NewDrag;
        Selection = new Rectangle(p.X, p.Y, 0, 0);
        State = SelectionState.Dragging;
    }

    public void UpdatePointerMove(PointF point, bool shiftLock)
    {
        Point p = ClampToPixel(point, _bounds, inclusiveEdge: true);

        switch (_mode)
        {
            case DragMode.NewDrag:
            {
                double? ratio = shiftLock ? 1.0 : RatioFor(Aspect);
                if (ratio is double r && r > 0)
                {
                    Selection = BuildRatioRectFromAnchor(_anchor, p, r, _bounds);
                }
                else
                {
                    int left = Math.Min(_anchor.X, p.X);
                    int top = Math.Min(_anchor.Y, p.Y);
                    Selection = new Rectangle(left, top, Math.Abs(p.X - _anchor.X), Math.Abs(p.Y - _anchor.Y));
                }
                break;
            }
            case DragMode.MoveRect:
            {
                int nx = Math.Clamp(_originalRect.X + (p.X - _anchor.X), _bounds.Left, _bounds.Right - _originalRect.Width);
                int ny = Math.Clamp(_originalRect.Y + (p.Y - _anchor.Y), _bounds.Top, _bounds.Bottom - _originalRect.Height);
                Selection = new Rectangle(nx, ny, _originalRect.Width, _originalRect.Height);
                break;
            }
            case DragMode.ResizeHandle:
                Selection = ResizeFromHandle(
                    _originalRect, _activeHandle, p.X - _anchor.X, p.Y - _anchor.Y,
                    _bounds, MinSizePx, shiftLock ? 1.0 : RatioFor(Aspect));
                break;
        }
    }

    /// <summary>
    /// Ends the pointer gesture. Returns true when the selection should be confirmed immediately
    /// (only when <paramref name="immediateOnMouseUp"/> is set and size meets minimum).
    /// Returns false after entering Adjusting (valid size) or returning to Idle (tiny click).
    /// </summary>
    public bool EndPointerUp(bool immediateOnMouseUp)
    {
        _mode = DragMode.None;
        _activeHandle = SelectionHandle.None;

        if (Selection.Width >= MinSizePx && Selection.Height >= MinSizePx)
        {
            State = SelectionState.Adjusting;
            return immediateOnMouseUp;
        }

        Selection = Rectangle.Empty;
        State = SelectionState.Idle;
        return false;
    }

    /// <summary>Returns the confirmed pixel rectangle clamped to image bounds, or null when too small/empty.</summary>
    public Rectangle? Confirm()
    {
        if (Selection.Width >= MinSizePx && Selection.Height >= MinSizePx)
        {
            Rectangle clipped = Rectangle.Intersect(Selection, _bounds);
            if (clipped.Width >= 1 && clipped.Height >= 1) return clipped;
        }
        return null;
    }

    /// <summary>First Escape clears the current box back to Idle; Escape in Idle requests overlay cancellation.</summary>
    public bool Escape()
    {
        if (State != SelectionState.Idle || Selection.Width > 0 || Selection.Height > 0)
        {
            ClearSelection();
            return false;
        }
        return true;
    }

    public void ClearSelection()
    {
        State = SelectionState.Idle;
        Selection = Rectangle.Empty;
        _mode = DragMode.None;
        _activeHandle = SelectionHandle.None;
    }

    /// <summary>Places an exact rectangle (e.g. Fixed Size preset) clamped inside image bounds in Adjusting state.</summary>
    public void SetSelection(Rectangle rect)
    {
        int w = Math.Clamp(rect.Width, 1, _bounds.Width);
        int h = Math.Clamp(rect.Height, 1, _bounds.Height);
        int x = Math.Clamp(rect.X, _bounds.Left, _bounds.Right - w);
        int y = Math.Clamp(rect.Y, _bounds.Top, _bounds.Bottom - h);
        Selection = new Rectangle(x, y, w, h);
        State = SelectionState.Adjusting;
        _mode = DragMode.None;
        _activeHandle = SelectionHandle.None;
    }

    /// <summary>
    /// Keyboard adjustment (works in Dragging and Adjusting): arrows move by (dx, dy);
    /// Ctrl+Arrows resize the right/bottom edge by (dx, dy). Clamped to bounds and minimum size.
    /// </summary>
    public bool Nudge(int dx, int dy, bool resize)
    {
        if (State == SelectionState.Idle || Selection.Width <= 0 || Selection.Height <= 0) return false;

        if (!resize)
        {
            int nx = Math.Clamp(Selection.X + dx, _bounds.Left, _bounds.Right - Selection.Width);
            int ny = Math.Clamp(Selection.Y + dy, _bounds.Top, _bounds.Bottom - Selection.Height);
            Selection = new Rectangle(nx, ny, Selection.Width, Selection.Height);
        }
        else
        {
            int newW = Math.Clamp(Selection.Width + dx, MinSizePx, _bounds.Right - Selection.X);
            int newH = Math.Clamp(Selection.Height + dy, MinSizePx, _bounds.Bottom - Selection.Y);
            Selection = new Rectangle(Selection.X, Selection.Y, newW, newH);
        }
        return true;
    }

    public static SelectionHandle HitTest(PointF point, Rectangle rect, double handleRadiusPx)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return SelectionHandle.None;
        double r = Math.Max(1.5, handleRadiusPx);

        bool Near(double px, double py, double cx, double cy) =>
            Math.Abs(px - cx) <= r && Math.Abs(py - cy) <= r;

        double left = rect.Left, right = rect.Right, top = rect.Top, bottom = rect.Bottom;
        double cx = rect.Left + rect.Width / 2.0, cy = rect.Top + rect.Height / 2.0;

        // Corners first so small selections resolve to corners cleanly.
        if (Near(point.X, point.Y, left, top)) return SelectionHandle.TopLeft;
        if (Near(point.X, point.Y, right, top)) return SelectionHandle.TopRight;
        if (Near(point.X, point.Y, left, bottom)) return SelectionHandle.BottomLeft;
        if (Near(point.X, point.Y, right, bottom)) return SelectionHandle.BottomRight;

        if (Near(point.X, point.Y, cx, top)) return SelectionHandle.Top;
        if (Near(point.X, point.Y, cx, bottom)) return SelectionHandle.Bottom;
        if (Near(point.X, point.Y, left, cy)) return SelectionHandle.Left;
        if (Near(point.X, point.Y, right, cy)) return SelectionHandle.Right;

        if (point.X > left && point.X < right && point.Y > top && point.Y < bottom)
            return SelectionHandle.Move;

        return SelectionHandle.None;
    }

    public static RectangleF GetHandleCenter(SelectionHandle handle, Rectangle selection) => handle switch
    {
        SelectionHandle.TopLeft => new RectangleF(selection.Left, selection.Top, 0, 0),
        SelectionHandle.Top => new RectangleF((float)(selection.Left + selection.Width / 2.0), selection.Top, 0, 0),
        SelectionHandle.TopRight => new RectangleF(selection.Right, selection.Top, 0, 0),
        SelectionHandle.Right => new RectangleF(selection.Right, (float)(selection.Top + selection.Height / 2.0), 0, 0),
        SelectionHandle.BottomRight => new RectangleF(selection.Right, selection.Bottom, 0, 0),
        SelectionHandle.Bottom => new RectangleF((float)(selection.Left + selection.Width / 2.0), selection.Bottom, 0, 0),
        SelectionHandle.BottomLeft => new RectangleF(selection.Left, selection.Bottom, 0, 0),
        SelectionHandle.Left => new RectangleF(selection.Left, (float)(selection.Top + selection.Height / 2.0), 0, 0),
        _ => RectangleF.Empty
    };

    // ----- DIP <-> screenshot pixel mapping helpers (pure, testable across mixed DPI) -----

    public static PointF DipToPixel(PointF dip, double dipWidth, double dipHeight, int pixelWidth, int pixelHeight)
    {
        double sx = dipWidth > 0 ? (double)pixelWidth / dipWidth : 1.0;
        double sy = dipHeight > 0 ? (double)pixelHeight / dipHeight : 1.0;
        int px = Math.Clamp((int)Math.Round(dip.X * sx), 0, pixelWidth);
        int py = Math.Clamp((int)Math.Round(dip.Y * sy), 0, pixelHeight);
        return new PointF(px, py);
    }

    public static PointF PixelRectToDipTopLeft(Rectangle pixelRect, double dipWidth, double dipHeight, int pixelWidth, int pixelHeight) =>
        PixelToDip(pixelRect.Left, pixelRect.Top, dipWidth, dipHeight, pixelWidth, pixelHeight);

    public static PointF PixelToDip(double pixelX, double pixelY, double dipWidth, double dipHeight, int pixelWidth, int pixelHeight)
    {
        double sx = pixelWidth > 0 ? dipWidth / pixelWidth : 1.0;
        double sy = pixelHeight > 0 ? dipHeight / pixelHeight : 1.0;
        return new PointF((float)(pixelX * sx), (float)(pixelY * sy));
    }

    private static Rectangle ResizeFromHandle(
        Rectangle orig, SelectionHandle handle, int dx, int dy, Rectangle bounds, int minSize, double? ratio)
    {
        bool touchesLeft = handle is SelectionHandle.TopLeft or SelectionHandle.Left or SelectionHandle.BottomLeft;
        bool touchesRight = handle is SelectionHandle.TopRight or SelectionHandle.Right or SelectionHandle.BottomRight;
        bool touchesTop = handle is SelectionHandle.TopLeft or SelectionHandle.Top or SelectionHandle.TopRight;
        bool touchesBottom = handle is SelectionHandle.BottomLeft or SelectionHandle.Bottom or SelectionHandle.BottomRight;

        if (ratio is not double r || r <= 0 || (!touchesLeft && !touchesRight) || (!touchesTop && !touchesBottom))
        {
            int left = touchesLeft ? Math.Clamp(orig.Left + dx, bounds.Left, orig.Right - minSize) : orig.Left;
            int right = touchesRight ? Math.Clamp(orig.Right + dx, orig.Left + minSize, bounds.Right) : orig.Right;
            int top = touchesTop ? Math.Clamp(orig.Top + dy, bounds.Top, orig.Bottom - minSize) : orig.Top;
            int bottom = touchesBottom ? Math.Clamp(orig.Bottom + dy, orig.Top + minSize, bounds.Bottom) : orig.Bottom;
            int bw = Math.Max(minSize, right - left);
            int bh = Math.Max(minSize, bottom - top);
            return new Rectangle(left, top, bw, bh);
        }

        // Corner handle with ratio lock: fixed opposite corner stays anchored.
        int fixedX = touchesLeft ? orig.Right : orig.Left;
        int fixedY = touchesTop ? orig.Bottom : orig.Top;
        int movedX = touchesLeft ? orig.Left + dx : orig.Right + dx;
        int movedY = touchesTop ? orig.Top + dy : orig.Bottom + dy;

        double w = Math.Max(Math.Abs(movedX - fixedX), Math.Abs(movedY - fixedY) * r);
        double h = w / r;
        double availW = touchesLeft ? fixedX - bounds.Left : bounds.Right - fixedX;
        double availH = touchesTop ? fixedY - bounds.Top : bounds.Bottom - fixedY;

        if (w > availW) { w = availW; h = w / r; }
        if (h > availH) { h = availH; w = h * r; }
        w = Math.Min(w, availW);
        h = Math.Min(h, availH);

        int iw = (int)Math.Round(w);
        int ih = (int)Math.Round(h);
        int outLeft = touchesLeft ? fixedX - iw : fixedX;
        int outTop = touchesTop ? fixedY - ih : fixedY;
        return new Rectangle(outLeft, outTop, iw, ih);
    }

    private static Rectangle FitAspect(Rectangle rect, double ratio, Rectangle bounds, int minSize)
    {
        double w = Math.Max(minSize, rect.Width);
        double h = w / ratio;
        if (h > bounds.Height || w > bounds.Width)
        {
            h = Math.Min(h, bounds.Height);
            w = h * ratio;
            if (w > bounds.Width) { w = bounds.Width; h = w / ratio; }
        }
        int iw = Math.Min(bounds.Width, Math.Max(minSize, (int)Math.Round(w)));
        int ih = Math.Min(bounds.Height, Math.Max(minSize, (int)Math.Round(h)));
        iw = Math.Min(iw, bounds.Width);
        ih = Math.Min(ih, bounds.Height);

        int cx = rect.X + rect.Width / 2;
        int cy = rect.Y + rect.Height / 2;
        int x = Math.Clamp(cx - iw / 2, bounds.Left, bounds.Right - iw);
        int y = Math.Clamp(cy - ih / 2, bounds.Top, bounds.Bottom - ih);
        return new Rectangle(x, y, iw, ih);
    }

    private static Rectangle BuildRatioRectFromAnchor(Point anchor, Point p, double ratio, Rectangle bounds)
    {
        int dirX = p.X >= anchor.X ? 1 : -1;
        int dirY = p.Y >= anchor.Y ? 1 : -1;
        double w = Math.Abs(p.X - anchor.X);
        double h = w / ratio;
        if (Math.Abs(p.Y - anchor.Y) > h)
        {
            h = Math.Abs(p.Y - anchor.Y);
            w = h * ratio;
        }

        double maxW = dirX > 0 ? bounds.Right - anchor.X : anchor.X - bounds.Left;
        double maxH = dirY > 0 ? bounds.Bottom - anchor.Y : anchor.Y - bounds.Top;
        if (w > maxW) { w = maxW; h = w / ratio; }
        if (h > maxH) { h = maxH; w = h * ratio; }

        int iw = (int)Math.Round(w);
        int ih = (int)Math.Round(h);
        int x = dirX > 0 ? anchor.X : anchor.X - iw;
        int y = dirY > 0 ? anchor.Y : anchor.Y - ih;
        return new Rectangle(x, y, iw, ih);
    }

    private static Point ClampToPixel(PointF p, Rectangle bounds, bool inclusiveEdge)
    {
        int maxX = inclusiveEdge ? bounds.Right : Math.Max(0, bounds.Right - 1);
        int maxY = inclusiveEdge ? bounds.Bottom : Math.Max(0, bounds.Bottom - 1);
        int x = Math.Clamp((int)Math.Round(p.X), bounds.Left, maxX);
        int y = Math.Clamp((int)Math.Round(p.Y), bounds.Top, maxY);
        return new Point(x, y);
    }
}
