using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PrintSync.Services;
using PrintSync.Services.Capture;
using PrintSync.Services.Localization;
using PrintSync.Services.Logging;
using PrintSync.Services.Ocr;
using PointF = System.Drawing.PointF;
using SizeF = System.Drawing.SizeF;

namespace PrintSync.Views;

/// <summary>
/// OCR text overlay with two modes:
/// - Screen capture (full-screen frozen overlay): OCR lines are highlighted on hover; a single click
///   copies that line, dragging selects all lines whose center lies inside the rectangle, and the
///   overlay closes right after copying.
/// - Area picker (after selecting a region in the editor/main window): lines are grouped phrases, the
///   bottom panel shows the recognised text so the user can select any characters, copy them (button,
///   Ctrl+C or right-click) while the window stays open, and close when done.
/// Includes the pixel magnifier.
/// </summary>
public partial class TextSelectOverlayWindow : Window
{
    private sealed class LineShape
    {
        public required OcrLine Line { get; init; }
        public required System.Windows.Shapes.Rectangle Shape { get; init; }
    }

    private static readonly Brush NormalFill = Frozen(new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x1F, 0xE8, 0xD8, 0xA6)));
    private static readonly Brush NormalStroke = Frozen(new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x40, 0xE8, 0xD8, 0xA6)));
    private static readonly Brush HoverFill = Frozen(new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x4D, 0xE8, 0xD8, 0xA6)));
    private static readonly Brush HoverStroke = Frozen(new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE8, 0xD8, 0xA6)));
    private static readonly Brush SelectedFill = Frozen(new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x66, 0xE8, 0xD8, 0xA6)));

    private const double CropHeaderHeight = 40;
    private const double CropFrameBorder = 1;
    private const double PickerPanelHeight = 153;
    private const double MinPickerWidth = 460;

    private readonly List<OcrLine> _lines;
    private readonly List<int> _lineStarts = [];
    private readonly bool _isScreenCapture;
    private readonly List<LineShape> _shapes = [];
    private readonly HashSet<OcrLine> _selectedLines = [];
    private readonly double _imgWidth;
    private readonly double _imgHeight;
    private OcrLine? _hovered;
    private OcrLine? _downLine;
    private Point _lastDip;
    private Point _downDip;
    private Point _dragStartImg;
    private bool _leftDown;
    private bool _dragging;
    private bool _copiedAny;

    public string SelectedText { get; private set; } = "";
    public string? UrlToOpen { get; private set; }

    public TextSelectOverlayWindow(
        BitmapSource screenshot,
        IReadOnlyList<OcrBlock> blocks,
        bool isScreenCapture = true,
        Window? owner = null)
    {
        InitializeComponent();
        ArgumentNullException.ThrowIfNull(screenshot);
        ArgumentNullException.ThrowIfNull(blocks);
        _imgWidth = screenshot.PixelWidth;
        _imgHeight = screenshot.PixelHeight;
        _isScreenCapture = isScreenCapture;
        List<OcrBlock> validBlocks = blocks
            .Where(b => b is not null && !string.IsNullOrWhiteSpace(b.Text) && b.Width > 0 && b.Height > 0)
            .ToList();
        _lines = TextModeSelector.GroupLines(validBlocks);
        BackgroundImage.Source = screenshot;
        if (owner is not null) Owner = owner;

        if (isScreenCapture)
        {
            Frame.BorderThickness = new Thickness(0);
            Root.Background = System.Windows.Media.Brushes.Transparent;
            Header.Visibility = Visibility.Collapsed;
            CopyPanel.Visibility = Visibility.Collapsed;
            HintBanner.Visibility = Visibility.Visible;
            Magnifier.Attach(screenshot, WindowCapture.VirtualScreenX, WindowCapture.VirtualScreenY);
            Left = SystemParameters.VirtualScreenLeft;
            Top = SystemParameters.VirtualScreenTop;
            Width = SystemParameters.VirtualScreenWidth;
            Height = SystemParameters.VirtualScreenHeight;
        }
        else
        {
            Title = Localizer.Instance.Get("Action_CopyText");
            Frame.BorderThickness = new Thickness(CropFrameBorder);
            Header.Visibility = Visibility.Visible;
            HeaderHint.Text = Localizer.Instance.Get("TextMode_PickerHint");
            HintBanner.Visibility = Visibility.Collapsed;
            CopyPanel.Visibility = Visibility.Visible;
            Magnifier.Attach(screenshot, 0, 0);

            Rect workArea = GetWorkArea(owner);
            double maxWidth = Math.Max(1, workArea.Width - 64 - CropFrameBorder * 2);
            double maxHeight = Math.Max(1, workArea.Height - 64 - CropHeaderHeight - PickerPanelHeight - CropFrameBorder * 2);
            double fit = Math.Min(maxWidth / Math.Max(1, _imgWidth), maxHeight / Math.Max(1, _imgHeight));
            double scale = Math.Clamp(fit, 0.05, 3.0);
            double scaledWidth = Math.Max(1, Math.Round(_imgWidth * scale));
            double scaledHeight = Math.Max(1, Math.Round(_imgHeight * scale));
            ImageHost.HorizontalAlignment = HorizontalAlignment.Center;
            ImageHost.VerticalAlignment = VerticalAlignment.Center;
            ImageHost.Width = scaledWidth;
            ImageHost.Height = scaledHeight;
            Width = Math.Max(MinPickerWidth, scaledWidth) + CropFrameBorder * 2;
            Height = CropHeaderHeight + scaledHeight + PickerPanelHeight + CropFrameBorder * 2;

            double centerX = owner is not null ? owner.Left + owner.ActualWidth / 2 : workArea.Left + workArea.Width / 2;
            double centerY = owner is not null ? owner.Top + owner.ActualHeight / 2 : workArea.Top + workArea.Height / 2;
            Left = Math.Clamp(centerX - Width / 2, workArea.Left + 12, Math.Max(workArea.Left + 12, workArea.Right - Width - 12));
            Top = Math.Clamp(centerY - Height / 2, workArea.Top + 12, Math.Max(workArea.Top + 12, workArea.Bottom - Height - 12));

            PopulateRecognizedText();
            AttachTextContextMenu();
        }

        Loaded += (_, _) =>
        {
            RenderLines();
            Activate();
            Focus();
        };
    }

    private static Rect GetWorkArea(Window? owner)
    {
        try
        {
            if (owner is not null)
            {
                System.Windows.Forms.Screen screen = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(owner).Handle);
                Matrix toDip = PresentationSource.FromVisual(owner)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
                System.Drawing.Rectangle workAreaPixels = screen.WorkingArea;
                Point topLeft = toDip.Transform(new Point(workAreaPixels.Left, workAreaPixels.Top));
                Point bottomRight = toDip.Transform(new Point(workAreaPixels.Right, workAreaPixels.Bottom));
                return new Rect(topLeft, bottomRight);
            }
        }
        catch
        {
            // Fall back to the primary work area when the owner monitor is unavailable.
        }

        return SystemParameters.WorkArea;
    }

    private static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    private static ContextMenu CreateOverlayMenu() => new()
    {
        Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x16, 0x19, 0x22)),
        Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF2, 0xF1, 0xEC)),
        BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2E, 0x34, 0x42)),
        BorderThickness = new Thickness(1),
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
        FontSize = 12,
        Placement = PlacementMode.MousePoint
    };

    private void AttachTextContextMenu()
    {
        Localizer loc = Localizer.Instance;
        ContextMenu menu = CreateOverlayMenu();
        Brush textBrush = menu.Foreground;

        var copyItem = new MenuItem { Header = loc.Get("TextMode_Copy"), Foreground = textBrush };
        copyItem.Click += (_, _) => _ = CopySelectionAsync();
        menu.Items.Add(copyItem);

        var selectAllItem = new MenuItem { Header = loc.Get("TextMode_SelectAll"), Foreground = textBrush };
        selectAllItem.Click += (_, _) =>
        {
            RecognizedTextBox.Focus();
            RecognizedTextBox.SelectAll();
        };
        menu.Items.Add(selectAllItem);
        RecognizedTextBox.ContextMenu = menu;
    }

    private void PopulateRecognizedText()
    {
        var sb = new StringBuilder();
        _lineStarts.Clear();
        for (int i = 0; i < _lines.Count; i++)
        {
            if (i > 0) sb.Append("\r\n");
            _lineStarts.Add(sb.Length);
            sb.Append(_lines[i].Text);
        }
        RecognizedTextBox.Text = sb.ToString();
        CopyStatusText.Text = Localizer.Instance.Get("TextMode_PickerStatus");
    }

    private Point ClampToImage(Point p) => new(
        Math.Clamp(p.X, 0, Math.Max(0, ImageHost.ActualWidth)),
        Math.Clamp(p.Y, 0, Math.Max(0, ImageHost.ActualHeight)));

    private (double X, double Y) DipToImage(Point p) => (
        p.X * _imgWidth / Math.Max(1, ImageHost.ActualWidth),
        p.Y * _imgHeight / Math.Max(1, ImageHost.ActualHeight));

    private (double X, double Y, double W, double H) ImageRectToDip(OcrLine line)
    {
        double sx = ImageHost.ActualWidth / Math.Max(1, _imgWidth);
        double sy = ImageHost.ActualHeight / Math.Max(1, _imgHeight);
        return (line.X * sx, line.Y * sy, Math.Max(2, line.Width * sx), Math.Max(2, line.Height * sy));
    }

    private void RenderLines()
    {
        BoxCanvas.Children.Clear();
        _shapes.Clear();
        if (ImageHost.ActualWidth < 1 || ImageHost.ActualHeight < 1) return;
        foreach (OcrLine line in _lines)
        {
            (double x, double y, double w, double h) = ImageRectToDip(line);
            var rect = new System.Windows.Shapes.Rectangle
            {
                Width = w,
                Height = h,
                RadiusX = 3,
                RadiusY = 3,
                Fill = NormalFill,
                Stroke = NormalStroke,
                StrokeThickness = 1
            };
            Canvas.SetLeft(rect, x);
            Canvas.SetTop(rect, y);
            BoxCanvas.Children.Add(rect);
            _shapes.Add(new LineShape { Line = line, Shape = rect });
        }
        ApplyVisualStates();
    }

    private void ApplyVisualStates()
    {
        HashSet<OcrLine>? preview = null;
        if (_dragging)
        {
            (double ix, double iy) = DipToImage(_lastDip);
            preview = TextModeSelector.SelectLinesByRectangle(_lines, _dragStartImg.X, _dragStartImg.Y, ix, iy).ToHashSet();
        }
        foreach (LineShape entry in _shapes)
        {
            bool isSelected = preview is not null ? preview.Contains(entry.Line) : _selectedLines.Contains(entry.Line);
            bool isHovered = ReferenceEquals(entry.Line, _hovered);
            entry.Shape.Fill = isSelected ? SelectedFill : isHovered ? HoverFill : NormalFill;
            entry.Shape.Stroke = isSelected || isHovered ? HoverStroke : NormalStroke;
            entry.Shape.StrokeThickness = isSelected || isHovered ? 2 : 1;
        }
    }

    private void UpdateMagnifier()
    {
        if (ImageHost.ActualWidth < 1 || ImageHost.ActualHeight < 1) return;
        (double ix, double iy) = DipToImage(_lastDip);
        Magnifier.Visibility = Visibility.Visible;
        Magnifier.UpdateMagnifier(new PointF((float)ix, (float)iy), 0, 0);
        double mw = Magnifier.ActualWidth > 1 ? Magnifier.ActualWidth : Magnifier.Width;
        double mh = Magnifier.ActualHeight > 1 ? Magnifier.ActualHeight : Magnifier.Height;
        var pos = MagnifierPlacement.ComputePosition(
            new PointF((float)_lastDip.X, (float)_lastDip.Y),
            new SizeF((float)mw, (float)mh),
            new SizeF((float)ImageHost.ActualWidth, (float)ImageHost.ActualHeight));
        Magnifier.Margin = new Thickness(pos.X, pos.Y, 0, 0);
    }

    private void UpdateSelectionRect()
    {
        if (!_dragging)
        {
            SelectionRect.Visibility = Visibility.Collapsed;
            return;
        }
        double x = Math.Min(_downDip.X, _lastDip.X);
        double y = Math.Min(_downDip.Y, _lastDip.Y);
        SelectionRect.Visibility = Visibility.Visible;
        SelectionRect.Margin = new Thickness(x, y, 0, 0);
        SelectionRect.Width = Math.Max(1, Math.Abs(_lastDip.X - _downDip.X));
        SelectionRect.Height = Math.Max(1, Math.Abs(_lastDip.Y - _downDip.Y));
    }

    private void Root_MouseMove(object sender, MouseEventArgs e)
    {
        Point raw = e.GetPosition(ImageHost);
        bool inside = raw.X >= 0 && raw.Y >= 0 && raw.X <= ImageHost.ActualWidth && raw.Y <= ImageHost.ActualHeight;
        _lastDip = ClampToImage(raw);
        (double ix, double iy) = DipToImage(_lastDip);

        if (_leftDown && e.LeftButton != MouseButtonState.Pressed)
        {
            _leftDown = false;
            _dragging = false;
            SelectionRect.Visibility = Visibility.Collapsed;
            if (Root.IsMouseCaptured) Root.ReleaseMouseCapture();
            ApplyVisualStates();
        }

        if (_leftDown && e.LeftButton == MouseButtonState.Pressed)
        {
            if (!_dragging && (Math.Abs(raw.X - _downDip.X) > 5 || Math.Abs(raw.Y - _downDip.Y) > 5))
            {
                _dragging = true;
                _hovered = null;
            }
            if (_dragging)
            {
                UpdateSelectionRect();
                ApplyVisualStates();
                UpdateMagnifier();
                return;
            }
        }

        if (!inside)
        {
            if (_hovered is not null)
            {
                _hovered = null;
                ApplyVisualStates();
            }
            Magnifier.Visibility = Visibility.Collapsed;
            return;
        }

        OcrLine? hit = TextModeSelector.FindLineAt(_lines, ix, iy);
        if (!ReferenceEquals(hit, _hovered))
        {
            _hovered = hit;
            ApplyVisualStates();
        }
        UpdateMagnifier();
    }

    private void Root_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_leftDown || _dragging) return;
        if (_hovered is not null)
        {
            _hovered = null;
            ApplyVisualStates();
        }
        Magnifier.Visibility = Visibility.Collapsed;
    }

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _downDip = ClampToImage(e.GetPosition(ImageHost));
        _lastDip = _downDip;
        (double ix, double iy) = DipToImage(_downDip);
        _dragStartImg = new Point(ix, iy);
        _downLine = TextModeSelector.FindLineAt(_lines, ix, iy);
        _leftDown = true;
        _dragging = false;
        Root.CaptureMouse();
    }

    private void Root_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_leftDown) return;
        _leftDown = false;
        if (Root.IsMouseCaptured) Root.ReleaseMouseCapture();
        _lastDip = ClampToImage(e.GetPosition(ImageHost));
        (double ix, double iy) = DipToImage(_lastDip);

        if (_dragging)
        {
            _dragging = false;
            SelectionRect.Visibility = Visibility.Collapsed;
            List<OcrLine> selected = TextModeSelector.SelectLinesByRectangle(_lines, _dragStartImg.X, _dragStartImg.Y, ix, iy);
            _hovered = null;
            _downLine = null;
            if (_isScreenCapture)
            {
                _selectedLines.Clear();
                ApplyVisualStates();
                if (selected.Count == 0) return;
                string text = string.Join(Environment.NewLine, selected.Select(l => l.Text));
                if (string.IsNullOrWhiteSpace(text)) return;
                SelectedText = text;
                DialogResult = true;
                return;
            }
            SelectLinesInTextBox(selected);
            return;
        }

        OcrLine? clicked = _downLine ?? TextModeSelector.FindLineAt(_lines, ix, iy);
        _downLine = null;
        if (clicked is null) return;

        if (_isScreenCapture)
        {
            SelectedText = clicked.Text.Trim();
            if (SelectedText.Length == 0) return;
            DialogResult = true;
            return;
        }

        _hovered = null;
        SelectLineInTextBox(clicked);
    }

    private void SelectLineInTextBox(OcrLine line)
    {
        _selectedLines.Clear();
        _selectedLines.Add(line);
        ApplyVisualStates();
        int index = _lines.IndexOf(line);
        if (index < 0 || index >= _lineStarts.Count) return;
        int start = _lineStarts[index];
        int available = Math.Max(0, RecognizedTextBox.Text.Length - start);
        RecognizedTextBox.Select(start, Math.Min(line.Text.Length, available));
        ScrollTextBoxTo(start);
        RecognizedTextBox.Focus();
    }

    private void ScrollTextBoxTo(int charIndex)
    {
        int lineIndex = RecognizedTextBox.GetLineIndexFromCharacterIndex(charIndex);
        if (lineIndex >= 0) RecognizedTextBox.ScrollToLine(lineIndex);
    }

    private void SelectLinesInTextBox(IReadOnlyList<OcrLine> lines)
    {
        _selectedLines.Clear();
        foreach (OcrLine line in lines) _selectedLines.Add(line);
        ApplyVisualStates();
        if (lines.Count == 0 || _lineStarts.Count == 0) return;

        int firstIdx = int.MaxValue, lastIdx = -1;
        foreach (OcrLine line in lines)
        {
            int idx = _lines.IndexOf(line);
            if (idx < 0) continue;
            if (idx < firstIdx) firstIdx = idx;
            if (idx > lastIdx) lastIdx = idx;
        }
        if (lastIdx < 0) return;

        int start = _lineStarts[firstIdx];
        int end = _lineStarts[lastIdx] + _lines[lastIdx].Text.Length;
        int length = Math.Max(0, Math.Min(end, RecognizedTextBox.Text.Length) - start);
        RecognizedTextBox.Select(start, length);
        ScrollTextBoxTo(start);
        RecognizedTextBox.Focus();
    }

    private void RecognizedTextBox_SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (_isScreenCapture) return;
        int length = RecognizedTextBox.SelectionLength;
        CopyStatusText.Text = length > 0
            ? Localizer.Instance.Format("TextMode_SelectedCount", length)
            : Localizer.Instance.Get("TextMode_PickerStatus");
    }

    private async Task CopySelectionAsync()
    {
        string text = RecognizedTextBox.SelectedText;
        if (string.IsNullOrEmpty(text)) text = RecognizedTextBox.Text;
        await CopyTextAndReportAsync(text);
    }

    private async Task CopyTextAndReportAsync(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        try
        {
            bool ok = await ClipboardHelper.CopyTextAsync(text);
            if (!IsLoaded) return;
            if (ok)
            {
                SelectedText = text;
                _copiedAny = true;
                CopyStatusText.Text = Localizer.Instance.Format("TextMode_CopiedStatus", text.Length);
            }
            else
            {
                CopyStatusText.Text = Localizer.Instance.Get("TextMode_CopyFailed");
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Could not copy recognized text", ex);
            if (IsLoaded) CopyStatusText.Text = Localizer.Instance.Get("TextMode_CopyFailed");
        }
        if (IsLoaded && RecognizedTextBox.IsVisible) RecognizedTextBox.Focus();
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e) => _ = CopySelectionAsync();

    private void CloseButton_Click(object sender, RoutedEventArgs e) => ClosePicker();

    private void ClosePicker()
    {
        if (_isScreenCapture)
        {
            SelectedText = "";
            UrlToOpen = null;
            DialogResult = false;
            return;
        }
        UrlToOpen = null;
        DialogResult = _copiedAny;
    }

    private void Root_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        _lastDip = ClampToImage(e.GetPosition(ImageHost));
        (double ix, double iy) = DipToImage(_lastDip);
        OcrLine? hit = TextModeSelector.FindLineAt(_lines, ix, iy);
        if (hit is null)
        {
            if (!_isScreenCapture)
            {
                e.Handled = true;
                ClosePicker();
            }
            return;
        }
        e.Handled = true;
        string lineText = hit.Text.Trim();

        Localizer loc = Localizer.Instance;
        ContextMenu menu = CreateOverlayMenu();
        Brush textBrush = menu.Foreground;

        var copyLine = new MenuItem { Header = loc.Get("TextMode_CopyLine"), Foreground = textBrush };
        copyLine.Click += (_, _) =>
        {
            if (_isScreenCapture)
            {
                SelectedText = lineText;
                if (SelectedText.Length > 0) DialogResult = true;
            }
            else
            {
                SelectLineInTextBox(hit);
                _ = CopySelectionAsync();
            }
        };
        menu.Items.Add(copyLine);

        var copyCollapsed = new MenuItem { Header = loc.Get("TextMode_CopyCollapsed"), Foreground = textBrush };
        copyCollapsed.Click += (_, _) =>
        {
            string collapsed = TextModeSelector.CollapseExtraSpaces(lineText);
            if (_isScreenCapture)
            {
                SelectedText = collapsed;
                if (SelectedText.Length > 0) DialogResult = true;
            }
            else
            {
                SelectLineInTextBox(hit);
                _ = CopyTextAndReportAsync(collapsed);
            }
        };
        menu.Items.Add(copyCollapsed);

        string? url = TextModeSelector.TryExtractHttpUrl(lineText);
        if (url is not null)
        {
            menu.Items.Add(new Separator());
            var openLink = new MenuItem { Header = loc.Format("TextMode_OpenLink", url), Foreground = textBrush };
            openLink.Click += (_, _) =>
            {
                UrlToOpen = url;
                DialogResult = true;
            };
            menu.Items.Add(openLink);
        }

        menu.IsOpen = true;
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (_isScreenCapture)
            {
                SelectedText = "";
                UrlToOpen = null;
                DialogResult = false;
            }
            else
            {
                ClosePicker();
            }
            return;
        }

        if (_isScreenCapture || (Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control) return;

        if (e.Key == Key.C)
        {
            e.Handled = true;
            _ = CopySelectionAsync();
        }
        else if (e.Key == Key.A)
        {
            e.Handled = true;
            RecognizedTextBox.Focus();
            RecognizedTextBox.SelectAll();
        }
    }
}
