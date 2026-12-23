using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PrintSync.Services;
using PrintSync.Views;

namespace PrintSync;

public partial class MainWindow : Window
{
    private const int WmHotkey = 0x0312;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkS = 0x53;
    private const uint VkF = 0x46;
    private const int HotkeyRegionId = 1;
    private const int HotkeyFullscreenId = 2;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private HwndSource? _source;
    private IntPtr _hwnd;
    private byte[]? _lastPng;
    private bool _busy;

    public MainWindow()
    {
        InitializeComponent();
        Closed += (_, _) => UnregisterHotkeys();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);
        RegisterHotkeys();
    }

    private void RegisterHotkeys()
    {
        bool region = RegisterHotKey(_hwnd, HotkeyRegionId, ModControl | ModShift | ModNoRepeat, VkS);
        bool full = RegisterHotKey(_hwnd, HotkeyFullscreenId, ModControl | ModShift | ModNoRepeat, VkF);
        StatusText.Text = region && full
            ? "Ready · Ctrl+Shift+S region · Ctrl+Shift+F full screen"
            : "Ready · some hotkeys are already in use by another app (use the buttons)";
    }

    private void UnregisterHotkeys()
    {
        if (_hwnd == IntPtr.Zero) return;
        UnregisterHotKey(_hwnd, HotkeyRegionId);
        UnregisterHotKey(_hwnd, HotkeyFullscreenId);
        _source?.RemoveHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey)
        {
            int id = wParam.ToInt32();
            handled = true;
            if (id == HotkeyRegionId) _ = StartRegionCaptureAsync();
            else if (id == HotkeyFullscreenId) _ = StartFullscreenCaptureAsync();
        }
        return IntPtr.Zero;
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private async void RegionCapture_Click(object sender, RoutedEventArgs e) => await StartRegionCaptureAsync();

    private async void FullscreenCapture_Click(object sender, RoutedEventArgs e) => await StartFullscreenCaptureAsync();

    private async Task StartRegionCaptureAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            Hide();
            await Task.Delay(140);
            using Bitmap screen = ScreenCapture.CaptureVirtualScreen();
            BitmapSource bitmapSource = ScreenCapture.ToBitmapSource(screen);
            Show();

            var overlay = new CaptureOverlay(bitmapSource);
            bool? ok = overlay.ShowDialog();
            if (ok == true && overlay.SelectedPixelRect is Int32Rect pxRect)
            {
                using Bitmap cropped = ScreenCapture.Crop(screen, pxRect);
                SetCapture(cropped, "Region captured");
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Capture failed: {ex.Message}";
            if (!IsVisible) Show();
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task StartFullscreenCaptureAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            Hide();
            await Task.Delay(140);
            using Bitmap screen = ScreenCapture.CaptureVirtualScreen();
            Show();
            SetCapture(screen, "Full screen captured");
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Capture failed: {ex.Message}";
            if (!IsVisible) Show();
        }
        finally
        {
            _busy = false;
        }
    }

    private void SetCapture(Bitmap bmp, string message)
    {
        _lastPng = ScreenCapture.ToPng(bmp);
        PreviewImage.Source = ScreenCapture.FromPng(_lastPng);
        EmptyState.Visibility = Visibility.Collapsed;
        CaptureInfo.Text = $"{bmp.Width} × {bmp.Height} px · PNG";
        StatusText.Text = message;

        CopyButton.IsEnabled = true;
        SaveButton.IsEnabled = true;
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_lastPng is null) return;
        try
        {
            Clipboard.SetImage(ScreenCapture.FromPng(_lastPng));
            StatusText.Text = "Image copied to clipboard";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Clipboard failed: {ex.Message}";
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_lastPng is null) return;
        var dialog = new SaveFileDialog
        {
            Title = "Save capture",
            Filter = "PNG image (*.png)|*.png",
            FileName = $"PrintSync_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllBytes(dialog.FileName, _lastPng);
            StatusText.Text = $"Saved to {dialog.FileName}";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Save failed: {ex.Message}";
        }
    }
}
