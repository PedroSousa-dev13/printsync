using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PrintSync.Services;
using PrintSync.Services.Destinations;
using PrintSync.Services.Localization;
using Bitmap = System.Drawing.Bitmap;
using DataObject = System.Windows.DataObject;
using DragDrop = System.Windows.DragDrop;
using Forms = System.Windows.Forms;

namespace PrintSync.Views;

/// <summary>
/// Destination Picker popup shown next to the mouse cursor after a capture in "picker" mode.
/// Numeric keys 1–9 execute immediately, Esc cancels, clicking outside closes without opening MainWindow.
/// The header thumbnail supports drag-and-drop (FileDrop of Library PNG + PNG/Bitmap streams).
/// </summary>
public partial class DestinationPickerWindow : Window
{
    private sealed record PickerEntry(string DestinationId, Button ButtonControl);

    private readonly List<PickerEntry> _entries = new();
    private readonly ExportContext _ctx;
    private bool _resultChosen;
    private bool _closing;
    private bool _dragging;
    private System.Windows.Point _dragStart;

    public string? SelectedDestinationId { get; private set; }

    public DestinationPickerWindow(ExportContext ctx, IReadOnlyList<IDestinationHandler> availableHandlers)
    {
        InitializeComponent();
        _ctx = ctx;
        var loc = Localizer.Instance;

        ThumbImage.Source = ScreenCapture.FromPng(ctx.PngBytes);
        DimensionsText.Text = $"{ctx.Width} × {ctx.Height} px";
        DragHintText.Text = loc.Get("Picker_DragShort");
        FooterText.Text = File.Exists(ctx.LibraryFilePath)
            ? loc.Get("Picker_FooterSaved")
            : loc.Get("Picker_FooterEsc");

        int keyNumber = 1;
        foreach (IDestinationHandler handler in availableHandlers)
        {
            string id = handler.Id;
            int shortcut = keyNumber++;

            string label = DestinationCatalog.LabelFor(id, ctx.Settings);
            var key = new TextBlock
            {
                Text = shortcut.ToString(System.Globalization.CultureInfo.InvariantCulture),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12
            };
            key.SetResourceReference(ForegroundProperty, "Muted");
            var keyBorder = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Width = 24, Height = 22,
                Margin = new Thickness(10, 0, 0, 0),
                Child = key
            };
            keyBorder.SetResourceReference(Border.BorderBrushProperty, "LineStrong");
            DockPanel.SetDock(keyBorder, Dock.Right);
            var row = new DockPanel();
            if (shortcut <= 9) row.Children.Add(keyBorder);
            string icon = id switch
            {
                "open_editor" => "IconEdit",
                "save_direct" => "IconSave",
                "save_as" => "IconFolder",
                "copy_image" => "IconCopy",
                "copy_ocr" => "IconOcr",
                "copy_path" => "IconLink",
                "print" => "IconPrint",
                "upload" => "IconUpload",
                _ => "IconExternal"
            };
            row.Children.Add(new System.Windows.Shapes.Path
            {
                Style = (Style)FindResource("LineIcon"),
                Data = (Geometry)FindResource(icon),
                Margin = new Thickness(0, 0, 11, 0)
            });
            row.Children.Add(new TextBlock
            {
                Text = label,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var btn = new Button
            {
                Style = (Style)FindResource("QuietButton"),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 1, 0, 1),
                Content = row,
                ToolTip = label
            };
            System.Windows.Automation.AutomationProperties.SetName(btn, label);
            btn.Click += (_, _) => ChooseDestination(id);
            DestinationsPanel.Children.Add(btn);
            _entries.Add(new PickerEntry(id, btn));
        }

        Loaded += (_, _) =>
        {
            PositionNearCursor();
            Activate();
            Focus();
        };
    }

    private void PositionNearCursor()
    {
        UpdateLayout();
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        System.Drawing.Point cursor = Forms.Cursor.Position;

        double workLeftDip, workTopDip, workRightDip, workBottomDip;
        if (TryGetCursorWorkAreaPx(cursor, out Int32RectNative workPx))
        {
            workLeftDip = workPx.Left / dpi.DpiScaleX;
            workTopDip = workPx.Top / dpi.DpiScaleY;
            workRightDip = workPx.Right / dpi.DpiScaleX;
            workBottomDip = workPx.Bottom / dpi.DpiScaleY;
        }
        else
        {
            var wa = SystemParameters.WorkArea;
            workLeftDip = wa.Left; workTopDip = wa.Top; workRightDip = wa.Right; workBottomDip = wa.Bottom;
        }

        double cursorXDip = cursor.X / dpi.DpiScaleX;
        double cursorYDip = cursor.Y / dpi.DpiScaleY;
        MaxWidth = Math.Max(1, workRightDip - workLeftDip - 16);
        MaxHeight = Math.Max(1, workBottomDip - workTopDip - 16);
        UpdateLayout();
        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : DesiredSize.Height;

        double left = Math.Clamp(cursorXDip + 14, workLeftDip + 8, Math.Max(workLeftDip + 8, workRightDip - w - 8));
        double top = Math.Clamp(cursorYDip + 14, workTopDip + 8, Math.Max(workTopDip + 8, workBottomDip - h - 8));
        Left = left;
        Top = top;
    }

    private static bool TryGetCursorWorkAreaPx(System.Drawing.Point cursorPt, out Int32RectNative work)
    {
        work = default;
        IntPtr hMon = MonitorFromPoint(cursorPt, MONITOR_DEFAULTTONEAREST);
        if (hMon == IntPtr.Zero) return false;
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfoW(hMon, ref info)) return false;
        work = info.rcWork;
        return work.Right > work.Left && work.Bottom > work.Top;
    }

    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(System.Drawing.Point pt, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

    [StructLayout(LayoutKind.Sequential)]
    private struct Int32RectNative { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFO
    {
        public int cbSize;
        public Int32RectNative rcMonitor;
        public Int32RectNative rcWork;
        public uint dwFlags;
    }

    private void ChooseDestination(string destinationId)
    {
        if (_closing) return;
        _resultChosen = true;
        _closing = true;
        SelectedDestinationId = destinationId;
        DialogResult = true;
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (_dragging || _resultChosen || _closing) return;
        _closing = true;
        SelectedDestinationId = null;
        DialogResult = false;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _closing = true;
            SelectedDestinationId = null;
            DialogResult = false;
            return;
        }

        if (Keyboard.Modifiers != ModifierKeys.None) return;

        int index = e.Key switch
        {
            >= Key.D1 and <= Key.D9 => e.Key - Key.D1,
            >= Key.NumPad1 and <= Key.NumPad9 => e.Key - Key.NumPad1,
            _ => -1
        };

        if (index >= 0 && index < _entries.Count)
        {
            e.Handled = true;
            ChooseDestination(_entries[index].DestinationId);
        }
    }

    private void ThumbHost_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(this);
    }

    private void ThumbHost_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragging || _resultChosen) return;
        System.Windows.Point pos = e.GetPosition(this);
        if ((pos - _dragStart).Length < 6) return;

        string? dropFile = ResolveDragFilePath();
        if (dropFile is null) return;

        var data = new DataObject();
        data.SetData(System.Windows.DataFormats.FileDrop, new[] { dropFile });
        data.SetData("PNG", new MemoryStream(_ctx.PngBytes, writable: false), true);
        try
        {
            BitmapSource bmp = ScreenCapture.FromPng(_ctx.PngBytes);
            data.SetData(System.Windows.DataFormats.Bitmap, bmp, true);
        }
        catch (Exception ex) { AppLogFallback(ex); }

        _dragging = true;
        try
        {
            DragDrop.DoDragDrop(ThumbHost, data, DragDropEffects.Copy);
        }
        catch (Exception ex) when (ex is ExternalException or COMException)
        {
            // Dropped target cancelled or OLE drag interrupted.
        }
        finally
        {
            _dragging = false;
        }

        // After dropping the screenshot somewhere, dismiss the picker without opening MainWindow.
        if (!_closing)
        {
            _closing = true;
            SelectedDestinationId = null;
            DialogResult = false;
        }
    }

    private string? ResolveDragFilePath()
    {
        if (!string.IsNullOrWhiteSpace(_ctx.LibraryFilePath) && File.Exists(_ctx.LibraryFilePath))
            return _ctx.LibraryFilePath;

        try
        {
            string dir = Path.Combine(Path.GetTempPath(), "PrintSync");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"PrintSync_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
            File.WriteAllBytes(path, _ctx.PngBytes);
            return path;
        }
        catch (Exception ex)
        {
            AppLogFallback(ex);
            return null;
        }
    }

    private static void AppLogFallback(Exception ex) => Services.Logging.AppLog.Warn("Picker temp PNG write failed: " + ex.Message);
}
