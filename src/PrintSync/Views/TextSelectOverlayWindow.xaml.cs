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
using PrintSync.Services.Ocr;
using PointF = System.Drawing.PointF;
using SizeF = System.Drawing.SizeF;

namespace PrintSync.Views;

/// <summary>
/// Full-screen frozen capture overlay for Text mode: OCR line boxes are highlighted on hover,
/// a single click copies that line, dragging selects all lines whose center lies inside the rectangle,
/// and right-click offers copy/collapsed-copy/open-link actions. Includes the pixel magnifier.
/// </summary>
public partial class TextSelectOverlayWindow : Window
{
    private sealed class BlockShape
    {
        public required OcrBlock Block { get; init; }
        public required System.Windows.Shapes.Rectangle Shape { get; init; }
    }

    private static readonly Brush NormalFill = Frozen(new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x1F, 0xE8, 0xD8, 0xA6)));
    private static readonly Brush NormalStroke = Frozen(new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x40, 0xE8, 0xD8, 0xA6)));
    private static readonly Brush HoverFill = Frozen(new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x4D, 0xE8, 0xD8, 0xA6)));
    private static readonly Brush HoverStroke = Frozen(new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE8, 0xD8, 0xA6)));
    private static readonly Brush SelectedFill = Frozen(new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x66, 0xE8, 0xD8, 0xA6)));

    private const double CropHeaderHeight = 40;
    private const double CropFrameBorder = 1;

    private readonly IReadOnlyList<OcrBlock> _blocks;
    private readonly bool _isScreenCapture;
    private readonly List<BlockShape> _shapes = [];
    private readonly double _imgWidth;
    private readonly double _imgHeight;
    private OcrBlock? _hovered;
    private Point _lastDip;
    private Point _downDip;
    private Point _dragStartImg;
    private bool _leftDown;
    private bool _dragging;
    private OcrBlock? _downBlock;
    private string _rightClickedText = "";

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
        _blocks = blocks.Where(b => b is not null && !string.IsNullOrWhiteSpace(b.Text) && b.Width > 0 && b.Height > 0).ToList();
        BackgroundImage.Source = screenshot;
        if (owner is not null) Owner = owner;

        if (isScreenCapture)
        {
            Frame.BorderThickness = new Thickness(0);
            Header.Visibility = Visibility.Collapsed;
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
            HintBanner.Visibility = Visibility.Collapsed;
            Magnifier.Attach(screenshot, 0, 0);

            Rect workArea = GetWorkArea(owner);
            double maxWidth = Math.Max(1, workArea.Width - 64 - CropFrameBorder * 2);
            double maxHeight = Math.Max(1, workArea.Height - 64 - CropHeaderHeight - CropFrameBorder * 2);
            double fit = Math.Min(maxWidth / Math.Max(1, _imgWidth), maxHeight / Math.Max(1, _imgHeight));
            double scale = Math.Clamp(fit, 0.05, 3.0);
            double scaledWidth = Math.Max(1, Math.Round(_imgWidth * scale));
            double scaledHeight = Math.Max(1, Math.Round(_imgHeight * scale));
            Width = scaledWidth + CropFrameBorder * 2;
            Height = CropHeaderHeight + scaledHeight + CropFrameBorder * 2;

            double centerX = owner is not null ? owner.Left + owner.ActualWidth / 2 : workArea.Left + workArea.Width / 2;
            double centerY = owner is not null ? owner.Top + owner.ActualHeight / 2 : workArea.Top + workArea.Height / 2;
            Left = Math.Clamp(centerX - Width / 2, workArea.Left + 12, Math.Max(workArea.Left + 12, workArea.Right - Width - 12));
            Top = Math.Clamp(centerY - Height / 2, workArea.Top + 12, Math.Max(workArea.Top + 12, workArea.Bottom - Height - 12));
        }

        Loaded += (_, _) =>
        {
            RenderBlocks();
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

    private (double X, double Y) DipToImage(Point p) => (
        p.X * _imgWidth / Math.Max(1, Root.ActualWidth),
        p.Y * _imgHeight / Math.Max(1, Root.ActualHeight));

    private (double X, double Y, double W, double H) ImageRectToDip(OcrBlock b)
    {
        double sx = Root.ActualWidth / Math.Max(1, _imgWidth);
        double sy = Root.ActualHeight / Math.Max(1, _imgHeight);
        return (b.X * sx, b.Y * sy, Math.Max(2, b.Width * sx), Math.Max(2, b.Height * sy));
    }

    private void RenderBlocks()
    {
        BoxCanvas.Children.Clear();
        _shapes.Clear();
        if (Root.ActualWidth < 1 || Root.ActualHeight < 1) return;
        foreach (OcrBlock block in _blocks)
        {
            (double x, double y, double w, double h) = ImageRectToDip(block);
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
            _shapes.Add(new BlockShape { Block = block, Shape = rect });
        }
        ApplyVisualStates();
    }

    private void ApplyVisualStates()
    {
        HashSet<OcrBlock>? selected = null;
        if (_dragging)
        {
            (double ix, double iy) = DipToImage(_lastDip);
            selected = TextModeSelector.SelectByRectangle(_blocks, _dragStartImg.X, _dragStartImg.Y, ix, iy).ToHashSet();
        }
        foreach (BlockShape entry in _shapes)
        {
            bool isSelected = selected is not null && selected.Contains(entry.Block);
            bool isHovered = ReferenceEquals(entry.Block, _hovered);
            entry.Shape.Fill = isSelected ? SelectedFill : isHovered ? HoverFill : NormalFill;
            entry.Shape.Stroke = isSelected || isHovered ? HoverStroke : NormalStroke;
            entry.Shape.StrokeThickness = isSelected || isHovered ? 2 : 1;
        }
    }

    private void UpdateMagnifier()
    {
        if (Root.ActualWidth < 1 || Root.ActualHeight < 1) return;
        (double ix, double iy) = DipToImage(_lastDip);
        Magnifier.Visibility = Visibility.Visible;
        Magnifier.UpdateMagnifier(new PointF((float)ix, (float)iy), 0, 0);
        double mw = Magnifier.ActualWidth > 1 ? Magnifier.ActualWidth : Magnifier.Width;
        double mh = Magnifier.ActualHeight > 1 ? Magnifier.ActualHeight : Magnifier.Height;
        var pos = MagnifierPlacement.ComputePosition(
            new PointF((float)_lastDip.X, (float)_lastDip.Y),
            new SizeF((float)mw, (float)mh),
            new SizeF((float)Root.ActualWidth, (float)Root.ActualHeight));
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
        _lastDip = e.GetPosition(Root);
        (double ix, double iy) = DipToImage(_lastDip);

        if (_leftDown && e.LeftButton == MouseButtonState.Pressed)
        {
            if (!_dragging && (Math.Abs(_lastDip.X - _downDip.X) > 5 || Math.Abs(_lastDip.Y - _downDip.Y) > 5))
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

        OcrBlock? hit = TextModeSelector.FindBlockAt(_blocks, ix, iy);
        if (!ReferenceEquals(hit, _hovered))
        {
            _hovered = hit;
            ApplyVisualStates();
        }
        UpdateMagnifier();
    }

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _downDip = e.GetPosition(Root);
        _lastDip = _downDip;
        (double ix, double iy) = DipToImage(_downDip);
        _dragStartImg = new Point(ix, iy);
        _downBlock = TextModeSelector.FindBlockAt(_blocks, ix, iy);
        _leftDown = true;
        _dragging = false;
    }

    private void Root_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_leftDown) return;
        _leftDown = false;
        _lastDip = e.GetPosition(Root);
        (double ix, double iy) = DipToImage(_lastDip);

        if (_dragging)
        {
            _dragging = false;
            SelectionRect.Visibility = Visibility.Collapsed;
            List<OcrBlock> selected = TextModeSelector.SelectByRectangle(_blocks, _dragStartImg.X, _dragStartImg.Y, ix, iy);
            _hovered = null;
            ApplyVisualStates();
            if (selected.Count == 0) return;
            string text = TextModeSelector.BuildText(selected);
            if (string.IsNullOrWhiteSpace(text)) return;
            SelectedText = text;
            DialogResult = true;
            return;
        }

        OcrBlock? clicked = _downBlock ?? TextModeSelector.FindBlockAt(_blocks, ix, iy);
        if (clicked is null) return;
        SelectedText = clicked.Text.Trim();
        if (SelectedText.Length == 0) return;
        DialogResult = true;
    }

    private void Root_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        _lastDip = e.GetPosition(Root);
        (double ix, double iy) = DipToImage(_lastDip);
        OcrBlock? hit = TextModeSelector.FindBlockAt(_blocks, ix, iy);
        if (hit is null)
        {
            if (!_isScreenCapture)
            {
                e.Handled = true;
                SelectedText = "";
                UrlToOpen = null;
                DialogResult = false;
            }
            return;
        }
        e.Handled = true;
        _rightClickedText = hit.Text.Trim();

        var loc = Localizer.Instance;
        var menu = new ContextMenu
        {
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x16, 0x19, 0x22)),
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF2, 0xF1, 0xEC)),
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2E, 0x34, 0x42)),
            BorderThickness = new Thickness(1),
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
            FontSize = 12,
            Placement = PlacementMode.MousePoint
        };
        Brush textBrush = menu.Foreground;

        var copyLine = new MenuItem { Header = loc.Get("TextMode_CopyLine"), Foreground = textBrush };
        copyLine.Click += (_, _) =>
        {
            SelectedText = _rightClickedText;
            if (SelectedText.Length > 0) DialogResult = true;
        };
        menu.Items.Add(copyLine);

        var copyCollapsed = new MenuItem { Header = loc.Get("TextMode_CopyCollapsed"), Foreground = textBrush };
        copyCollapsed.Click += (_, _) =>
        {
            SelectedText = TextModeSelector.CollapseExtraSpaces(_rightClickedText);
            if (SelectedText.Length > 0) DialogResult = true;
        };
        menu.Items.Add(copyCollapsed);

        string? url = TextModeSelector.TryExtractHttpUrl(_rightClickedText);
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
            SelectedText = "";
            UrlToOpen = null;
            DialogResult = false;
        }
    }
}
