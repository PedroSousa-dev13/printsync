using System.Windows;
using System.Windows.Input;
using PrintSync.Services;

namespace PrintSync.Views;

/// <summary>
/// Full-desktop overlay that highlights the top-level window under the cursor.
/// Returns the selected window (enumeration is in z-order, so the first hit is the topmost).
/// </summary>
public partial class WindowPickOverlay : Window
{
    private readonly List<WindowInfo> _windows;
    private readonly int _vx = WindowCapture.VirtualScreenX;
    private readonly int _vy = WindowCapture.VirtualScreenY;
    private readonly int _vw = WindowCapture.VirtualScreenWidth;
    private readonly int _vh = WindowCapture.VirtualScreenHeight;
    private WindowInfo? _hovered;

    public WindowInfo? SelectedWindow { get; private set; }

    public WindowPickOverlay(List<WindowInfo> windows)
    {
        InitializeComponent();
        _windows = windows;

        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        Loaded += (_, _) =>
        {
            Activate();
            Focus();
        };
    }

    private void Root_MouseMove(object sender, MouseEventArgs e)
    {
        Point p = e.GetPosition(Root);
        double px = _vx + p.X * _vw / Math.Max(1, Root.ActualWidth);
        double py = _vy + p.Y * _vh / Math.Max(1, Root.ActualHeight);

        WindowInfo? hit = _windows.FirstOrDefault(w =>
            px >= w.Rect.Left && px < w.Rect.Right && py >= w.Rect.Top && py < w.Rect.Bottom);

        if (ReferenceEquals(hit, _hovered)) return;
        _hovered = hit;
        UpdateHighlight();
    }

    private void UpdateHighlight()
    {
        if (_hovered is null)
        {
            Highlight.Visibility = Visibility.Collapsed;
            TitleBadge.Visibility = Visibility.Collapsed;
            return;
        }

        var r = _hovered.Rect;
        double sx = Root.ActualWidth / Math.Max(1, _vw);
        double sy = Root.ActualHeight / Math.Max(1, _vh);
        double x = (r.Left - _vx) * sx;
        double y = (r.Top - _vy) * sy;
        double w = r.Width * sx;
        double h = r.Height * sy;

        Highlight.Visibility = Visibility.Visible;
        Highlight.Margin = new Thickness(x, y, 0, 0);
        Highlight.Width = Math.Max(1, w);
        Highlight.Height = Math.Max(1, h);

        TitleText.Text = $"{_hovered.Title}  ·  {r.Width} × {r.Height} px";
        TitleBadge.Visibility = Visibility.Visible;
        double badgeTop = y > 40 ? y - 38 : y + 8;
        double badgeLeft = Math.Clamp(x, 0, Math.Max(0, Root.ActualWidth - 540));
        TitleBadge.Margin = new Thickness(badgeLeft, badgeTop, 0, 0);
    }

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_hovered is null) return;
        SelectedWindow = _hovered;
        DialogResult = true;
    }

    private void Root_MouseRightButtonDown(object sender, MouseButtonEventArgs e) => Cancel();

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Cancel();
    }

    private void Cancel()
    {
        SelectedWindow = null;
        DialogResult = false;
    }
}
