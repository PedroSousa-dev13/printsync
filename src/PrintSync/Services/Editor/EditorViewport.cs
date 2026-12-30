using System.Drawing;

namespace PrintSync.Services.Editor;

/// <summary>
/// Pure zoom/pan viewport mapping image pixel coordinates to canvas (screen DIP) coordinates:
/// <c>screen = image * Scale + Offset</c>. Supports cursor-anchored zoom and Best Fit.
/// </summary>
public sealed class EditorViewport
{
    public const double MinScale = 0.05;   // 5%
    public const double MaxScale = 16.0;   // 1600%

    /// <summary>Exact zoom menu levels from Greenshot (25..600%).</summary>
    public static readonly double[] ZoomPresets = [0.25, 0.50, 0.66, 0.75, 1.00, 2.00, 3.00, 4.00, 6.00];

    private bool _fitToCanvas;
    public double Scale { get; private set; } = 1.0;
    public double OffsetX { get; private set; }
    public double OffsetY { get; private set; }
    public double CanvasWidth { get; private set; }
    public double CanvasHeight { get; private set; }
    public double ImageWidth { get; private set; }
    public double ImageHeight { get; private set; }

    public EditorViewport(double canvasWidth, double canvasHeight, double imageWidth, double imageHeight)
    {
        ComputeBestFit(canvasWidth, canvasHeight, imageWidth, imageHeight);
    }

    public static double ClampScale(double scale)
    {
        if (!double.IsFinite(scale) || scale <= 0) return 1.0;
        return Math.Clamp(scale, MinScale, MaxScale);
    }

    public double ComputeBestFit(double canvasWidth, double canvasHeight, double imageWidth, double imageHeight, double zoomFactor = 1.0, PointF? centerOn = null)
    {
        CanvasWidth = Math.Max(1.0, canvasWidth);
        CanvasHeight = Math.Max(1.0, canvasHeight);
        ImageWidth = Math.Max(1.0, imageWidth);
        ImageHeight = Math.Max(1.0, imageHeight);

        _fitToCanvas = zoomFactor == 1.0 && centerOn is null;
        double fit = Math.Min(CanvasWidth / ImageWidth, CanvasHeight / ImageHeight);
        if (!double.IsFinite(fit) || fit <= 0) fit = 1.0;
        Scale = ClampScale(fit * zoomFactor);

        if (centerOn is { } c)
        {
            OffsetX = CanvasWidth / 2.0 - c.X * Scale;
            OffsetY = CanvasHeight / 2.0 - c.Y * Scale;
        }
        else
        {
            OffsetX = (CanvasWidth - ImageWidth * Scale) / 2.0;
            OffsetY = (CanvasHeight - ImageHeight * Scale) / 2.0;
        }
        return Scale;
    }

    public PointF ImageToScreen(PointF imagePoint) =>
        new((float)(imagePoint.X * Scale + OffsetX), (float)(imagePoint.Y * Scale + OffsetY));

    public PointF ScreenToImage(PointF screenPoint) =>
        new((float)((screenPoint.X - OffsetX) / Scale), (float)((screenPoint.Y - OffsetY) / Scale));

    /// <summary>Sets zoom level while keeping the image point under <paramref name="screenAnchor"/> fixed on screen.</summary>
    public double ZoomAt(PointF screenAnchor, double newScale)
    {
        _fitToCanvas = false;
        PointF imageAnchor = ScreenToImage(screenAnchor);
        Scale = ClampScale(newScale);
        OffsetX = screenAnchor.X - imageAnchor.X * Scale;
        OffsetY = screenAnchor.Y - imageAnchor.Y * Scale;
        return Scale;
    }

    public double ZoomAtFactor(PointF screenAnchor, double factor) => ZoomAt(screenAnchor, Scale * factor);

    /// <summary>Zoom menu command: sets an absolute scale centered on the canvas (or a specific image point).</summary>
    public double ZoomTo(double newScale, PointF? centerOnImage = null)
    {
        if (centerOnImage is { } imageCenter)
        {
            _fitToCanvas = false;
            Scale = ClampScale(newScale);
            OffsetX = CanvasWidth / 2.0 - imageCenter.X * Scale;
            OffsetY = CanvasHeight / 2.0 - imageCenter.Y * Scale;
            return Scale;
        }

        var canvasCenter = new PointF((float)(CanvasWidth / 2.0), (float)(CanvasHeight / 2.0));
        return ZoomAt(canvasCenter, newScale);
    }

    public void PanBy(double dxScreen, double dyScreen)
    {
        _fitToCanvas = false;
        OffsetX += dxScreen;
        OffsetY += dyScreen;
    }

    public void UpdateImageSize(double imageWidth, double imageHeight)
    {
        ImageWidth = Math.Max(1.0, imageWidth);
        ImageHeight = Math.Max(1.0, imageHeight);
    }

    /// <summary>Refit after a tool bar or window resize, preserving manual zoom and pan once the user takes control.</summary>
    public void UpdateCanvasSize(double newCanvasWidth, double newCanvasHeight)
    {
        if (_fitToCanvas)
        {
            ComputeBestFit(newCanvasWidth, newCanvasHeight, ImageWidth, ImageHeight);
            return;
        }
        double oldW = CanvasWidth, oldH = CanvasHeight;
        if (oldW <= 0 || oldH <= 0)
        {
            CanvasWidth = Math.Max(1.0, newCanvasWidth);
            CanvasHeight = Math.Max(1.0, newCanvasHeight);
            return;
        }
        var centerImage = ScreenToImage(new PointF((float)(oldW / 2.0), (float)(oldH / 2.0)));
        CanvasWidth = Math.Max(1.0, newCanvasWidth);
        CanvasHeight = Math.Max(1.0, newCanvasHeight);
        OffsetX = CanvasWidth / 2.0 - centerImage.X * Scale;
        OffsetY = CanvasHeight / 2.0 - centerImage.Y * Scale;
    }
}
