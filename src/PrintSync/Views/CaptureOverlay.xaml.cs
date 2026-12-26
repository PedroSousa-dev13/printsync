using System.Drawing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using PrintSync.Services;
using PrintSync.Services.Capture;
using PrintSync.Services.Localization;
using PointF = System.Drawing.PointF;
using Rectangle = System.Drawing.Rectangle;
using Point = System.Windows.Point;
using Color = System.Windows.Media.Color;

namespace PrintSync.Views;

/// <summary>
/// Full-desktop overlay (CaptureOverlay v2) backed by the pure <see cref="SelectionSession"/> state machine.
/// Supports 8 resize handles, Move by interior drag, keyboard nudge/resize (arrows 1px, Shift 10px, Ctrl resize),
/// aspect presets (Shift 1:1, Tab cycles 1:1 / 16:9 / 4:3), pixel magnifier loupe, Enter/double-click confirm
/// and two-stage Escape (first clears selection, second cancels overlay).
/// </summary>
public partial class CaptureOverlay : Window
{
    private static readonly SelectionHandle[] HandleKinds =
    [
        SelectionHandle.TopLeft, SelectionHandle.Top, SelectionHandle.TopRight,
        SelectionHandle.Right, SelectionHandle.BottomRight, SelectionHandle.Bottom,
        SelectionHandle.BottomLeft, SelectionHandle.Left
    ];

    private readonly BitmapSource _screenshot;
    private readonly SelectionSession _session;
    private readonly bool _immediateOnMouseUp;
    private readonly List<System.Drawing.Size> _fixedSizes = new();
    private readonly bool _fixedMode;
    private int _fixedIndex;
    private bool _fixedFollowCursor = true;
    private readonly List<System.Windows.Shapes.Rectangle> _handleVisuals = new();
    private bool _isPointerDown;
    private Point _lastDipCursor;

    public Int32Rect? SelectedPixelRect { get; private set; }

    /// <summary>True when the user pressed Ctrl+C to copy the selection straight to the clipboard without opening the app.</summary>
    public bool CopyOnlyRequested { get; private set; }

    public CaptureOverlay(BitmapSource screenshot) : this(screenshot, immediateOnMouseUp: false)
    {
    }

    public CaptureOverlay(BitmapSource screenshot, bool immediateOnMouseUp)
    {
        InitializeComponent();
        _screenshot = screenshot;
        _immediateOnMouseUp = immediateOnMouseUp;
        _session = new SelectionSession(screenshot.PixelWidth, screenshot.PixelHeight);

        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        DimImage.Source = screenshot;
        BrightImage.Source = screenshot;

        var handleFill = new SolidColorBrush(Color.FromRgb(0xE8, 0xD8, 0xA6));
        var handleStroke = new SolidColorBrush(Color.FromRgb(0x0B, 0x0D, 0x12));
        foreach (SelectionHandle _ in HandleKinds)
        {
            var visual = new System.Windows.Shapes.Rectangle
            {
                Width = 10,
                Height = 10,
                RadiusX = 2,
                RadiusY = 2,
                Fill = handleFill,
                Stroke = handleStroke,
                StrokeThickness = 1.5,
                Visibility = Visibility.Collapsed
            };
            _handleVisuals.Add(visual);
            HandlesLayer.Children.Add(visual);
        }

        Magnifier.Attach(screenshot, WindowCapture.VirtualScreenX, WindowCapture.VirtualScreenY);
        UpdateHintBar();

        Loaded += (_, _) =>
        {
            Activate();
            Focus();
            UpdateVisuals();
        };
    }

    /// <summary>Fixed Size mode: selection follows cursor at preset dimensions, keys 1–9 switch presets, click pins.</summary>
    public CaptureOverlay(BitmapSource screenshot, IReadOnlyList<System.Drawing.Size> fixedSizes)
        : this(screenshot, immediateOnMouseUp: false)
    {
        if (fixedSizes is { Count: > 0 })
        {
            _fixedMode = true;
            _fixedSizes.AddRange(fixedSizes.Take(9));
            UpdateHintBar();
            Loaded += (_, _) =>
            {
                try
                {
                    PointF cursorImgPx = ScreenDipToImagePixel();
                    _lastDipCursor = new Point(cursorImgPx.X, cursorImgPx.Y);
                    _session.SetSelection(FixedSizePreset.CenteredAt(cursorImgPx, _fixedSizes[_fixedIndex], _screenshot.PixelWidth, _screenshot.PixelHeight));
                    _fixedFollowCursor = true;
                    UpdateVisuals();
                }
                catch
                {
                    _session.SetSelection(FixedSizePreset.CenteredAt(
                        new PointF(_screenshot.PixelWidth / 2f, _screenshot.PixelHeight / 2f),
                        _fixedSizes[_fixedIndex], _screenshot.PixelWidth, _screenshot.PixelHeight));
                    UpdateVisuals();
                }
            };
        }
    }

    private PointF ScreenDipToImagePixel()
    {
        // Overlay covers the virtual screen starting at (Left, Top) DIPs; map physical cursor to image pixels.
        double overlayLeftPx = WindowCapture.VirtualScreenX;
        double overlayTopPx = WindowCapture.VirtualScreenY;
        double pxX = System.Windows.Forms.Cursor.Position.X - overlayLeftPx;
        double pxY = System.Windows.Forms.Cursor.Position.Y - overlayTopPx;
        return new PointF((float)pxX, (float)pxY);
    }

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Point dip = ClampDip(e.GetPosition(Root));
        _lastDipCursor = dip;

        if (_fixedMode)
        {
            if (e.ClickCount >= 2 || !_fixedFollowCursor)
            {
                if (TryConfirm()) return;
            }
            _fixedFollowCursor = false;
            PointF cursorPx = ToPixelPoint(dip);
            _session.SetSelection(FixedSizePreset.CenteredAt(cursorPx, _fixedSizes[_fixedIndex], _screenshot.PixelWidth, _screenshot.PixelHeight));
            UpdateVisuals();
            return;
        }

        if (e.ClickCount == 2 && TryConfirm()) return;

        _isPointerDown = true;
        Root.CaptureMouse();
        _session.BeginPointerDown(ToPixelPoint(dip));
        UpdateVisuals();
    }

    private void Root_MouseMove(object sender, MouseEventArgs e)
    {
        Point dip = ClampDip(e.GetPosition(Root));
        _lastDipCursor = dip;

        if (_fixedMode)
        {
            if (_fixedFollowCursor)
            {
                PointF cursorPx = ToPixelPoint(dip);
                _session.SetSelection(FixedSizePreset.CenteredAt(cursorPx, _fixedSizes[_fixedIndex], _screenshot.PixelWidth, _screenshot.PixelHeight));
            }
            UpdateVisuals();
            return;
        }

        if (_isPointerDown)
        {
            _session.UpdatePointerMove(ToPixelPoint(dip), Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            UpdateVisuals();
        }
        else
        {
            UpdateCursorShape(dip);
            UpdateMagnifierOnly();
        }
    }

    private void Root_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_fixedMode) return;
        if (!_isPointerDown) return;
        _isPointerDown = false;
        Root.ReleaseMouseCapture();

        bool confirmNow = _session.EndPointerUp(_immediateOnMouseUp);
        if (confirmNow)
        {
            TryConfirm();
            return;
        }
        UpdateVisuals();
    }

    private void Root_MouseRightButtonDown(object sender, MouseButtonEventArgs e) => Cancel();

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.C && Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            e.Handled = true;
            CopyOnlyRequested = TryConfirm();
            return;
        }

        if (_fixedMode && e.Key is >= Key.D1 and <= Key.D9 && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            int idx = e.Key - Key.D1;
            if (idx < _fixedSizes.Count)
            {
                _fixedIndex = idx;
                _session.SetSelection(FixedSizePreset.CenteredAt(ToPixelPoint(_lastDipCursor), _fixedSizes[idx], _screenshot.PixelWidth, _screenshot.PixelHeight));
                UpdateVisuals();
            }
            return;
        }

        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true;
                if (_fixedMode) Cancel();
                else if (_session.Escape()) Cancel();
                else UpdateVisuals();
                break;

            case Key.Enter:
                e.Handled = true;
                TryConfirm();
                break;

            case Key.Tab:
                e.Handled = true;
                _session.CycleAspect();
                UpdateVisuals();
                break;

            case Key.Left:
            case Key.Right:
            case Key.Up:
            case Key.Down:
            {
                e.Handled = true;
                int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
                bool resize = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
                int dx = e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0;
                int dy = e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0;
                if (_fixedMode) _fixedFollowCursor = false;
                if (_session.Nudge(dx, dy, resize))
                {
                    Magnifier.InvalidateCache();
                    UpdateVisuals();
                }
                break;
            }
        }
    }

    private bool TryConfirm()
    {
        Rectangle? px = _session.Confirm();
        if (px is not Rectangle rect) return false;

        SelectedPixelRect = new Int32Rect(rect.X, rect.Y, rect.Width, rect.Height);
        DialogResult = true;
        return true;
    }

    private void Cancel()
    {
        _isPointerDown = false;
        SelectedPixelRect = null;
        DialogResult = false;
    }

    private Point ClampDip(Point p) => new(
        Math.Clamp(p.X, 0, Math.Max(1, Root.ActualWidth)),
        Math.Clamp(p.Y, 0, Math.Max(1, Root.ActualHeight)));

    private PointF ToPixelPoint(Point dip) =>
        SelectionSession.DipToPixel(new PointF((float)dip.X, (float)dip.Y), Root.ActualWidth, Root.ActualHeight, _screenshot.PixelWidth, _screenshot.PixelHeight);

    private PointF ToDipPoint(double pxX, double pxY) =>
        SelectionSession.PixelToDip(pxX, pxY, Root.ActualWidth, Root.ActualHeight, _screenshot.PixelWidth, _screenshot.PixelHeight);

    private void UpdateVisuals()
    {
        Rectangle sel = _session.Selection;
        bool hasSelection = _session.State != SelectionState.Idle && sel.Width > 0 && sel.Height > 0;

        if (!hasSelection)
        {
            SelectionClip.Rect = Rect.Empty;
            SelectionBorder.Visibility = Visibility.Collapsed;
            SizeBadge.Visibility = Visibility.Collapsed;
            foreach (var h in _handleVisuals) h.Visibility = Visibility.Collapsed;
        }
        else
        {
            PointF tl = ToDipPoint(sel.Left, sel.Top);
            PointF br = ToDipPoint(sel.Right, sel.Bottom);
            var dipRect = new Rect(tl.X, tl.Y, Math.Max(0, br.X - tl.X), Math.Max(0, br.Y - tl.Y));

            SelectionClip.Rect = dipRect;
            SelectionBorder.Visibility = Visibility.Visible;
            SelectionBorder.Margin = new Thickness(dipRect.X, dipRect.Y, 0, 0);
            SelectionBorder.Width = dipRect.Width;
            SelectionBorder.Height = dipRect.Height;

            SizeText.Text = sel.Width + " × " + sel.Height + " px";
            SizeBadge.Visibility = Visibility.Visible;
            double badgeTop = dipRect.Y > 44 ? dipRect.Y - 38 : Math.Min(dipRect.Bottom + 8, Root.ActualHeight - 34);
            double badgeLeft = Math.Clamp(dipRect.X, 8, Math.Max(8, Root.ActualWidth - 200));
            SizeBadge.Margin = new Thickness(badgeLeft, badgeTop, 0, 0);

            bool showHandles = _session.State == SelectionState.Adjusting && !_fixedMode;
            for (int i = 0; i < HandleKinds.Length; i++)
            {
                RectangleF centerF = SelectionSession.GetHandleCenter(HandleKinds[i], sel);
                if (!showHandles)
                {
                    _handleVisuals[i].Visibility = Visibility.Collapsed;
                    continue;
                }
                PointF centerDip = ToDipPoint(centerF.X, centerF.Y);
                var h = _handleVisuals[i];
                h.Visibility = Visibility.Visible;
                Canvas.SetLeft(h, centerDip.X - 5);
                Canvas.SetTop(h, centerDip.Y - 5);
            }
        }

        UpdateHintBar();
        UpdateCursorShape(_lastDipCursor);
        UpdateMagnifierOnly();
    }

    private void UpdateHintBar()
    {
        if (_fixedMode)
        {
            HintText.Text = Localizer.Instance.Get("Overlay_HintFixedSize");
            AspectBadgeText.Text = _fixedIndex + 1 + "/" + Math.Max(1, _fixedSizes.Count);
            return;
        }
        string key = _session.State switch
        {
            SelectionState.Adjusting => "Overlay_HintAdjusting",
            SelectionState.Dragging => "Overlay_HintDragging",
            _ => "Overlay_HintIdle"
        };
        HintText.Text = Localizer.Instance.Get(key);
        AspectBadgeText.Text = _session.Aspect switch
        {
            AspectRatioPreset.Square11 => "1:1",
            AspectRatioPreset.Widescreen169 => "16:9",
            AspectRatioPreset.Standard43 => "4:3",
            _ => ""
        };
    }

    private void UpdateCursorShape(Point dipCursor)
    {
        if (_session.State != SelectionState.Adjusting)
        {
            Root.Cursor = Cursors.Cross;
            return;
        }

        SelectionHandle hit = SelectionSession.HitTest(ToPixelPoint(dipCursor), _session.Selection, HandleHitRadiusPx());
        Root.Cursor = hit switch
        {
            SelectionHandle.Move => Cursors.SizeAll,
            SelectionHandle.TopLeft or SelectionHandle.BottomRight => Cursors.SizeNWSE,
            SelectionHandle.TopRight or SelectionHandle.BottomLeft => Cursors.SizeNESW,
            SelectionHandle.Left or SelectionHandle.Right => Cursors.SizeWE,
            SelectionHandle.Top or SelectionHandle.Bottom => Cursors.SizeNS,
            _ => Cursors.Cross
        };
    }

    private double HandleHitRadiusPx()
    {
        double pxPerDip = _screenshot.PixelWidth / Math.Max(1.0, Root.ActualWidth);
        return Math.Max(4.0, 8.0 * pxPerDip);
    }

    private void UpdateMagnifierOnly()
    {
        if (Root.ActualWidth < 1 || Root.ActualHeight < 1) return;

        PointF cursorPx = ToPixelPoint(_lastDipCursor);
        Rectangle sel = _session.Selection;
        int selW = _session.State == SelectionState.Idle ? 0 : sel.Width;
        int selH = _session.State == SelectionState.Idle ? 0 : sel.Height;

        Magnifier.Visibility = Visibility.Visible;
        Magnifier.UpdateMagnifier(cursorPx, selW, selH);

        double mw = Magnifier.ActualWidth > 1 ? Magnifier.ActualWidth : Magnifier.Width;
        double mh = Magnifier.ActualHeight > 1 ? Magnifier.ActualHeight : Magnifier.Height;
        var pos = MagnifierPlacement.ComputePosition(
            new PointF((float)_lastDipCursor.X, (float)_lastDipCursor.Y),
            new SizeF((float)mw, (float)mh),
            new SizeF((float)Root.ActualWidth, (float)Root.ActualHeight));
        Magnifier.Margin = new Thickness(pos.X, pos.Y, 0, 0);
    }
}
