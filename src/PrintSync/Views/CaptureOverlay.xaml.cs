using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace PrintSync.Views;

/// <summary>
/// Full-desktop overlay that freezes the captured screenshot and lets the user drag a
/// selection rectangle. Returns the selection in screenshot pixel coordinates.
/// </summary>
public partial class CaptureOverlay : Window
{
    private readonly BitmapSource _screenshot;
    private Point _start;
    private Rect _selection;
    private bool _dragging;

    public Int32Rect? SelectedPixelRect { get; private set; }

    public CaptureOverlay(BitmapSource screenshot)
    {
        InitializeComponent();
        _screenshot = screenshot;

        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        DimImage.Source = screenshot;
        BrightImage.Source = screenshot;
        Loaded += (_, _) =>
        {
            Activate();
            Focus();
        };
    }

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _start = ClampPoint(e.GetPosition(Root));
        _dragging = true;
        Root.CaptureMouse();
        UpdateSelection(new Rect(_start, _start));
    }

    private void Root_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        UpdateSelection(new Rect(_start, ClampPoint(e.GetPosition(Root))));
    }

    private void Root_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        Root.ReleaseMouseCapture();

        if (_selection.Width < 4 || _selection.Height < 4)
        {
            Cancel();
            return;
        }

        // Convert overlay DIPs to screenshot pixels (uses the image-to-overlay ratio so
        // mixed DPI setups map 1:1 to the frozen screenshot).
        double sx = _screenshot.PixelWidth / Math.Max(1, Root.ActualWidth);
        double sy = _screenshot.PixelHeight / Math.Max(1, Root.ActualHeight);

        int px = (int)Math.Round(_selection.X * sx);
        int py = (int)Math.Round(_selection.Y * sy);
        int pw = (int)Math.Round(_selection.Width * sx);
        int ph = (int)Math.Round(_selection.Height * sy);

        px = Math.Clamp(px, 0, _screenshot.PixelWidth - 1);
        py = Math.Clamp(py, 0, _screenshot.PixelHeight - 1);
        pw = Math.Clamp(pw, 1, _screenshot.PixelWidth - px);
        ph = Math.Clamp(ph, 1, _screenshot.PixelHeight - py);

        SelectedPixelRect = new Int32Rect(px, py, pw, ph);
        DialogResult = true;
    }

    private void Root_MouseRightButtonDown(object sender, MouseButtonEventArgs e) => Cancel();

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Cancel();
    }

    private void Cancel()
    {
        _dragging = false;
        SelectedPixelRect = null;
        DialogResult = false;
    }

    private Point ClampPoint(Point p) => new(
        Math.Clamp(p.X, 0, Root.ActualWidth),
        Math.Clamp(p.Y, 0, Root.ActualHeight));

    private void UpdateSelection(Rect rect)
    {
        _selection = rect;
        SelectionClip.Rect = rect;

        SelectionBorder.Visibility = Visibility.Visible;
        SelectionBorder.Margin = new Thickness(rect.X, rect.Y, 0, 0);
        SelectionBorder.Width = rect.Width;
        SelectionBorder.Height = rect.Height;

        double sx = _screenshot.PixelWidth / Math.Max(1, Root.ActualWidth);
        double sy = _screenshot.PixelHeight / Math.Max(1, Root.ActualHeight);
        SizeText.Text = $"{(int)Math.Round(rect.Width * sx)} × {(int)Math.Round(rect.Height * sy)} px";

        SizeBadge.Visibility = Visibility.Visible;
        double badgeTop = rect.Y > 40 ? rect.Y - 38 : rect.Y + 8;
        SizeBadge.Margin = new Thickness(rect.X, badgeTop, 0, 0);
    }
}
