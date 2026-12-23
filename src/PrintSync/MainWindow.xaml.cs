using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PrintSync.Services;
using PrintSync.Services.Export;
using PrintSync.Services.Ocr;
using PrintSync.Views;
using Bitmap = System.Drawing.Bitmap;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace PrintSync;

public partial class MainWindow : Window
{
    private const int WmHotkey = 0x0312;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkS = 0x53;
    private const uint VkF = 0x46;
    private const uint VkW = 0x57;
    private const uint VkSnapshot = 0x2C;
    private const int HotkeyRegionId = 1;
    private const int HotkeyFullscreenId = 2;
    private const int HotkeyWindowId = 3;
    private const int HotkeyPrintScreenId = 4;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private HwndSource? _source;
    private IntPtr _hwnd;
    private readonly AppSettings _settings;
    private readonly HistoryStore _history;
    private readonly PrintScreenService _printScreen = new();
    private readonly OcrService _ocr = OcrService.CreateDefault();
    private readonly UploadService _upload = new();
    private readonly List<RecentItem> _allRecent = [];
    private readonly ObservableCollection<RecentItem> _recent = [];
    private readonly TrayIconService _tray;

    private byte[]? _lastPng;
    private long? _currentRecordId;
    private bool _printScreenHotkeyRegistered;
    private bool _ocrBusy;
    private bool _uploadBusy;
    private bool _busy;
    private bool _exiting;
    private bool _hiddenHintShown;
    private bool _suppressSelection;

    public MainWindow()
    {
        InitializeComponent();

        _settings = AppSettings.Load();
        _history = new HistoryStore(_settings.MaxHistory);
        RecentList.ItemsSource = _recent;

        LoadRecent();

        _tray = new TrayIconService(
            show: ShowMain,
            region: () => _ = StartRegionCaptureAsync(),
            fullscreen: () => _ = StartFullscreenCaptureAsync(),
            pickWindow: () => _ = StartWindowPickAsync(),
            captureWindow: window => _ = CaptureWindowAsync(window),
            getDelay: () => _settings.DelaySeconds,
            setDelay: SetDelay,
            openSettings: OpenSettings,
            exit: ExitApp);

        UpdateDelayUi();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);
        RegisterHotkeys();
        ApplyPrintScreenOnStartup();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_exiting)
        {
            // Close hides to tray; leaving is explicit via the tray menu.
            e.Cancel = true;
            Hide();
            if (!_hiddenHintShown)
            {
                _hiddenHintShown = true;
                _tray.ShowHideHintOnce();
            }
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        UnregisterHotkeys();
        _tray.Dispose();
        _ocr.Dispose();
        _upload.Dispose();
        base.OnClosed(e);
    }

    private void RegisterHotkeys()
    {
        bool region = RegisterHotKey(_hwnd, HotkeyRegionId, ModControl | ModShift | ModNoRepeat, VkS);
        bool full = RegisterHotKey(_hwnd, HotkeyFullscreenId, ModControl | ModShift | ModNoRepeat, VkF);
        bool window = RegisterHotKey(_hwnd, HotkeyWindowId, ModControl | ModShift | ModNoRepeat, VkW);
        StatusText.Text = region && full && window
            ? "Ready · Ctrl+Shift+S region · Ctrl+Shift+F full screen · Ctrl+Shift+W window"
            : "Ready · some hotkeys are already in use by another app (use the buttons)";
    }

    private void UnregisterHotkeys()
    {
        if (_hwnd == IntPtr.Zero) return;
        UnregisterHotKey(_hwnd, HotkeyRegionId);
        UnregisterHotKey(_hwnd, HotkeyFullscreenId);
        UnregisterHotKey(_hwnd, HotkeyWindowId);
        if (_printScreenHotkeyRegistered)
        {
            UnregisterHotKey(_hwnd, HotkeyPrintScreenId);
            _printScreenHotkeyRegistered = false;
        }
        _source?.RemoveHook(WndProc);
        _hwnd = IntPtr.Zero;
    }

    // ----- Print Screen takeover -----

    private void ApplyPrintScreenOnStartup()
    {
        if (_settings.UsePrintScreenKey)
        {
            ApplyPrintScreenSetting(userInitiated: false);
        }
        else if (_settings.PrintScreenBackupPending)
        {
            // Recover from an interrupted disable: put the original Windows setting back.
            if (_printScreen.Disable(_settings)) SaveSettings();
        }
    }

    /// <summary>
    /// Applies the current <see cref="AppSettings.UsePrintScreenKey"/> value. Enabling pauses
    /// Windows' Snipping Tool shortcut and registers Print Screen as a global hotkey; disabling
    /// unregisters the hotkey and restores the original Windows setting saved earlier.
    /// </summary>
    private bool ApplyPrintScreenSetting(bool userInitiated)
    {
        if (!_settings.UsePrintScreenKey)
        {
            if (_printScreenHotkeyRegistered && _hwnd != IntPtr.Zero)
            {
                UnregisterHotKey(_hwnd, HotkeyPrintScreenId);
                _printScreenHotkeyRegistered = false;
            }

            if (_settings.PrintScreenBackupPending && !_printScreen.Disable(_settings))
            {
                SaveSettings();
                ReportPrintScreenProblem(userInitiated,
                    "Could not restore the Windows Print Screen setting. PrintSync will retry on the next start.");
                return false;
            }

            SaveSettings();
            return true;
        }

        if (!_printScreen.Enable(_settings))
        {
            _settings.UsePrintScreenKey = false;
            if (_settings.PrintScreenBackupPending) _printScreen.Disable(_settings);
            SaveSettings();
            ReportPrintScreenProblem(userInitiated, "Could not change the Windows Print Screen setting.");
            return false;
        }

        if (!_printScreenHotkeyRegistered && _hwnd != IntPtr.Zero)
            _printScreenHotkeyRegistered = RegisterHotKey(_hwnd, HotkeyPrintScreenId, ModNoRepeat, VkSnapshot);

        if (!_printScreenHotkeyRegistered)
        {
            // Another app owns the key: undo the registry change and roll the toggle back.
            _settings.UsePrintScreenKey = false;
            _printScreen.Disable(_settings);
            SaveSettings();
            ReportPrintScreenProblem(userInitiated,
                "The Print Screen key is already in use by another app. Close that app or change its Print Screen shortcut, then try again.");
            return false;
        }

        SaveSettings();
        return true;
    }

    private void ReportPrintScreenProblem(bool userInitiated, string message)
    {
        StatusText.Text = message;
        if (userInitiated)
            MessageBox.Show(this, message, "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey)
        {
            int id = wParam.ToInt32();
            handled = true;
            if (id == HotkeyRegionId) _ = StartRegionCaptureAsync();
            else if (id == HotkeyFullscreenId) _ = StartFullscreenCaptureAsync();
            else if (id == HotkeyWindowId) _ = StartWindowPickAsync();
            else if (id == HotkeyPrintScreenId) _ = RunPrintScreenActionAsync();
        }
        return IntPtr.Zero;
    }

    private Task RunPrintScreenActionAsync() => _settings.PrintScreenAction switch
    {
        AppSettings.PrintScreenFullscreen => StartFullscreenCaptureAsync(),
        AppSettings.PrintScreenWindow => StartWindowPickAsync(),
        _ => StartRegionCaptureAsync()
    };

    // ----- Window / tray commands -----

    public void ShowMain()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public void ExitApp()
    {
        _exiting = true;
        UnregisterHotkeys();
        _tray.Dispose();
        Application.Current.Shutdown();
    }

    private void SetDelay(int seconds)
    {
        if (!AppSettings.DelayChoices.Contains(seconds)) seconds = 0;
        _settings.DelaySeconds = seconds;
        SaveSettings();
        UpdateDelayUi();
    }

    private void UpdateDelayUi()
    {
        DelayButtonText.Text = _settings.DelaySeconds == 0 ? "Delay: Off" : $"Delay: {_settings.DelaySeconds} s";
    }

    private void SaveSettings()
    {
        try
        {
            _settings.Save();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Could not save settings: {ex.Message}";
        }
    }

    public void PrepareForExit()
    {
        _exiting = true;
        UnregisterHotkeys();
    }

    private void OpenSettings()
    {
        bool printScreenBefore = _settings.UsePrintScreenKey || _settings.PrintScreenBackupPending;
        var dialog = new SettingsWindow(_settings);
        if (IsVisible)
        {
            dialog.Owner = this;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        if (dialog.ShowDialog() != true) return;

        dialog.ApplyTo(_settings);

        bool printScreenChanged = printScreenBefore || _settings.UsePrintScreenKey;
        if (printScreenChanged)
        {
            if (ApplyPrintScreenSetting(userInitiated: true))
                StatusText.Text = "Settings saved";
        }
        else
        {
            SaveSettings();
            StatusText.Text = "Settings saved";
        }

        UpdateDelayUi();
        UpdateUploadButton();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    private async void RegionCapture_Click(object sender, RoutedEventArgs e) => await StartRegionCaptureAsync();

    private async void FullscreenCapture_Click(object sender, RoutedEventArgs e) => await StartFullscreenCaptureAsync();

    private void Delay_Click(object sender, RoutedEventArgs e)
    {
        var menu = new Forms.ContextMenuStrip { ShowImageMargin = false };
        foreach (int seconds in AppSettings.DelayChoices)
        {
            var item = new Forms.ToolStripMenuItem(seconds == 0 ? "Off" : $"{seconds} seconds")
            {
                Checked = seconds == _settings.DelaySeconds
            };
            int value = seconds;
            item.Click += (_, _) => SetDelay(value);
            menu.Items.Add(item);
        }

        Point origin = DelayButton.TranslatePoint(new Point(0, DelayButton.ActualHeight), this);
        Point screen = PointToScreen(origin);
        menu.Show(new Drawing.Point((int)screen.X, (int)screen.Y));
    }

    private void WindowCapture_Click(object sender, RoutedEventArgs e)
    {
        List<WindowInfo> windows;
        try
        {
            windows = WindowCapture.GetWindows();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Could not list windows: {ex.Message}";
            return;
        }

        var menu = new Forms.ContextMenuStrip { ShowImageMargin = false };
        var pick = new Forms.ToolStripMenuItem("Pick a window with the mouse...")
        {
            Font = new Drawing.Font(menu.Font, Drawing.FontStyle.Bold)
        };
        pick.Click += (_, _) => _ = StartWindowPickAsync();
        menu.Items.Add(pick);
        menu.Items.Add(new Forms.ToolStripSeparator());

        if (windows.Count == 0)
        {
            menu.Items.Add(new Forms.ToolStripMenuItem("(no capturable windows)") { Enabled = false });
        }
        else
        {
            foreach (var window in windows.Take(30))
            {
                var item = new Forms.ToolStripMenuItem(Shorten(window.Title, 60));
                item.Click += (_, _) => _ = CaptureWindowAsync(window);
                menu.Items.Add(item);
            }
        }

        var p = PointToScreen(new Point(0, WindowButton.ActualHeight + 44));
        menu.Show(new Drawing.Point((int)p.X, (int)p.Y));
    }

    private static string Shorten(string text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return "(untitled)";
        text = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return text.Length <= max ? text : text[..(max - 1)] + "…";
    }

    // ----- Capture flows -----

    private Task RunDelayAsync() =>
        _settings.DelaySeconds > 0 ? CountdownWindow.RunAsync(_settings.DelaySeconds) : Task.CompletedTask;

    private async Task StartRegionCaptureAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            Hide();
            await RunDelayAsync();
            using Bitmap screen = ScreenCapture.CaptureVirtualScreen();
            BitmapSource bitmapSource = ScreenCapture.ToBitmapSource(screen);

            var overlay = new CaptureOverlay(bitmapSource);
            bool? ok = overlay.ShowDialog();
            if (ok == true && overlay.SelectedPixelRect is Int32Rect pxRect)
            {
                using Bitmap cropped = ScreenCapture.Crop(screen, pxRect);
                SetCapture(cropped, "Region", "");
            }
            ShowMain();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Capture failed: {ex.Message}";
            ShowMain();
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
            await RunDelayAsync();
            using Bitmap screen = ScreenCapture.CaptureVirtualScreen();
            SetCapture(screen, "Full screen", "");
            ShowMain();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Capture failed: {ex.Message}";
            ShowMain();
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task StartWindowPickAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            if (IsVisible) Hide();
            await Task.Delay(140);

            var windows = WindowCapture.GetWindows();
            var overlay = new WindowPickOverlay(windows);
            bool? ok = overlay.ShowDialog();
            WindowInfo? selected = overlay.SelectedWindow;
            if (ok != true || selected is null)
            {
                ShowMain();
                return;
            }

            await RunDelayAsync();
            if (IsVisible) Hide();
            using Bitmap bmp = WindowCapture.Capture(selected);
            SetCapture(bmp, "Window", selected.Title);
            ShowMain();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Capture failed: {ex.Message}";
            ShowMain();
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task CaptureWindowAsync(WindowInfo window)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            if (IsVisible) Hide();
            await RunDelayAsync();
            using Bitmap bmp = WindowCapture.Capture(window);
            SetCapture(bmp, "Window", window.Title);
            ShowMain();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Capture failed: {ex.Message}";
            ShowMain();
        }
        finally
        {
            _busy = false;
        }
    }

    // ----- Preview, clipboard, save -----

    private void SetCapture(Bitmap bmp, string mode, string title)
    {
        byte[] png = ScreenCapture.ToPng(bmp);
        string info = $"{bmp.Width} × {bmp.Height} px · PNG · {mode}";
        string status = $"{mode} captured · auto-saved to library";

        try
        {
            CaptureRecord record = _history.Add(png, bmp.Width, bmp.Height, mode, title);
            AddToRecent(record);
        }
        catch (Exception ex)
        {
            status = $"{mode} captured · library save failed: {ex.Message}";
        }

        PresentPng(png, info, status);
    }

    private void AddToRecent(CaptureRecord record)
    {
        _currentRecordId = record.Id;
        _allRecent.Insert(0, new RecentItem(record));
        while (_allRecent.Count > _settings.MaxHistory) _allRecent.RemoveAt(_allRecent.Count - 1);

        // A fresh capture should always be visible: drop any active search filter.
        if (SearchBox.Text.Length > 0) SearchBox.Text = string.Empty;
        else ApplyRecentFilter();

        _suppressSelection = true;
        RecentList.SelectedIndex = _recent.Count > 0 ? 0 : -1;
        _suppressSelection = false;
    }

    private void PresentPng(byte[] png, string info, string status)
    {
        _lastPng = png;
        PreviewImage.Source = ScreenCapture.FromPng(png);
        EmptyState.Visibility = Visibility.Collapsed;
        CaptureInfo.Text = info;
        StatusText.Text = status;
        CopyButton.IsEnabled = true;
        SaveButton.IsEnabled = true;
        EditButton.IsEnabled = true;
        CopyTextButton.IsEnabled = true;
        UpdateUploadButton();
    }

    private void UpdateUploadButton()
    {
        UploadButton.IsEnabled = _lastPng is not null && !_uploadBusy && UploadService.IsConfigured(_settings);
    }

    private void ClearPreview()
    {
        _lastPng = null;
        PreviewImage.Source = null;
        EmptyState.Visibility = Visibility.Visible;
        CaptureInfo.Text = "Ready · captures are saved to your local library";
        CopyButton.IsEnabled = false;
        SaveButton.IsEnabled = false;
        EditButton.IsEnabled = false;
        CopyTextButton.IsEnabled = false;
        UpdateUploadButton();
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (_lastPng is null) return;
        var editor = new EditorWindow(_lastPng) { Owner = this };
        bool? ok = editor.ShowDialog();
        if (ok != true || editor.EditedPng is not byte[] edited) return;

        int width, height;
        try
        {
            using var ms = new MemoryStream(edited, writable: false);
            using var bmp = new Bitmap(ms);
            width = bmp.Width;
            height = bmp.Height;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Could not read the edited image: {ex.Message}";
            return;
        }

        string info = $"{width} × {height} px · PNG · Edited";
        string status = "Edited capture · auto-saved to library";
        try
        {
            CaptureRecord record = _history.Add(edited, width, height, "Edited", "");
            AddToRecent(record);
        }
        catch (Exception ex)
        {
            status = $"Edited capture · library save failed: {ex.Message}";
        }
        PresentPng(edited, info, status);
    }

    private void Copy_Click(object sender, RoutedEventArgs e) => CopyCurrent();

    private void CopyCurrent()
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

    private async void CopyText_Click(object sender, RoutedEventArgs e) => await ExtractTextAsync();

    private async Task ExtractTextAsync()
    {
        if (_lastPng is null || _ocrBusy) return;
        _ocrBusy = true;
        byte[] png = _lastPng;
        long? recordId = _currentRecordId;
        CopyTextButton.IsEnabled = false;
        StatusText.Text = "Reading text (OCR)…";
        try
        {
            OcrResult result = await _ocr.RecognizeAsync(png);
            string text = result.Text.Trim();
            if (text.Length == 0)
            {
                StatusText.Text = $"No text found in this capture · {result.ProviderName}";
                return;
            }

            string historyWarning = "";
            if (recordId is long id)
            {
                try
                {
                    _history.SetOcrText(id, text);
                    RecentItem? item = _allRecent.FirstOrDefault(r => r.Id == id);
                    if (item is not null) item.OcrText = text;
                    if (SearchBox.Text.Length > 0) ApplyRecentFilter();
                }
                catch (Exception ex)
                {
                    historyWarning = $" · library not updated: {ex.Message}";
                }
            }

            bool copied = await TryCopyTextAsync(text);
            StatusText.Text = copied
                ? $"Text copied to clipboard · {text.Length} chars · {result.ProviderName}{historyWarning}"
                : $"OCR finished ({result.ProviderName}) but the clipboard is busy; try again.{historyWarning}";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"OCR failed: {ex.Message}";
        }
        finally
        {
            _ocrBusy = false;
            CopyTextButton.IsEnabled = _lastPng is not null;
        }
    }

    private static async Task<bool> TryCopyTextAsync(string text)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch
            {
                await Task.Delay(60);
            }
        }
        return false;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_lastPng is null) return;
        ExportFormat defaultFormat = ImageEncoder.Parse(_settings.ExportFormat);
        var dialog = new SaveFileDialog
        {
            Title = "Save capture",
            Filter = "PNG image (*.png)|*.png|JPEG image (*.jpg)|*.jpg|WebP image (*.webp)|*.webp",
            FilterIndex = defaultFormat switch
            {
                ExportFormat.Jpeg => 2,
                ExportFormat.Webp => 3,
                _ => 1
            },
            DefaultExt = ImageEncoder.Extension(defaultFormat),
            AddExtension = true,
            FileName = _settings.BuildFileName(DateTime.Now)
        };
        if (dialog.ShowDialog(this) != true) return;
        ExportFormat format = dialog.FilterIndex switch
        {
            2 => ExportFormat.Jpeg,
            3 => ExportFormat.Webp,
            _ => ExportFormat.Png
        };
        try
        {
            byte[] encoded = ImageEncoder.Encode(_lastPng, format);
            string path = Path.ChangeExtension(dialog.FileName, ImageEncoder.Extension(format));
            File.WriteAllBytes(path, encoded);
            StatusText.Text = $"Saved {ImageEncoder.DisplayName(format)} to {path}";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Save failed: {ex.Message}";
        }
    }

    private async void Upload_Click(object sender, RoutedEventArgs e) => await UploadCurrentAsync();

    private async Task UploadCurrentAsync()
    {
        if (_lastPng is null || _uploadBusy) return;
        _uploadBusy = true;
        UpdateUploadButton();
        StatusText.Text = "Uploading…";
        try
        {
            byte[] png = _lastPng;
            int width, height;
            using (var ms = new MemoryStream(png, writable: false))
            using (var bmp = new Bitmap(ms))
            {
                width = bmp.Width;
                height = bmp.Height;
            }

            ExportFormat format = ImageEncoder.Parse(_settings.ExportFormat);
            byte[] data = ImageEncoder.Encode(png, format);
            string fileName = _settings.BuildFileName(DateTime.Now) + "." + ImageEncoder.Extension(format);
            var request = new UploadRequest(data, fileName, ImageEncoder.MimeType(format), format.ToString().ToLowerInvariant(), width, height);
            UploadResult result = await _upload.UploadAsync(_settings, request);

            if (!string.IsNullOrWhiteSpace(result.Url))
            {
                bool copied = await TryCopyTextAsync(result.Url);
                StatusText.Text = copied
                    ? $"Uploaded via {result.ProviderName} · link copied to clipboard · {result.Url}"
                    : $"Uploaded via {result.ProviderName} · {result.Url}";
            }
            else
            {
                StatusText.Text = $"Uploaded via {result.ProviderName} · the service did not return a link";
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Upload failed: {ex.Message}";
        }
        finally
        {
            _uploadBusy = false;
            UpdateUploadButton();
        }
    }

    // ----- Recent library -----

    private void LoadRecent()
    {
        try
        {
            _allRecent.Clear();
            foreach (CaptureRecord record in _history.GetRecent(_settings.MaxHistory))
                _allRecent.Add(new RecentItem(record));
            ApplyRecentFilter();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Could not load library: {ex.Message}";
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ApplyRecentFilter();
    }

    /// <summary>Rebuilds the visible recent list from the OCR-text search box.</summary>
    private void ApplyRecentFilter()
    {
        string query = SearchBox.Text.Trim();
        string normalizedQuery = FoldAccents(query);
        IEnumerable<RecentItem> matches = query.Length == 0
            ? _allRecent
            : _allRecent.Where(r => FoldAccents(r.OcrText).Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase));

        _suppressSelection = true;
        _recent.Clear();
        foreach (RecentItem item in matches) _recent.Add(item);
        _suppressSelection = false;

        RecentCountText.Text = query.Length == 0
            ? $"{_allRecent.Count} / {_settings.MaxHistory}"
            : $"{_recent.Count} of {_allRecent.Count}";
    }

    /// <summary>Drops combining marks so "ola" matches "Olá" and vice versa.</summary>
    private static string FoldAccents(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var sb = new System.Text.StringBuilder(value.Length);
        foreach (char c in value.Normalize(System.Text.NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        }
        return sb.ToString().Normalize(System.Text.NormalizationForm.FormC);
    }

    private void RecentList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection) return;
        if (RecentList.SelectedItem is not RecentItem item) return;

        try
        {
            byte[] png = File.ReadAllBytes(item.FilePath);
            _currentRecordId = item.Id;
            string info = $"{item.Width} × {item.Height} px · PNG · {item.Mode}";
            PresentPng(png, info, $"Opened from library · {item.Timestamp.ToLocalTime():HH:mm:ss}");
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Could not open capture: {ex.Message}";
        }
    }

    private void RecentList_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source)
        {
            var container = ItemsControl.ContainerFromElement(RecentList, source) as ListBoxItem;
            if (container is not null) container.IsSelected = true;
        }

        if (RecentList.SelectedItem is not RecentItem item) return;

        var menu = new Forms.ContextMenuStrip { ShowImageMargin = false };
        var copy = new Forms.ToolStripMenuItem("Copy image") { Enabled = _lastPng is not null };
        copy.Click += (_, _) => CopyCurrent();
        menu.Items.Add(copy);

        var openFolder = new Forms.ToolStripMenuItem("Show in Explorer");
        openFolder.Click += (_, _) => RevealInExplorer(item.FilePath);
        menu.Items.Add(openFolder);

        menu.Items.Add(new Forms.ToolStripSeparator());
        var delete = new Forms.ToolStripMenuItem("Delete from library");
        delete.Click += (_, _) => DeleteRecent(item);
        menu.Items.Add(delete);

        menu.Show(Forms.Cursor.Position);
    }

    private void DeleteRecent_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: long id })
        {
            var item = _allRecent.FirstOrDefault(r => r.Id == id);
            if (item is not null) DeleteRecent(item);
        }
    }

    private void DeleteRecent(RecentItem item)
    {
        try
        {
            _history.Delete(item.Id);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Could not delete capture: {ex.Message}";
            return;
        }

        if (ReferenceEquals(RecentList.SelectedItem, item))
        {
            // Rebuild the filtered list and move the selection off the deleted row.
            RecentList.SelectedIndex = -1;
            _allRecent.Remove(item);
            ApplyRecentFilter();
        }
        else
        {
            _allRecent.Remove(item);
            ApplyRecentFilter();
        }

        if (_currentRecordId == item.Id)
        {
            _currentRecordId = null;
            if (_recent.Count > 0)
            {
                _suppressSelection = false;
                RecentList.SelectedIndex = 0;
            }
            else
            {
                ClearPreview();
            }
        }
        StatusText.Text = "Capture deleted from library";
    }

    private static void RevealInExplorer(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{filePath}\"");
            else if (Directory.Exists(AppSettings.DataDirectory))
                System.Diagnostics.Process.Start("explorer.exe", $"\"{AppSettings.DataDirectory}\"");
        }
        catch
        {
            // Explorer launch is best-effort.
        }
    }

    private sealed class RecentItem
    {
        private ImageSource? _thumbnail;

        public RecentItem(CaptureRecord record)
        {
            Id = record.Id;
            FilePath = record.FilePath;
            Width = record.Width;
            Height = record.Height;
            Mode = record.Mode;
            Title = record.Title;
            OcrText = record.OcrText;
            Timestamp = record.Timestamp;
            When = record.Timestamp.ToLocalTime().ToString("HH:mm:ss · dd MMM");
            Detail = string.IsNullOrWhiteSpace(record.Title)
                ? $"{record.Mode} · {record.Width} × {record.Height}"
                : $"{record.Mode} · {record.Title}";
        }

        public long Id { get; }
        public string FilePath { get; }
        public int Width { get; }
        public int Height { get; }
        public string Mode { get; }
        public string Title { get; }
        public string OcrText { get; set; }
        public DateTimeOffset Timestamp { get; }
        public string When { get; }
        public string Detail { get; }

        public ImageSource? Thumbnail => _thumbnail ??= LoadThumbnail(FilePath);

        private static ImageSource? LoadThumbnail(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 120;
                image.UriSource = new Uri(path, UriKind.Absolute);
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch
            {
                return null;
            }
        }
    }
}
