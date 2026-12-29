using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PrintSync.Services.Ocr;
using Point = System.Windows.Point;
using Rectangle = System.Drawing.Rectangle;

namespace PrintSync.Views;

/// <summary>
/// Modal overlay that displays a capture and lets the user drag a rectangle over the area
/// whose text should be extracted. Esc or right-click cancels. Coordinates are returned in
/// original image pixels via <see cref="SelectedRect"/>.
/// </summary>
public partial class TextAreaSelectWindow : Window
{
    private const double HeaderHeight = 40;
    private const double FrameBorder = 1;
    private const double MinWindowWidth = 360;
    private const double MinScale = 0.05;
    private const double MaxScale = 3.0;

    private readonly int _imgWidth;
    private readonly int _imgHeight;
    private Point _start;
    private Point _last;
    private bool _dragging;

    public Rectangle? SelectedRect { get; private set; }

    public TextAreaSelectWindow(BitmapSource image, Window? owner = null)
    {
        InitializeComponent();
        ArgumentNullException.ThrowIfNull(image);
        _imgWidth = Math.Max(1, image.PixelWidth);
        _imgHeight = Math.Max(1, image.PixelHeight);
        BackgroundImage.Source = image;
        if (owner is not null) Owner = owner;

        Rect workArea = GetWorkArea(owner);
        double maxWidth = Math.Max(1, workArea.Width - 64);
        double maxHeight = Math.Max(1, workArea.Height - 104 - HeaderHeight);
        double fit = Math.Min(maxWidth / _imgWidth, maxHeight / _imgHeight);
        double scale = Math.Clamp(fit, MinScale, MaxScale);
        double scaledWidth = Math.Max(1, Math.Round(_imgWidth * scale));
        double scaledHeight = Math.Max(1, Math.Round(_imgHeight * scale));

        ImageHost.Width = scaledWidth;
        ImageHost.Height = scaledHeight;
        Width = Math.Max(MinWindowWidth, scaledWidth) + FrameBorder * 2;
        Height = HeaderHeight + scaledHeight + FrameBorder * 2;

        Left = Math.Clamp(
            workArea.Left + (workArea.Width - Width) / 2,
            workArea.Left,
            Math.Max(workArea.Left, workArea.Right - Width));
        Top = Math.Clamp(
            workArea.Top + (workArea.Height - Height) / 2,
            workArea.Top,
            Math.Max(workArea.Top, workArea.Bottom - Height));

        Loaded += (_, _) =>
        {
            Activate();
            Focus();
            Keyboard.Focus(this);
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

    private static Point ClampToHost(Point p, FrameworkElement host) => new(
        Math.Clamp(p.X, 0, Math.Max(0, host.ActualWidth)),
        Math.Clamp(p.Y, 0, Math.Max(0, host.ActualHeight)));

    private void UpdateSelectionVisual()
    {
        double x = Math.Min(_start.X, _last.X);
        double y = Math.Min(_start.Y, _last.Y);
        SelectionRect.Visibility = Visibility.Visible;
        SelectionRect.Margin = new Thickness(x, y, 0, 0);
        SelectionRect.Width = Math.Max(1, Math.Abs(_last.X - _start.X));
        SelectionRect.Height = Math.Max(1, Math.Abs(_last.Y - _start.Y));
    }

    private void ImageHost_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _start = ClampToHost(e.GetPosition(ImageHost), ImageHost);
        _last = _start;
        _dragging = true;
        ImageHost.CaptureMouse();
        UpdateSelectionVisual();
        e.Handled = true;
    }

    private void ImageHost_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            FinishSelection();
            return;
        }
        _last = ClampToHost(e.GetPosition(ImageHost), ImageHost);
        UpdateSelectionVisual();
    }

    private void ImageHost_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _last = ClampToHost(e.GetPosition(ImageHost), ImageHost);
        FinishSelection();
        e.Handled = true;
    }

    private void FinishSelection()
    {
        _dragging = false;
        if (ImageHost.IsMouseCaptured) ImageHost.ReleaseMouseCapture();

        Rectangle? rect = TextAreaSelection.FromDisplayRect(
            _start.X, _start.Y, _last.X, _last.Y,
            ImageHost.ActualWidth, ImageHost.ActualHeight,
            _imgWidth, _imgHeight);
        if (rect is null)
        {
            SelectionRect.Visibility = Visibility.Collapsed;
            return;
        }

        SelectedRect = rect;
        DialogResult = true;
    }

    private void ImageHost_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Cancel();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Cancel();
    }

    private void Cancel()
    {
        _dragging = false;
        if (ImageHost.IsMouseCaptured) ImageHost.ReleaseMouseCapture();
        SelectedRect = null;
        DialogResult = false;
    }
}
