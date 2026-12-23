using System.Drawing;
using Color = System.Windows.Media.Color;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PrintSync.Services.Capture;

namespace PrintSync.Controls;

/// <summary>
/// Reusable pixel magnifier loupe (~19x15 px neighborhood) with pixel buffer copied once at attach time
/// for O(1) color reads per mouse move (no per-frame CopyPixels). Displays physical screen X/Y,
/// selection W×H and center pixel HEX color.
/// </summary>
public partial class PixelMagnifierControl : UserControl
{
    public const int NeighborhoodWidth = 19;
    public const int NeighborhoodHeight = 15;
    public const int ZoomFactor = 12;

    private byte[]? _bgra;
    private int _stride;
    private int _pixelWidth;
    private int _pixelHeight;
    private int _originScreenX;
    private int _originScreenY;
    private WriteableBitmap? _loupe;
    private byte[]? _loupeBuffer;
    private int _lastPx = -1;
    private int _lastPy = -1;
    private int _lastSelW = -1;
    private int _lastSelH = -1;

    public PixelMagnifierControl()
    {
        InitializeComponent();
        RenderOptions.SetBitmapScalingMode(PixelImage, BitmapScalingMode.NearestNeighbor);
    }

    public void Attach(BitmapSource screenshot, int originScreenX, int originScreenY)
    {
        BitmapSource bgra = screenshot.Format == PixelFormats.Bgra32
            ? screenshot
            : new FormatConvertedBitmap(screenshot, PixelFormats.Bgra32, null, 0);

        _pixelWidth = bgra.PixelWidth;
        _pixelHeight = bgra.PixelHeight;
        _stride = _pixelWidth * 4;
        _bgra = new byte[_stride * _pixelHeight];
        bgra.CopyPixels(_bgra, _stride, 0);
        _originScreenX = originScreenX;
        _originScreenY = originScreenY;

        _loupe = new WriteableBitmap(NeighborhoodWidth, NeighborhoodHeight, 96, 96, PixelFormats.Bgra32, null);
        _loupeBuffer = new byte[NeighborhoodWidth * NeighborhoodHeight * 4];
        PixelImage.Source = _loupe;
        InvalidateCache();
    }

    public void InvalidateCache()
    {
        _lastPx = _lastPy = -1;
        _lastSelW = _lastSelH = -1;
    }

    /// <summary>Updates loupe contents and labels for a cursor position in screenshot pixel coordinates.</summary>
    public void UpdateMagnifier(PointF cursorPixel, int selectionPixelWidth, int selectionPixelHeight)
    {
        if (_bgra is null || _loupe is null || _loupeBuffer is null) return;

        int px = Math.Clamp((int)Math.Round(cursorPixel.X), 0, _pixelWidth - 1);
        int py = Math.Clamp((int)Math.Round(cursorPixel.Y), 0, _pixelHeight - 1);
        if (px == _lastPx && py == _lastPy && selectionPixelWidth == _lastSelW && selectionPixelHeight == _lastSelH)
            return;

        _lastPx = px;
        _lastPy = py;
        _lastSelW = selectionPixelWidth;
        _lastSelH = selectionPixelHeight;

        var (x0, y0, crossX, crossY) =
            MagnifierPlacement.NeighborhoodOrigin(px, py, _pixelWidth, _pixelHeight, NeighborhoodWidth, NeighborhoodHeight);

        int wStride = NeighborhoodWidth * 4;
        for (int row = 0; row < NeighborhoodHeight; row++)
        {
            int sy = y0 + row;
            for (int col = 0; col < NeighborhoodWidth; col++)
            {
                int sx = x0 + col;
                int dst = row * wStride + col * 4;
                if (sx >= 0 && sx < _pixelWidth && sy >= 0 && sy < _pixelHeight)
                {
                    int src = sy * _stride + sx * 4;
                    _loupeBuffer[dst] = _bgra[src];
                    _loupeBuffer[dst + 1] = _bgra[src + 1];
                    _loupeBuffer[dst + 2] = _bgra[src + 2];
                    _loupeBuffer[dst + 3] = 255;
                }
                else
                {
                    _loupeBuffer[dst] = 0x24;
                    _loupeBuffer[dst + 1] = 0x1D;
                    _loupeBuffer[dst + 2] = 0x1A;
                    _loupeBuffer[dst + 3] = 255;
                }
            }
        }

        _loupe.WritePixels(new System.Windows.Int32Rect(0, 0, NeighborhoodWidth, NeighborhoodHeight),
            _loupeBuffer, wStride, 0);

        // Crosshair square centered on exact cursor pixel inside the fixed 228x180 loupe (19*12 x 15*12).
        double scale = ZoomFactor;
        CrosshairBorder.Width = scale;
        CrosshairBorder.Height = scale;
        CrosshairBorder.Margin = new System.Windows.Thickness(crossX * scale, crossY * scale, 0, 0);

        int centerIdx = py * _stride + px * 4;
        byte b = _bgra[centerIdx];
        byte g = _bgra[centerIdx + 1];
        byte r = _bgra[centerIdx + 2];
        string hex = $"#{r:X2}{g:X2}{b:X2}";

        PosText.Text = $"X: {_originScreenX + px},  Y: {_originScreenY + py}";
        SizeText.Text = $"{selectionPixelWidth} × {selectionPixelHeight} px";
        ColorText.Text = hex;
        ColorSwatch.Background = new SolidColorBrush(Color.FromRgb(r, g, b));
    }
}
