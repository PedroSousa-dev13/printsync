using System.Windows;
using System.Windows.Input;
using PrintSync.Services;
using PrintSync.Services.Capture;
using Drawing = System.Drawing;

namespace PrintSync.Views;

/// <summary>
/// Full-desktop overlay that highlights the top-level window under the cursor.
/// Returns the selected window (enumeration is in z-order, so the first hit is the topmost),
/// or an exact UI Automation control rectangle when M19.4 snapping is enabled and active.
/// </summary>
public partial class WindowPickOverlay : Window
{
    private readonly List<WindowInfo> _windows;
    private readonly int _vx = WindowCapture.VirtualScreenX;
    private readonly int _vy = WindowCapture.VirtualScreenY;
    private readonly int _vw = WindowCapture.VirtualScreenWidth;
    private readonly int _vh = WindowCapture.VirtualScreenHeight;
    private readonly bool _snappingEnabled;
    private readonly UiAutomationSnapService? _snapService;
    private readonly bool _ownsSnapService;
    private WindowInfo? _hovered;
    private UiSnapResult? _snap;
    private double _lastPx;
    private double _lastPy;

    public WindowInfo? SelectedWindow { get; private set; }
    public Drawing.Rectangle? SelectedRect { get; private set; }

    public WindowPickOverlay(
        List<WindowInfo> windows,
        AppSettings? settings = null,
        UiAutomationSnapService? snapService = null)
    {
        InitializeComponent();
        _windows = windows;
        _snappingEnabled = settings?.UiSnappingEnabled == true;
        if (_snappingEnabled)
        {
            _ownsSnapService = snapService is null;
            _snapService = snapService ?? new UiAutomationSnapService(
                () => settings?.UiAutomationExcludedProcesses ?? [],
                settingsProvider: () => settings);
            Closed += (_, _) => { if (_ownsSnapService) _snapService.Dispose(); };
        }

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
        _lastPx = px;
        _lastPy = py;

        WindowInfo? hit = _windows.FirstOrDefault(w =>
            px >= w.Rect.Left && px < w.Rect.Right && py >= w.Rect.Top && py < w.Rect.Bottom);

        bool windowChanged = !ReferenceEquals(hit, _hovered);
        if (windowChanged)
        {
            _hovered = hit;
            _snap = null;
            UpdateHighlight();
        }

        if (_snappingEnabled && _snapService is not null)
            _snapService.RequestSnap(px, py, result =>
            {
                _snap = result;
                UpdateHighlight();
            });
    }

    private void UpdateHighlight()
    {
        if (_hovered is null)
        {
            Highlight.Visibility = Visibility.Collapsed;
            TitleBadge.Visibility = Visibility.Collapsed;
            SnapHighlight.Visibility = Visibility.Collapsed;
            SnapBadge.Visibility = Visibility.Collapsed;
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

        if (_snap is { IsValid: true } snap)
        {
            var sr = snap.Bounds;
            double sx0 = (sr.Left - _vx) * sx;
            double sy0 = (sr.Top - _vy) * sy;
            SnapHighlight.Visibility = Visibility.Visible;
            SnapHighlight.Margin = new Thickness(sx0, sy0, 0, 0);
            SnapHighlight.Width = Math.Max(1, sr.Width * sx);
            SnapHighlight.Height = Math.Max(1, sr.Height * sy);

            string type = snap.ControlType.Replace("ControlType.", "");
            SnapText.Text = $"{type}: {snap.Name}  ·  {sr.Width} × {sr.Height} px";
            SnapBadge.Visibility = Visibility.Visible;
            double snapBadgeTop = sy0 + sr.Height * sy + 8;
            if (snapBadgeTop + 34 > Root.ActualHeight) snapBadgeTop = Math.Max(0, sy0 - 34);
            SnapBadge.Margin = new Thickness(Math.Clamp(sx0, 0, Math.Max(0, Root.ActualWidth - 540)), snapBadgeTop, 0, 0);
        }
        else
        {
            SnapHighlight.Visibility = Visibility.Collapsed;
            SnapBadge.Visibility = Visibility.Collapsed;
        }
    }

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_snap is { IsValid: true } snap)
        {
            SelectedRect = snap.Bounds;
            SelectedWindow = _hovered;
            DialogResult = true;
            return;
        }
        if (_hovered is null) return;
        SelectedWindow = _hovered;
        DialogResult = true;
    }

    private void Root_MouseRightButtonDown(object sender, MouseButtonEventArgs e) => Cancel();

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Cancel();
        else if (e.Key == Key.Up && _snap is not null)
        {
            // Climb one level: fall back to the containing window rectangle.
            _snap = null;
            UpdateHighlight();
        }
        else if (e.Key == Key.Down && _snappingEnabled && _snapService is not null)
        {
            _snapService.RequestSnap(_lastPx, _lastPy, result =>
            {
                _snap = result;
                UpdateHighlight();
            });
        }
    }

    private void Cancel()
    {
        SelectedWindow = null;
        SelectedRect = null;
        DialogResult = false;
    }
}
