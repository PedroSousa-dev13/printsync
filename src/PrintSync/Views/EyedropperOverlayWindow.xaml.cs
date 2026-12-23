using System.Drawing;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using PrintSync.Services;
using PrintSync.Services.Capture;
using PrintSync.Services.Localization;
using Color = System.Drawing.Color;
using Point = System.Windows.Point;

namespace PrintSync.Views;

/// <summary>
/// Fullscreen frozen-screen color picker overlay with live pixel loupe. Left-click picks the exact
/// screen pixel color; Escape closes without changing the picker's previous color.
/// </summary>
public partial class EyedropperOverlayWindow : Window
{
    private readonly Bitmap _screenshot;
    private readonly BitmapSource _bitmapSource;
    private bool _finished;

    public Color? PickedColor { get; private set; }

    public EyedropperOverlayWindow()
    {
        InitializeComponent();
        _screenshot = ScreenCapture.CaptureVirtualScreen();
        _bitmapSource = ScreenCapture.ToBitmapSource(_screenshot);
        ScreenImage.Source = _bitmapSource;

        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        Magnifier.Attach(_bitmapSource, WindowCapture.VirtualScreenX, WindowCapture.VirtualScreenY);
        HintText.Text = Localizer.Instance.Get("ColorPicker_PipetteHint");

        MouseLeftButtonDown += OnPickClick;
        PreviewKeyDown += OnPreviewKeyDown;
        Closed += (_, _) =>
        {
            if (!_finished) DialogResult = false;
            _screenshot.Dispose();
        };
        Loaded += (_, _) =>
        {
            Activate();
            Focus();
            UpdateLoupe();
        };
        MouseMove += (_, _) => UpdateLoupe();
    }

    private void UpdateLoupe()
    {
        if (Root.ActualWidth < 1 || Root.ActualHeight < 1) return;
        Point dip = GetMousePositionRelativeToRoot();
        PointF cursorPx = ScreenPixelPosition();
        Magnifier.Visibility = Visibility.Visible;
        Magnifier.UpdateMagnifier(cursorPx, 0, 0);

        double mw = Magnifier.ActualWidth > 1 ? Magnifier.ActualWidth : Magnifier.Width;
        double mh = Magnifier.ActualHeight > 1 ? Magnifier.ActualHeight : Magnifier.Height;
        var pos = MagnifierPlacement.ComputePosition(
            new PointF((float)dip.X, (float)dip.Y),
            new System.Drawing.SizeF((float)mw, (float)mh),
            new System.Drawing.SizeF((float)Root.ActualWidth, (float)Root.ActualHeight));
        Magnifier.Margin = new Thickness(pos.X, pos.Y, 0, 0);
    }

    private Point GetMousePositionRelativeToRoot()
    {
        var pt = System.Windows.Input.Mouse.GetPosition(Root);
        return pt;
    }

    private static PointF ScreenPixelPosition()
    {
        var pos = System.Windows.Forms.Cursor.Position; // physical screen pixels
        return new PointF(pos.X - WindowCapture.VirtualScreenX, pos.Y - WindowCapture.VirtualScreenY);
    }

    private void OnPickClick(object sender, MouseButtonEventArgs e)
    {
        PointF px = ScreenPixelPosition();
        int x = Math.Clamp((int)Math.Round(px.X), 0, _screenshot.Width - 1);
        int y = Math.Clamp((int)Math.Round(px.Y), 0, _screenshot.Height - 1);
        Color c = _screenshot.GetPixel(x, y);
        PickedColor = Color.FromArgb(255, c.R, c.G, c.B);
        _finished = true;
        DialogResult = true;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _finished = true;
            DialogResult = false;
        }
    }
}
