using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using PrintSync.Services.Localization;
using Int32Rect = System.Windows.Int32Rect;

namespace PrintSync.Services;

/// <summary>
/// GDI screen capture helpers. Captures the whole virtual desktop so multi-monitor
/// layouts are covered by a single image and selections can be cropped from it.
/// </summary>
public static class ScreenCapture
{
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    public static Bitmap CaptureVirtualScreen()
    {
        int x = GetSystemMetrics(SmXVirtualScreen);
        int y = GetSystemMetrics(SmYVirtualScreen);
        int w = Math.Max(1, GetSystemMetrics(SmCxVirtualScreen));
        int h = Math.Max(1, GetSystemMetrics(SmCyVirtualScreen));

        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(x, y, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);
        return bmp;
    }

    /// <summary>Captures a specific rectangle of the physical screen in screen coordinates.</summary>
    public static Bitmap CaptureRegion(int x, int y, int width, int height)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(x, y, 0, 0, new Size(width, height), CopyPixelOperation.SourceCopy);
        return bmp;
    }

    /// <summary>Captures a screen rectangle and optionally draws the mouse cursor on it when inside.</summary>
    public static Bitmap CaptureRegion(int x, int y, int width, int height, bool captureCursor)
    {
        Bitmap bmp = CaptureRegion(x, y, width, height);
        if (captureCursor)
            Capture.CursorCapture.DrawCursorOnBitmap(bmp, new Rectangle(x, y, bmp.Width, bmp.Height));
        return bmp;
    }

    /// <summary>Encodes a bitmap as PNG with all ancillary metadata chunks stripped.</summary>
    public static byte[] ToPng(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return PngSanitizer.Strip(ms.ToArray());
    }

    /// <summary>Encodes a BitmapSource as PNG with all ancillary metadata chunks stripped.</summary>
    public static byte[] ToPng(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return PngSanitizer.Strip(ms.ToArray());
    }

    public static BitmapSource ToBitmapSource(Bitmap bmp)
    {
        var bytes = ToPng(bmp);
        return FromPng(bytes);
    }

    /// <summary>Loads PNG/JPG/BMP/GIF/TIFF via GDI+ and falls back to SkiaSharp for WebP and other formats.</summary>
    public static Bitmap LoadBitmapAnyFormat(string path)
    {
        try
        {
            return new Bitmap(path);
        }
        catch
        {
            using var sk = SkiaSharp.SKBitmap.Decode(path)
                ?? throw new InvalidDataException(Localizer.Instance.Format("Error_ImageUnsupportedOrCorrupt", path));
            using var img = SkiaSharp.SKImage.FromBitmap(sk);
            using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            using var ms = new MemoryStream(data.ToArray());
            using var decoded = new Bitmap(ms);
            return new Bitmap(decoded);
        }
    }

    public static BitmapSource FromPng(byte[] png)
    {
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = new MemoryStream(png);
        img.EndInit();
        img.Freeze();
        return img;
    }

    /// <summary>Crops a pixel rectangle from an already captured screenshot.</summary>
    public static Bitmap Crop(Bitmap source, Int32Rect rect)
    {
        rect = Clamp(source, rect);
        return source.Clone(new Rectangle(rect.X, rect.Y, rect.Width, rect.Height), source.PixelFormat);
    }

    public static Int32Rect Clamp(Bitmap source, Int32Rect rect)
    {
        int x = Math.Clamp(rect.X, 0, Math.Max(0, source.Width - 1));
        int y = Math.Clamp(rect.Y, 0, Math.Max(0, source.Height - 1));
        int w = Math.Clamp(rect.Width, 1, source.Width - x);
        int h = Math.Clamp(rect.Height, 1, source.Height - y);
        return new Int32Rect(x, y, w, h);
    }
}
