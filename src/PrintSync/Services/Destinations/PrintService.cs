using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;
using PrintSync.Services.Localization;
using PrintSync.Services.Logging;
using PrintSync.Views;

namespace PrintSync.Services.Destinations;

public sealed record PrintOptions
{
    public string PrinterName { get; init; } = "";
    public bool AllowRotate { get; init; }
    public bool AllowEnlarge { get; init; }
    public bool AllowShrink { get; init; } = true;
    public bool Center { get; init; } = true;
    public bool Invert { get; init; }
    public bool Grayscale { get; init; }
    public bool Monochrome { get; init; }
    public int MonochromeThreshold { get; init; } = 127;
    public bool Footer { get; init; } = true;
    public string FooterPattern { get; init; } = "{date:D} {date:T} - {title}";
}

public sealed record PrintLayoutResult(RectangleF ImageBounds, RectangleF FooterBounds, bool RotateImage, float Scale);

/// <summary>Pure page-fit calculation in printer graphics units.</summary>
public static class PrintLayoutCalculator
{
    public const float FooterHeight = 24f;

    public static PrintLayoutResult Compute(int imageWidth, int imageHeight, RectangleF pageBounds, PrintOptions options)
    {
        if (imageWidth <= 0 || imageHeight <= 0) throw new ArgumentOutOfRangeException(nameof(imageWidth));
        if (pageBounds.Width <= 0 || pageBounds.Height <= 0) throw new ArgumentOutOfRangeException(nameof(pageBounds));

        float footerHeight = options.Footer ? Math.Min(FooterHeight, pageBounds.Height) : 0f;
        var imageArea = new RectangleF(pageBounds.X, pageBounds.Y, pageBounds.Width, Math.Max(1f, pageBounds.Height - footerHeight));
        float normalScale = GetScale(imageWidth, imageHeight, imageArea, options);
        float rotatedScale = options.AllowRotate ? GetScale(imageHeight, imageWidth, imageArea, options) : float.NegativeInfinity;
        bool rotate = options.AllowRotate && rotatedScale > normalScale;
        int width = rotate ? imageHeight : imageWidth;
        int height = rotate ? imageWidth : imageHeight;
        float scale = rotate ? rotatedScale : normalScale;
        float destWidth = width * scale;
        float destHeight = height * scale;
        float x = options.Center ? imageArea.X + (imageArea.Width - destWidth) / 2f : imageArea.X;
        float y = options.Center ? imageArea.Y + (imageArea.Height - destHeight) / 2f : imageArea.Y;
        var imageBounds = new RectangleF(x, y, destWidth, destHeight);
        var footerBounds = options.Footer
            ? new RectangleF(pageBounds.X, pageBounds.Bottom - footerHeight, pageBounds.Width, footerHeight)
            : RectangleF.Empty;
        return new PrintLayoutResult(imageBounds, footerBounds, rotate, scale);
    }

    private static float GetScale(int width, int height, RectangleF area, PrintOptions options)
    {
        float scale = Math.Min(area.Width / width, area.Height / height);
        if (!options.AllowEnlarge && scale > 1f) scale = 1f;
        if (!options.AllowShrink && scale < 1f) scale = 1f;
        return scale;
    }
}

public static class PrintService
{
    public static Task<DestinationResult> PrintAsync(ExportContext context, Window? owner, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (context.PngBytes.Length == 0) return Task.FromResult(DestinationResult.Fail("print", Localizer.Instance.Get("Print_NoImage")));

        AppSettings settings = context.Settings;
        PrintOptions options = FromSettings(settings);
        if (settings.PrintPromptOptions)
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var dialog = new PrintOptionsWindow(options) { Owner = owner };
                if (dialog.ShowDialog() != true)
                    return Task.FromResult(DestinationResult.Cancel("print", Localizer.Instance.Get("Dest_Cancelled")));

                options = dialog.Options;
                ApplyToSettings(options, settings);
                settings.PrintPromptOptions = !dialog.DontAskAgain;
                try { settings.Save(); }
                catch (Exception ex) { AppLog.Warn("Failed to save print options: " + ex.Message); }

                using PrintDocument previewDocument = CreateDocument(context, options);
                if (dialog.PreviewRequested)
                {
                    bool printedDuringPreview = ShowPreview(previewDocument, owner);
                    if (printedDuringPreview)
                        return Task.FromResult(DestinationResult.Ok("print", Localizer.Instance.Get("Print_Completed")));
                    continue;
                }

                cancellationToken.ThrowIfCancellationRequested();
                previewDocument.Print();
                return Task.FromResult(DestinationResult.Ok("print", Localizer.Instance.Get("Print_Completed")));
            }
        }

        options = FromSettings(settings);
        using (PrintDocument document = CreateDocument(context, options)) document.Print();
        return Task.FromResult(DestinationResult.Ok("print", Localizer.Instance.Get("Print_Completed")));
    }

    private static PrintOptions FromSettings(AppSettings settings) => new()
    {
        PrinterName = settings.PrintPrinterName,
        AllowRotate = settings.PrintAllowRotate,
        AllowEnlarge = settings.PrintAllowEnlarge,
        AllowShrink = settings.PrintAllowShrink,
        Center = settings.PrintCenter,
        Invert = settings.PrintInvert,
        Grayscale = settings.PrintGrayscale,
        Monochrome = settings.PrintMonochrome,
        MonochromeThreshold = settings.PrintMonochromeThreshold,
        Footer = settings.PrintFooter,
        FooterPattern = settings.PrintFooterPattern
    };

    private static void ApplyToSettings(PrintOptions options, AppSettings settings)
    {
        settings.PrintPrinterName = options.PrinterName;
        settings.PrintAllowRotate = options.AllowRotate;
        settings.PrintAllowEnlarge = options.AllowEnlarge;
        settings.PrintAllowShrink = options.AllowShrink;
        settings.PrintCenter = options.Center;
        settings.PrintInvert = options.Invert;
        settings.PrintGrayscale = options.Grayscale;
        settings.PrintMonochrome = options.Monochrome;
        settings.PrintMonochromeThreshold = Math.Clamp(options.MonochromeThreshold, 0, 255);
        settings.PrintFooter = options.Footer;
        settings.PrintFooterPattern = string.IsNullOrWhiteSpace(options.FooterPattern) ? "{date:D} {date:T} - {title}" : options.FooterPattern;
    }

    /// <summary>Prints without dialogs to a file using the target printer driver (e.g. Microsoft Print to PDF).</summary>
    public static void PrintToFile(byte[] png, string printerName, string outputPath, PrintOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(png);
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        if (!PrinterSettings.InstalledPrinters.Cast<string>().Contains(printerName, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException(Localizer.Instance.Format("Error_PrinterNotInstalled", printerName));

        string fullPath = Path.GetFullPath(outputPath);
        string? dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

        options ??= new PrintOptions { PrinterName = printerName };
        var context = new ExportContext { PngBytes = png, Title = Path.GetFileNameWithoutExtension(fullPath) };
        using PrintDocument document = CreateDocument(context, options with { PrinterName = printerName }, fullPath);
        document.Print();
    }

    private static PrintDocument CreateDocument(ExportContext context, PrintOptions options, string? printToFilePath = null)
    {
        var document = new PrintDocument();
        document.DefaultPageSettings.Margins = new Margins(50, 50, 50, 50);
        var printerSettings = new PrinterSettings();
        if (!string.IsNullOrWhiteSpace(options.PrinterName)
            && PrinterSettings.InstalledPrinters.Cast<string>().Contains(options.PrinterName, StringComparer.OrdinalIgnoreCase))
            printerSettings.PrinterName = options.PrinterName;
        if (!string.IsNullOrWhiteSpace(printToFilePath))
        {
            printerSettings.PrintToFile = true;
            printerSettings.PrintFileName = Path.GetFullPath(printToFilePath);
        }
        document.PrinterSettings = printerSettings;

        Bitmap image = PrepareBitmap(context.PngBytes, options);
        document.PrintPage += (_, args) =>
        {
            RectangleF page = args.MarginBounds;
            PrintLayoutResult layout = PrintLayoutCalculator.Compute(image.Width, image.Height, page, options);
            Bitmap drawImage = image;
            if (layout.RotateImage)
            {
                drawImage = (Bitmap)image.Clone();
                drawImage.RotateFlip(RotateFlipType.Rotate90FlipNone);
            }
            try
            {
                Graphics? graphics = args.Graphics;
                if (graphics is null) { args.HasMorePages = false; return; }
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.DrawImage(drawImage, layout.ImageBounds, new Rectangle(0, 0, drawImage.Width, drawImage.Height), GraphicsUnit.Pixel);
                if (options.Footer && !layout.FooterBounds.IsEmpty)
                {
                    using var font = new Font("Segoe UI", 8f);
                    using var brush = new SolidBrush(Color.Black);
                    using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
                    graphics.DrawString(FormatFooter(options.FooterPattern, context.Title, DateTime.Now), font, brush, layout.FooterBounds, format);
                }
                args.HasMorePages = false;
            }
            finally { if (!ReferenceEquals(drawImage, image)) drawImage.Dispose(); }
        };
        document.Disposed += (_, _) => image.Dispose();
        return document;
    }

    private static bool ShowPreview(PrintDocument document, Window? owner)
    {
        bool printed = false;
        using var preview = new Forms.Form
        {
            Text = Localizer.Instance.Get("Print_PreviewTitle"),
            Width = 1080,
            Height = 780,
            StartPosition = Forms.FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = true
        };
        var printPreview = new Forms.PrintPreviewControl
        {
            Document = document,
            Dock = Forms.DockStyle.Fill,
            UseAntiAlias = true,
            AutoZoom = true
        };
        var buttons = new Forms.FlowLayoutPanel
        {
            Dock = Forms.DockStyle.Bottom,
            Height = 46,
            FlowDirection = Forms.FlowDirection.RightToLeft,
            Padding = new Forms.Padding(8)
        };
        var printButton = new Forms.Button { Text = Localizer.Instance.Get("Print_Print"), AutoSize = true, DialogResult = Forms.DialogResult.None };
        var closeButton = new Forms.Button { Text = Localizer.Instance.Get("Editor_Cancel"), AutoSize = true, DialogResult = Forms.DialogResult.Cancel };
        printButton.Click += (_, _) =>
        {
            document.Print();
            printed = true;
            preview.Close();
        };
        buttons.Controls.Add(printButton);
        buttons.Controls.Add(closeButton);
        preview.Controls.Add(printPreview);
        preview.Controls.Add(buttons);
        preview.CancelButton = closeButton;
        if (owner is null) preview.ShowDialog();
        else preview.ShowDialog(new WpfWindowHandle(owner));
        return printed;
    }

    internal static Bitmap PrepareBitmap(byte[] png, PrintOptions options)
    {
        using var stream = new MemoryStream(png, writable: false);
        using var loaded = new Bitmap(stream);
        var image = new Bitmap(loaded.Width, loaded.Height, PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(image)) graphics.DrawImage(loaded, 0, 0, loaded.Width, loaded.Height);
        if (options.Grayscale || options.Monochrome) Grayscale(image);
        if (options.Invert) Invert(image);
        if (options.Monochrome) Threshold(image, options.MonochromeThreshold);
        return image;
    }

    private static void Grayscale(Bitmap image)
    {
        BitmapData data = image.LockBits(new Rectangle(0, 0, image.Width, image.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            int stride = Math.Abs(data.Stride);
            byte[] pixels = new byte[stride * image.Height];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            for (int y = 0; y < image.Height; y++)
                for (int x = 0; x < image.Width; x++)
                {
                    int index = y * stride + x * 4;
                    byte gray = (byte)((pixels[index + 2] * 299 + pixels[index + 1] * 587 + pixels[index] * 114 + 500) / 1000);
                    pixels[index] = pixels[index + 1] = pixels[index + 2] = gray;
                }
            System.Runtime.InteropServices.Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
        }
        finally { image.UnlockBits(data); }
    }

    private static void Invert(Bitmap image)
    {
        BitmapData data = image.LockBits(new Rectangle(0, 0, image.Width, image.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            int stride = Math.Abs(data.Stride);
            byte[] pixels = new byte[stride * image.Height];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            for (int y = 0; y < image.Height; y++)
                for (int x = 0; x < image.Width; x++)
                {
                    int index = y * stride + x * 4;
                    pixels[index] = (byte)(255 - pixels[index]);
                    pixels[index + 1] = (byte)(255 - pixels[index + 1]);
                    pixels[index + 2] = (byte)(255 - pixels[index + 2]);
                }
            System.Runtime.InteropServices.Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
        }
        finally { image.UnlockBits(data); }
    }

    private static void Threshold(Bitmap image, int threshold)
    {
        threshold = Math.Clamp(threshold, 0, 255);
        BitmapData data = image.LockBits(new Rectangle(0, 0, image.Width, image.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            int stride = Math.Abs(data.Stride);
            byte[] pixels = new byte[stride * image.Height];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            for (int y = 0; y < image.Height; y++)
                for (int x = 0; x < image.Width; x++)
                {
                    int index = y * stride + x * 4;
                    byte value = pixels[index] < threshold ? (byte)0 : (byte)255;
                    pixels[index] = pixels[index + 1] = pixels[index + 2] = value;
                }
            System.Runtime.InteropServices.Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
        }
        finally { image.UnlockBits(data); }
    }

    internal static string FormatFooter(string pattern, string title, DateTime now)
    {
        string value = string.IsNullOrWhiteSpace(pattern) ? "{date:D} {date:T} - {title}" : pattern;
        value = Regex.Replace(value, @"\{title\}", _ => title ?? "", RegexOptions.IgnoreCase);
        value = Regex.Replace(value, @"\{date(?::([^}]+))?\}", match => FormatDate(match.Groups[1].Value, now, date: true), RegexOptions.IgnoreCase);
        value = Regex.Replace(value, @"\{time(?::([^}]+))?\}", match => FormatDate(match.Groups[1].Value, now, date: false), RegexOptions.IgnoreCase);
        return value;
    }

    private static string FormatDate(string format, DateTime now, bool date)
    {
        format = format.Trim().Trim('"');
        if (format.Length == 0) format = date ? "d" : "t";
        try { return now.ToString(format, System.Globalization.CultureInfo.CurrentCulture); }
        catch (FormatException) { return date ? now.ToString("d") : now.ToString("t"); }
    }

    private sealed class WpfWindowHandle(Window window) : System.Windows.Forms.IWin32Window
    {
        public IntPtr Handle => new WindowInteropHelper(window).Handle;
    }
}

public sealed class PrintDestinationHandler : IDestinationHandler
{
    public string Id => "print";
    public bool IsAvailable(AppSettings settings, ExportContext context) =>
        context.PngBytes.Length > 0 && PrinterSettings.InstalledPrinters.Count > 0;

    public Task<DestinationResult> ExecuteAsync(ExportContext context, CancellationToken cancellationToken)
    {
        Window? owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive)
            ?? Application.Current?.MainWindow;
        return PrintService.PrintAsync(context, owner, cancellationToken);
    }
}
