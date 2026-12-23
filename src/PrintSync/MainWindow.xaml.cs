using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PrintSync.Services;
using PrintSync.Services.Capture;
using PrintSync.Services.Destinations;
using PrintSync.Services.Diagnostics;
using PrintSync.Services.Export;
using PrintSync.Services.Editor;
using PrintSync.Services.Ipc;
using PrintSync.Services.Logging;
using PrintSync.Services.Ocr;
using PrintSync.Services.Localization;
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
    private const int HotkeyPrintScreenId = 4;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private HwndSource? _source;
    private IntPtr _hwnd;
    private AppSettings _settings;
    private readonly HistoryStore _history;
    private readonly PrintScreenService _printScreen = new();
    private readonly OcrService _ocr = OcrService.CreateDefault();
    private readonly UploadService _upload = new();
    private readonly List<RecentItem> _allRecent = [];
    private readonly ObservableCollection<RecentItem> _recent = [];
    private readonly TrayIconService _tray;

    private HotkeyManager? _hotkeyManager;
    private IpcServer? _ipcServer;
    private System.IO.FileSystemWatcher? _settingsWatcher;
    private System.Threading.Timer? _reloadDebounceTimer;
    private DateTime _lastOwnSaveUtc = DateTime.MinValue;
    private bool _settingsDialogOpen;

    private byte[]? _lastPng;
    private long? _currentRecordId;
    private bool _printScreenHotkeyRegistered;
    private bool _ocrBusy;
    private bool _uploadBusy;
    private bool _busy;
    private bool _exiting;
    private bool _hiddenHintShown;
    private bool _suppressSelection;

    private static Localizer Loc => Localizer.Instance;

    public MainWindow()
    {
        _settings = AppSettings.Load();
        Loc.SetLanguagePreference(_settings.Language);

        InitializeComponent();

        _history = new HistoryStore(_settings.MaxHistory);
        RecentList.ItemsSource = _recent;

        LoadRecent();

        _tray = new TrayIconService(
            new TrayActions
            {
                ShowMain = ShowMain,
                Region = () => StartRegionCaptureAsync(),
                LastRegion = () => StartLastRegionCaptureAsync(),
                Fullscreen = () => StartFullscreenCaptureAsync(),
                PickWindow = () => StartWindowPickAsync(),
                CaptureWindow = window => _ = CaptureWindowAsync(window),
                ActiveWindow = () => StartActiveWindowCaptureAsync(),
                CapturePreset = (preset, idx) => _ = StartScreenPresetCaptureAsync(preset, idx),
                FixedSize = idx => _ = StartFixedSizeCaptureAsync(idx),
                Scrolling = () => StartScrollingCaptureAsync(),
                RecordGif = () => StartRecordGifAsync(),
                ClipboardImage = () => CaptureClipboardImageAsync(),
                OpenImageFile = OpenImageFileFromDialog,
                RunRecipe = r => _ = RunRecipeAsync(r),
                ManageRecipes = () => OpenSettings(5),
                OpenLastInExplorer = OpenLastInExplorer,
                OpenLastInEditor = OpenLastInEditor,
                QuickPreferences = () => OpenSettings(1),
                OpenSettings = () => OpenSettings(),
                SetDelay = SetDelay,
                SetPostCaptureMode = mode =>
                {
                    _settings.PostCaptureMode = AppSettings.NormalizePostCaptureMode(mode);
                    SaveSettings();
                },
                SetCaptureCursor = enabled =>
                {
                    _settings.CaptureMousepointer = enabled;
                    SaveSettings();
                },
                Exit = ExitApp
            },
            () => _settings);

        UpdateDelayUi();
        Loc.LanguageChanged += (_, _) =>
        {
            UpdateDelayUi();
            UpdateHotkeyUi();
            if (_lastPng is null) CaptureInfo.Text = Loc.Get("Status_ReadyLibrary");
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);
        _hotkeyManager = new HotkeyManager(_hwnd);
        RegisterHotkeys();
        ApplyPrintScreenOnStartup();
        StartIpcAndWatcher();
        AppLog.Info($"MainWindow initialized (hwnd={_hwnd}, hotkeys={string.Join(",", _settings.Hotkeys.ResolveAll().Keys)})");
        if (App.StartMinimized)
        {
            Hide();
            App.StartMinimized = false;
        }
        else if (!_settings.OnboardingCompleted)
        {
            Dispatcher.BeginInvoke(new Action(ShowOnboarding));
        }

        if (App.OpenFilePath is string openPath)
        {
            App.OpenFilePath = null;
            Dispatcher.BeginInvoke(new Action(() => OpenExternalImage(openPath)));
        }
    }

    private async void OpenExternalImage(string path)
    {
        try
        {
            using Bitmap bmp = ScreenCapture.LoadBitmapAnyFormat(path);
            await SetCaptureAsync(bmp, Loc.Get("Mode_Opened"), Path.GetFileName(path), "", forceShowMain: true);
        }
        catch (Exception ex)
        {
            AppLog.Error($"Failed to open image '{path}'", ex);
            StatusText.Text = Loc.Format("Status_CaptureOpenError", ex.Message);
            ShowMain();
        }
    }

    private void OpenImageFileFromDialog()
    {
        var dialog = new OpenFileDialog
        {
            Filter = Loc.Get("Dialog_OpenImageFilter"),
            Title = Loc.Get("Tray_OpenImageFile")
        };
        if (dialog.ShowDialog() == true)
            OpenExternalImage(dialog.FileName);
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
        DisposeIpcAndWatcher();
        UnregisterHotkeys();
        _tray.Dispose();
        _ocr.Dispose();
        _upload.Dispose();
        base.OnClosed(e);
    }

    private void RegisterHotkeys() => ApplyHotkeys();

    private void ApplyHotkeys()
    {
        if (_hotkeyManager is null || _hwnd == IntPtr.Zero) return;
        var report = _hotkeyManager.Apply(_settings.Hotkeys.ResolveAll());
        if (report.AllSucceeded)
        {
            UpdateHotkeyUi();
        }
        else
        {
            foreach ((string action, uint error) in report.FailedErrors)
            {
                AppLog.Warn($"Global hotkey '{action}' failed to register (Win32 error {error}).");
            }
            string failedLabels = string.Join(", ", report.FailedErrors.Keys
                .Select(a => FormatHotkeyBindingLabel(a)));
            StatusText.Text = Loc.Format("Status_HotkeysPartialDetail", failedLabels);
        }
    }

    private string FormatHotkeyBindingLabel(string action)
    {
        var all = _settings.Hotkeys.ResolveAll();
        return all.TryGetValue(action, out var b) ? b.ToString() : action;
    }

    private void ReRegisterHotkeys() => ApplyHotkeys();

    /// <summary>Updates the status line and empty-state hint with the active hotkeys.</summary>
    private void UpdateHotkeyUi()
    {
        var (region, full, window) = _settings.Hotkeys.Resolve();
        StatusText.Text = Loc.Format("Status_HotkeysOk", region.ToString(), full.ToString(), window.ToString());
        EmptySubtitle.Text = Loc.Format("Empty_Subtitle", region.ToString());
        RegionHotkeyHint.Text = region.ToString();
        FullscreenHotkeyHint.Text = full.ToString();
        WindowHotkeyHint.Text = window.ToString();
    }

    private void UnregisterHotkeys()
    {
        _hotkeyManager?.UnregisterAll();
        if (_hwnd == IntPtr.Zero) return;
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
                ReportPrintScreenProblem(userInitiated, Loc.Get("Error_RestorePrintScreen"));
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
            ReportPrintScreenProblem(userInitiated, Loc.Get("Error_ChangePrintScreen"));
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
            ReportPrintScreenProblem(userInitiated, Loc.Get("Error_PrintScreenBusy"));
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
            if (id == HotkeyPrintScreenId) _ = RunPrintScreenActionAsync();
            else if (_hotkeyManager is not null && _hotkeyManager.TryGetAction(id, out string action))
                _ = RunHotkeyActionAsync(action);
        }
        return IntPtr.Zero;
    }

    private Task RunHotkeyActionAsync(string action) => action switch
    {
        "region" => StartRegionCaptureAsync(),
        "fullscreen" => StartFullscreenCaptureAsync(),
        "window_pick" => StartWindowPickAsync(),
        HotkeySettings.ActionLastRegion => StartLastRegionCaptureAsync(),
        HotkeySettings.ActionActiveWindow => StartActiveWindowCaptureAsync(),
        HotkeySettings.ActionClipboardImage => CaptureClipboardImageAsync(),
        _ => Task.CompletedTask
    };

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
        if (_exiting) return;
        _exiting = true;
        AppLog.Info("ExitApp requested");
        DisposeIpcAndWatcher();
        UnregisterHotkeys();
        _tray.Dispose();
        Application.Current.Shutdown();
    }

    // ----- IPC and settings hot-reload -----

    private void StartIpcAndWatcher()
    {
        try
        {
            _ipcServer = new IpcServer(InstanceIdentity.PipeName, Dispatcher, HandleIpcRequestAsync);
            _ipcServer.Start();

            Directory.CreateDirectory(AppSettings.DataDirectory);
            _reloadDebounceTimer = new System.Threading.Timer(
                _ => Dispatcher.BeginInvoke(new Action(() => ApplyExternalSettingsReload(force: false))),
                null,
                Timeout.Infinite,
                Timeout.Infinite);

            _settingsWatcher = new System.IO.FileSystemWatcher(AppSettings.DataDirectory, "settings.json")
            {
                NotifyFilter = System.IO.NotifyFilters.LastWrite | System.IO.NotifyFilters.FileName | System.IO.NotifyFilters.Size,
                IncludeSubdirectories = false,
                EnableRaisingEvents = true
            };
            _settingsWatcher.Changed += OnSettingsFileChanged;
            _settingsWatcher.Created += OnSettingsFileChanged;
            _settingsWatcher.Renamed += OnSettingsFileChanged;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Failed to start IPC server or settings watcher", ex);
        }
    }

    private void OnSettingsFileChanged(object sender, System.IO.FileSystemEventArgs e) =>
        _reloadDebounceTimer?.Change(500, System.Threading.Timeout.Infinite);

    private void DisposeIpcAndWatcher()
    {
        try { _reloadDebounceTimer?.Dispose(); } catch { }
        _reloadDebounceTimer = null;
        try { _settingsWatcher?.Dispose(); } catch { }
        _settingsWatcher = null;
        try { _ipcServer?.Dispose(); } catch { }
        _ipcServer = null;
    }

    private Task<IpcResponse> HandleIpcRequestAsync(IpcRequest request)
    {
        switch (request.Cmd)
        {
            case "ping":
                return Task.FromResult(IpcResponse.Success(request.Id, new { version = AppVersion.Current }));
            case "show":
                ShowMain();
                return Task.FromResult(IpcResponse.Success(request.Id, new { shown = true }));
            case "open_file":
            {
                string? path = null;
                if (request.Args is JsonElement el && el.ValueKind == JsonValueKind.Object &&
                    el.TryGetProperty("path", out JsonElement p) && p.ValueKind == JsonValueKind.String)
                    path = p.GetString();

                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    return Task.FromResult(IpcResponse.Fail(request.Id, $"File not found: {path}"));

                OpenExternalImage(path);
                return Task.FromResult(IpcResponse.Success(request.Id, new { opened = true }));
            }
            case "exit":
            {
                // Respond first, then shut down after a short grace period so the client receives the reply.
                _ = Task.Run(async () =>
                {
                    await Task.Delay(300).ConfigureAwait(false);
                    await Dispatcher.InvokeAsync(ExitApp);
                });
                return Task.FromResult(IpcResponse.Success(request.Id, new { exiting = true }));
            }
            case "reload_settings":
                ApplyExternalSettingsReload(force: true);
                return Task.FromResult(IpcResponse.Success(request.Id, new { reloaded = true }));
            default:
                return Task.FromResult(IpcResponse.Fail(request.Id, $"Unknown IPC command: {request.Cmd}"));
        }
    }

    private void ApplyExternalSettingsReload(bool force)
    {
        if (_exiting || _settingsDialogOpen) return;
        if (!force && (DateTime.UtcNow - _lastOwnSaveUtc) < TimeSpan.FromSeconds(1.5)) return;

        try
        {
            if (!File.Exists(AppSettings.SettingsPath)) return;
            AppSettings loaded = AppSettings.Load();
            _settings = loaded;
            Loc.SetLanguagePreference(_settings.Language);
            _history.MaxItems = _settings.MaxHistory;
            _history.Trim();
            LoadRecent();
            ReRegisterHotkeys();
            UpdateDelayUi();
            UpdateUploadButton();
            AppLog.Info("Settings hot-reloaded from settings.json");
            StatusText.Text = Loc.Get("Status_SettingsReloaded");
        }
        catch (Exception ex)
        {
            AppLog.Warn("Failed to hot-reload settings.json", ex);
        }
    }

    public IReadOnlyList<string> BuildHotkeyDiagnosticLines()
    {
        var desired = _settings.Hotkeys.ResolveAll();
        var report = _hotkeyManager?.LastReport;
        var lines = new List<string>();
        foreach ((string action, HotkeyBinding binding) in desired)
        {
            string status = report is null
                ? "unknown"
                : report.FailedErrors.TryGetValue(action, out uint err)
                    ? $"FAILED (Win32 error {err})"
                    : "registered";
            lines.Add($"{action}: {binding} [{status}]");
        }
        return lines;
    }

    private void SetDelay(int seconds)
    {
        if (!AppSettings.TrayDelayChoices.Contains(seconds)) seconds = 0;
        _settings.DelaySeconds = seconds;
        _settings.DelayMilliseconds = 0;
        SaveSettings();
        UpdateDelayUi();
    }

    private void UpdateDelayUi()
    {
        string label = _settings.DelayMilliseconds > 0 && _settings.DelayMilliseconds % 1000 != 0
            ? _settings.DelayMilliseconds + " ms"
            : _settings.DelaySeconds == 0 ? Loc.Get("Delay_Off") : Loc.Format("Delay_Seconds", _settings.DelaySeconds);
        DelayButtonText.Text = Loc.Format("Delay_Value", label);
    }

    private void SaveSettings()
    {
        try
        {
            _lastOwnSaveUtc = DateTime.UtcNow;
            _settings.Save();
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.Format("Status_SaveSettingsError", ex.Message);
            AppLog.Error("Failed to save settings", ex);
        }
    }

    public void PrepareForExit()
    {
        _exiting = true;
        UnregisterHotkeys();
    }

    private void OpenSettings(int tabIndex = 0)
    {
        bool printScreenBefore = _settings.UsePrintScreenKey || _settings.PrintScreenBackupPending;
        var dialog = new SettingsWindow(_settings);
        if (tabIndex > 0) dialog.SelectTab(tabIndex);
        if (IsVisible)
        {
            dialog.Owner = this;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        bool confirmed;
        _settingsDialogOpen = true;
        try { confirmed = dialog.ShowDialog() == true; }
        finally { _settingsDialogOpen = false; }
        Loc.SetLanguagePreference(_settings.Language);

        if (confirmed)
        {
            dialog.ApplyTo(_settings);
            Loc.SetLanguagePreference(_settings.Language);

            bool printScreenChanged = printScreenBefore || _settings.UsePrintScreenKey;
            if (printScreenChanged)
            {
                if (ApplyPrintScreenSetting(userInitiated: true))
                    StatusText.Text = Loc.Get("Status_SettingsSaved");
            }
            else
            {
                SaveSettings();
                StatusText.Text = Loc.Get("Status_SettingsSaved");
            }
        }

        if (confirmed)
        {
            ReRegisterHotkeys();
            UpdateHotkeyUi();
            _history.MaxItems = _settings.MaxHistory;
            _history.Trim();
            LoadRecent();

            if (_hotkeyManager is { LastReport.AllSucceeded: false } mgr)
            {
                string details = string.Join(", ", mgr.LastReport.FailedErrors.Select(kv =>
                    $"{FormatHotkeyBindingLabel(kv.Key)} (Win32 {kv.Value})"));
                MessageBox.Show(
                    this,
                    Loc.Format("Hotkeys_ConflictBody", details),
                    Loc.Get("Hotkeys_ConflictTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        UpdateDelayUi();
        UpdateUploadButton();

        if (dialog.ShowOnboardingRequested)
            ShowOnboarding();
    }

    private void ShowOnboarding()
    {
        bool printScreenBefore = _settings.UsePrintScreenKey || _settings.PrintScreenBackupPending;
        var dialog = new OnboardingWindow(_settings.Language, _settings.UsePrintScreenKey, _settings.Hotkeys);
        if (IsVisible) dialog.Owner = this;
        else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dialog.ShowDialog();

        _settings.Language = dialog.SelectedLanguage;
        Loc.SetLanguagePreference(dialog.SelectedLanguage);
        _settings.UsePrintScreenKey = dialog.UsePrintScreen;
        _settings.OnboardingCompleted = true;

        if (printScreenBefore || _settings.UsePrintScreenKey)
            ApplyPrintScreenSetting(userInitiated: false);
        else
            SaveSettings();

        UpdateDelayUi();
        UpdateUploadButton();
        UpdateHotkeyUi();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    private async void RegionCapture_Click(object sender, RoutedEventArgs e) => await StartRegionCaptureAsync();

    private void FullscreenCapture_Click(object sender, RoutedEventArgs e)
    {
        // Left-click keeps fast default capture when ScreenCaptureMode is fixed or with modifier? Show the
        // monitor/halves preset menu as specified in M11 (full default capture is the first item).
        var menu = new Forms.ContextMenuStrip { ShowImageMargin = false };
        DarkMenuRenderer.Apply(menu);

        var defaultItem = new Forms.ToolStripMenuItem(Loc.Get("Action_Fullscreen"))
        {
            Font = new Drawing.Font(menu.Font, Drawing.FontStyle.Bold)
        };
        defaultItem.Click += (_, _) => _ = StartFullscreenCaptureAsync();
        menu.Items.Add(defaultItem);
        menu.Items.Add(new Forms.ToolStripSeparator());

        TrayIconService.AddFullScreenPresetItems(menu.Items, Loc, (preset, monitorIndex) => _ = StartScreenPresetCaptureAsync(preset, monitorIndex));

        Point origin = FullscreenButton.TranslatePoint(new Point(0, FullscreenButton.ActualHeight), this);
        Point screen = PointToScreen(origin);
        menu.Show(new Drawing.Point((int)screen.X, (int)screen.Y));
    }

    private void Delay_Click(object sender, RoutedEventArgs e)
    {
        var menu = new Forms.ContextMenuStrip { ShowImageMargin = false };
        DarkMenuRenderer.Apply(menu);
        foreach (int seconds in AppSettings.TrayDelayChoices)
        {
            var item = new Forms.ToolStripMenuItem(seconds == 0 ? Loc.Get("Delay_Off") : Loc.Format("Delay_SecondsFull", seconds))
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
            StatusText.Text = Loc.Format("Error_ListWindows", ex.Message);
            return;
        }

        var menu = new Forms.ContextMenuStrip();
        DarkMenuRenderer.Apply(menu);
        bool showThumbs = _settings.ShowWindowThumbnails;
        menu.ShowImageMargin = showThumbs;

        var pick = new Forms.ToolStripMenuItem(Loc.Get("Menu_PickWindow"))
        {
            Font = new Drawing.Font(menu.Font, Drawing.FontStyle.Bold)
        };
        pick.Click += (_, _) => _ = StartWindowPickAsync();
        menu.Items.Add(pick);

        var activeItem = new Forms.ToolStripMenuItem(Loc.Get("Menu_ActiveWindow"));
        activeItem.Click += (_, _) => _ = StartActiveWindowCaptureAsync();
        menu.Items.Add(activeItem);
        menu.Items.Add(new Forms.ToolStripSeparator());

        var itemList = new List<Forms.ToolStripMenuItem>();
        if (windows.Count == 0)
        {
            menu.Items.Add(new Forms.ToolStripMenuItem(Loc.Get("Menu_NoWindows")) { Enabled = false });
        }
        else
        {
            foreach (var window in windows.Take(30))
            {
                var item = new Forms.ToolStripMenuItem(Shorten(window.Title, 60))
                {
                    ImageScaling = Forms.ToolStripItemImageScaling.None
                };
                item.Click += (_, _) => _ = CaptureWindowAsync(window);
                menu.Items.Add(item);
                itemList.Add(item);
            }
        }

        var thumbCts = new CancellationTokenSource();
        SynchronizationContext uiContext = SynchronizationContext.Current ?? new SynchronizationContext();
        menu.Closed += (_, _) =>
        {
            try { thumbCts.Cancel(); } catch { }
            WindowThumbnailProvider.DisposeItemImages(itemList);
            foreach (Forms.ToolStripItem it in menu.Items)
            {
                try { it.Dispose(); } catch { }
            }
            try { menu.Dispose(); } catch { }
            try { thumbCts.Dispose(); } catch { }
        };

        if (showThumbs && windows.Count > 0)
        {
            _ = WindowThumbnailProvider.PopulateThumbnailsAsync(menu, itemList, windows, thumbCts.Token, uiContext);
        }

        var p = PointToScreen(new Point(0, WindowButton.ActualHeight + 44));
        menu.Show(new Drawing.Point((int)p.X, (int)p.Y));
    }

    private static string Shorten(string text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return Loc.Get("Window_Untitled");
        text = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return text.Length <= max ? text : text[..(max - 1)] + "…";
    }

    // ----- Capture flows -----

    private Task RunDelayAsync()
    {
        int ms = _settings.EffectiveDelayMilliseconds;
        if (ms <= 0) return Task.CompletedTask;
        return ms >= 1000 && ms % 1000 == 0
            ? CountdownWindow.RunAsync(ms / 1000)
            : Task.Delay(ms);
    }

    private async Task StartRegionCaptureAsync(PostCaptureRequest? postOverride = null)
    {
        if (_busy) return;
        _busy = true;
        bool wasVisible = IsVisible;
        // Resolve foreground title/process BEFORE hiding PrintSync (M12 {title}/{app} tokens).
        (string fgTitle, string fgApp) = WindowCapture.GetForegroundTitleAndApp();
        try
        {
            if (IsVisible) Hide();
            await RunDelayAsync();
            using Bitmap screen = ScreenCapture.CaptureVirtualScreen();
            BitmapSource bitmapSource = ScreenCapture.ToBitmapSource(screen);

            var overlay = new CaptureOverlay(bitmapSource, _settings.SelectionImmediateOnMouseUp);
            bool? ok = overlay.ShowDialog();
            if (ok == true && overlay.SelectedPixelRect is Int32Rect pxRect)
            {
                using Bitmap cropped = ScreenCapture.Crop(screen, pxRect);
                int screenX = WindowCapture.VirtualScreenX + pxRect.X;
                int screenY = WindowCapture.VirtualScreenY + pxRect.Y;
                _settings.LastCapturedRegion = PixelRegionHelper.Format(screenX, screenY, pxRect.Width, pxRect.Height);
                try { _settings.LastCapturedMonitorDevice = Monitors.CurrentDeviceSignature(); }
                catch { _settings.LastCapturedMonitorDevice = ""; }

                if (_settings.CaptureMousepointer)
                    CursorCapture.DrawCursorOnBitmap(cropped, new Drawing.Rectangle(screenX, screenY, cropped.Width, cropped.Height));

                SaveSettings();
                await SetCaptureAsync(cropped, Loc.Get("Mode_Region"), fgTitle, fgApp, postOverride);
            }
            else if (wasVisible)
            {
                ShowMain();
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.Format("Error_CaptureFailed", ex.Message);
            AppLog.Error("Region capture failed", ex);
            if (wasVisible) ShowMain();
            else ShowSilentToast(Loc.Format("Error_CaptureFailed", ex.Message));
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task StartFixedSizeCaptureAsync(int presetIndex = 0, PostCaptureRequest? postOverride = null)
    {
        if (_busy) return;
        _busy = true;
        bool wasVisible = IsVisible;
        (string fgTitle, string fgApp) = WindowCapture.GetForegroundTitleAndApp();
        try
        {
            if (IsVisible) Hide();
            await RunDelayAsync();
            using Bitmap screen = ScreenCapture.CaptureVirtualScreen();
            var sizes = FixedSizePreset.ParseList(_settings.FixedSizes);
            var overlay = new CaptureOverlay(ScreenCapture.ToBitmapSource(screen), sizes);
            if (overlay.ShowDialog() == true && overlay.SelectedPixelRect is Int32Rect pxRect)
            {
                using Bitmap cropped = ScreenCapture.Crop(screen, pxRect);
                int screenX = WindowCapture.VirtualScreenX + pxRect.X;
                int screenY = WindowCapture.VirtualScreenY + pxRect.Y;
                _settings.LastCapturedRegion = PixelRegionHelper.Format(screenX, screenY, pxRect.Width, pxRect.Height);
                try { _settings.LastCapturedMonitorDevice = Monitors.CurrentDeviceSignature(); }
                catch { _settings.LastCapturedMonitorDevice = ""; }
                if (_settings.CaptureMousepointer)
                    CursorCapture.DrawCursorOnBitmap(cropped, new Drawing.Rectangle(screenX, screenY, cropped.Width, cropped.Height));
                SaveSettings();
                await SetCaptureAsync(cropped, Loc.Get("Mode_FixedSize"), fgTitle, fgApp, postOverride);
            }
            else if (wasVisible)
            {
                ShowMain();
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.Format("Error_CaptureFailed", ex.Message);
            AppLog.Error("Fixed-size capture failed", ex);
            if (wasVisible) ShowMain();
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task StartFullscreenCaptureAsync(PostCaptureRequest? postOverride = null)
    {
        if (_busy) return;
        _busy = true;
        bool wasVisible = IsVisible;
        (string fgTitle, string fgApp) = WindowCapture.GetForegroundTitleAndApp();
        try
        {
            if (IsVisible) Hide();
            await RunDelayAsync();
            await Task.Delay(120); // allow window compositing after hiding PrintSync

            Drawing.Rectangle targetRect;
            string label = Loc.Get("Mode_FullScreen");
            if (_settings.ScreenCaptureMode == "fixed")
            {
                var monitors = Monitors.GetMonitors();
                var vb = new Drawing.Rectangle(WindowCapture.VirtualScreenX, WindowCapture.VirtualScreenY, WindowCapture.VirtualScreenWidth, WindowCapture.VirtualScreenHeight);
                targetRect = ScreenPresetCalculator.Compute(ScreenPreset.Monitor, monitors, vb, _settings.FixedMonitorIndex);
                if (targetRect.Width > 0 && targetRect.Height > 0)
                    label = monitors[Math.Clamp(_settings.FixedMonitorIndex, 0, monitors.Count - 1)].DisplayName;
                else
                    targetRect = vb;
            }
            else
            {
                targetRect = new Drawing.Rectangle(WindowCapture.VirtualScreenX, WindowCapture.VirtualScreenY, WindowCapture.VirtualScreenWidth, WindowCapture.VirtualScreenHeight);
            }

            using Bitmap screen = ScreenCapture.CaptureRegion(targetRect.X, targetRect.Y, targetRect.Width, targetRect.Height, _settings.CaptureMousepointer);
            await SetCaptureAsync(screen, label, fgTitle, fgApp, postOverride);
        }
        catch (Exception ex)
        {
            AppLog.Error("Fullscreen capture failed", ex);
            StatusText.Text = Loc.Format("Error_CaptureFailed", ex.Message);
            if (wasVisible) ShowMain();
            else ShowSilentToast(Loc.Format("Error_CaptureFailed", ex.Message));
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task StartScreenPresetCaptureAsync(ScreenPreset preset, int monitorIndex, PostCaptureRequest? postOverride = null)
    {
        if (_busy) return;
        _busy = true;
        bool wasVisible = IsVisible;
        (string fgTitle, string fgApp) = WindowCapture.GetForegroundTitleAndApp();
        try
        {
            if (IsVisible) Hide();
            await RunDelayAsync();
            await Task.Delay(120);

            var monitors = Monitors.GetMonitors();
            var vb = new Drawing.Rectangle(WindowCapture.VirtualScreenX, WindowCapture.VirtualScreenY, WindowCapture.VirtualScreenWidth, WindowCapture.VirtualScreenHeight);
            Drawing.Rectangle rect = ScreenPresetCalculator.Compute(preset, monitors, vb, monitorIndex);
            string label = preset == ScreenPreset.Monitor
                ? monitors[Math.Clamp(monitorIndex, 0, Math.Max(0, monitors.Count - 1))].DisplayName
                : preset switch
                {
                    ScreenPreset.LeftHalf or ScreenPreset.RightHalf or ScreenPreset.TopHalf or ScreenPreset.BottomHalf => Loc.Get("Mode_ScreenPart"),
                    _ => Loc.Get("Mode_FullScreen")
                };

            using Bitmap screen = ScreenCapture.CaptureRegion(rect.X, rect.Y, rect.Width, rect.Height, _settings.CaptureMousepointer);
            await SetCaptureAsync(screen, label, fgTitle, fgApp, postOverride);
        }
        catch (Exception ex)
        {
            AppLog.Error($"Screen preset capture ({preset}) failed", ex);
            StatusText.Text = Loc.Format("Error_CaptureFailed", ex.Message);
            if (wasVisible) ShowMain();
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task StartWindowPickAsync(PostCaptureRequest? postOverride = null)
    {
        if (_busy) return;
        _busy = true;
        bool wasVisible = IsVisible;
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
                if (wasVisible) ShowMain();
                return;
            }

            await RunDelayAsync();
            if (IsVisible) Hide();
            using Bitmap bmp = WindowCapture.Capture(selected, _settings);
            await SetCaptureAsync(bmp, Loc.Get("Mode_Window"), selected.Title, selected.ProcessName, postOverride);
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.Format("Error_CaptureFailed", ex.Message);
            if (wasVisible) ShowMain();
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
        bool wasVisible = IsVisible;
        try
        {
            if (IsVisible) Hide();
            await RunDelayAsync();
            using Bitmap bmp = WindowCapture.Capture(window, _settings);
            await SetCaptureAsync(bmp, Loc.Get("Mode_Window"), window.Title, window.ProcessName);
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.Format("Error_CaptureFailed", ex.Message);
            if (wasVisible) ShowMain();
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task StartLastRegionCaptureAsync(PostCaptureRequest? postOverride = null)
    {
        if (_busy) return;
        _busy = true;
        bool wasVisible = IsVisible;
        (string fgTitle, string fgApp) = WindowCapture.GetForegroundTitleAndApp();
        try
        {
            var virtualBounds = new Drawing.Rectangle(
                WindowCapture.VirtualScreenX, WindowCapture.VirtualScreenY,
                WindowCapture.VirtualScreenWidth, WindowCapture.VirtualScreenHeight);
            if (!PixelRegionHelper.TryParse(_settings.LastCapturedRegion, out Drawing.Rectangle region) ||
                PixelRegionHelper.Intersect(region, virtualBounds) is not Drawing.Rectangle clipped)
            {
                StatusText.Text = Loc.Get("Status_NoLastRegion");
                if (wasVisible) ShowMain();
                else ShowSilentToast(Loc.Get("Status_NoLastRegion"));
                return;
            }

            try
            {
                string currentSig = Monitors.CurrentDeviceSignature();
                if (!string.IsNullOrEmpty(_settings.LastCapturedMonitorDevice) &&
                    !string.Equals(_settings.LastCapturedMonitorDevice, currentSig, StringComparison.Ordinal))
                {
                    AppLog.Info("Monitor layout changed since last region; using intersected region.");
                }
            }
            catch { }

            if (IsVisible) Hide();
            await Task.Delay(100);
            using Bitmap bmp = ScreenCapture.CaptureRegion(clipped.X, clipped.Y, clipped.Width, clipped.Height, _settings.CaptureMousepointer);
            await SetCaptureAsync(bmp, Loc.Get("Mode_Region"), fgTitle, fgApp, postOverride);
        }
        catch (Exception ex)
        {
            AppLog.Error("Last-region capture failed", ex);
            StatusText.Text = Loc.Format("Error_CaptureFailed", ex.Message);
            if (wasVisible) ShowMain();
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task StartActiveWindowCaptureAsync(PostCaptureRequest? postOverride = null)
    {
        if (_busy) return;
        _busy = true;
        bool wasVisible = IsVisible;
        try
        {
            // Hide PrintSync first so our own window/tray menus never become the "active window",
            // and resolve HWND after the delay so popups closed by hiding settle to the real app.
            if (IsVisible) Hide();
            await Task.Delay(150);
            await RunDelayAsync();

            WindowInfo? window = WindowCapture.GetActiveWindowInfo();
            if (window is null)
            {
                StatusText.Text = Loc.Get("Status_NoActiveWindow");
                if (wasVisible) ShowMain();
                else ShowSilentToast(Loc.Get("Status_NoActiveWindow"));
                return;
            }

            using Bitmap bmp = WindowCapture.Capture(window, _settings);
            await SetCaptureAsync(bmp, Loc.Get("Mode_Window"), window.Title, window.ProcessName, postOverride);
        }
        catch (Exception ex)
        {
            AppLog.Error("Active-window capture failed", ex);
            StatusText.Text = Loc.Format("Error_CaptureFailed", ex.Message);
            if (wasVisible) ShowMain();
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task CaptureClipboardImageAsync(PostCaptureRequest? postOverride = null)
    {
        if (_busy) return;
        _busy = true;
        bool wasVisible = IsVisible;
        try
        {
            byte[]? png = await ClipboardHelper.TryGetImageAsync();
            if (png is null)
            {
                StatusText.Text = Loc.Get("Status_ClipboardNoImage");
                if (wasVisible) ShowMain();
                else ShowSilentToast(Loc.Get("Status_ClipboardNoImage"));
                return;
            }

            using var ms = new MemoryStream(png, writable: false);
            using Bitmap bmp = new Bitmap(ms);
            await SetCaptureAsync(bmp, Loc.Get("Mode_Clipboard"), "", "", postOverride);
        }
        catch (Exception ex)
        {
            AppLog.Error("Clipboard image capture failed", ex);
            StatusText.Text = Loc.Format("Status_ClipboardFailed", ex.Message);
            if (wasVisible) ShowMain();
        }
        finally
        {
            _busy = false;
        }
    }

    // ----- Preview, clipboard, save and M12 post-capture pipeline -----

    private sealed record PostCaptureRequest(string Mode, List<string>? Destinations = null);

    private async Task SetCaptureAsync(Bitmap bmp, string mode, string title, string appName = "",
        PostCaptureRequest? postOverride = null, bool forceShowMain = false)
    {
        byte[] png = ScreenCapture.ToPng(bmp);
        string info = $"{bmp.Width} × {bmp.Height} px · PNG · {mode}";
        string status = Loc.Format("Status_CapturedSaved", mode);

        NotificationSoundHelper.PlayCameraSound(_settings);

        var ctx = new ExportContext
        {
            Settings = _settings,
            PngBytes = png,
            OriginalPngBytes = png,
            Width = bmp.Width,
            Height = bmp.Height,
            Title = title ?? "",
            AppName = appName ?? "",
            Mode = mode ?? "",
            Timestamp = DateTimeOffset.Now
        };

        if (_settings.SaveToLibrary)
        {
            try
            {
                CaptureRecord record = _history.Add(png, bmp.Width, bmp.Height, mode ?? "", title ?? "");
                ctx.SourceRecordId = record.Id;
                ctx.LibraryFilePath = record.FilePath;
                AddToRecent(record);
            }
            catch (Exception ex)
            {
                status = Loc.Format("Status_CapturedLibraryFailed", mode ?? "", ex.Message);
            }
        }
        else
        {
            _currentRecordId = null;
        }

        PresentPng(png, info, status);
        await RunPostCaptureAsync(ctx, postOverride, forceShowMain);
    }

    private DestinationDependencies BuildDestinationDeps() => new()
    {
        SettingsProvider = () => _settings,
        History = _history,
        Ocr = _ocr,
        Upload = _upload,
        OpenEditorAsync = OpenEditorForPipelineAsync
    };

    private async Task RunPostCaptureAsync(ExportContext ctx, PostCaptureRequest? postOverride, bool forceShowMain)
    {
        string mode = AppSettings.NormalizePostCaptureMode(postOverride?.Mode ?? (forceShowMain ? AppSettings.PostModePreview : _settings.PostCaptureMode));
        var deps = BuildDestinationDeps();
        var dispatcher = new DestinationDispatcher(CoreDestinationFactory.CreateHandlers(deps));

        if (mode == AppSettings.PostModePreview)
        {
            PresentPng(ctx.PngBytes, $"{ctx.Width} × {ctx.Height} px · PNG · {ctx.Mode}", StatusText.Text);
            ShowMain();
            return;
        }

        if (mode == AppSettings.PostModePicker)
        {
            var available = dispatcher.GetAvailableInOrder(ctx.Settings, ctx, DestinationCatalog.PickerOrder);
            // Owner intentionally left null so closing/dismissing the Picker never reactivates MainWindow.
            var picker = new DestinationPickerWindow(ctx, available);
            bool? ok = picker.ShowDialog();
            if (ok == true && picker.SelectedDestinationId is { Length: > 0 } chosenId)
            {
                DestinationDispatchSummary summary = await dispatcher.RunAsync(ctx.Settings, ctx, [chosenId]);
                ApplyPostPipelineOutcome(summary, forceShowMain);
            }
            else
            {
                // Esc / click outside: capture already lives in Library (when SaveToLibrary=true); never open MainWindow.
                AppLog.Info("Post-capture Picker dismissed without choosing a destination.");
            }
            return;
        }

        // Auto mode: run ordered destinations sequentially without showing MainWindow or stealing focus.
        List<string> ids = postOverride?.Destinations ?? ctx.Settings.AutoPostDestinations;
        if (ids.Count == 0) return;
        DestinationDispatchSummary autoSummary = await dispatcher.RunAsync(ctx.Settings, ctx, ids);
        ApplyPostPipelineOutcome(autoSummary, forceShowMain);
    }

    private void ApplyPostPipelineOutcome(DestinationDispatchSummary summary, bool forceShowMain)
    {
        ExportContext ctx = summary.Context;
        if (!ReferenceEquals(ctx.PngBytes, _lastPng))
            PresentPng(ctx.PngBytes, $"{ctx.Width} × {ctx.Height} px · PNG · {ctx.Mode}", summary.LastMessage ?? StatusText.Text);

        if (summary.Errors.Count > 0 && !summary.AnySucceeded)
            StatusText.Text = string.Join(" · ", summary.Errors);
        else if (!string.IsNullOrWhiteSpace(summary.LastMessage))
            StatusText.Text = summary.LastMessage!;

        SaveSettings();

        if (forceShowMain || summary.AnyOpenedWindow) return;
        if (!summary.AnySucceeded && summary.Errors.Count == 0) return; // Pure user cancel without writes.

        if (_settings.ShowToastNotifications)
        {
            string message = summary.Errors.Count > 0 && !summary.AnySucceeded
                ? string.Join("\n", summary.Errors)
                : summary.LastMessage ?? Loc.Get("Dest_SavedInLibrary");

            string? toastFile = summary.LastOutputPath ?? ctx.LibraryFilePath ?? ctx.OutputPath;
            byte[] pngSnapshot = ctx.PngBytes;
            string? url = summary.LastUrl;
            ToastManager.Show(
                _settings,
                message,
                ScreenCapture.FromPng(pngSnapshot),
                toastFile,
                url,
                () => _ = OpenBytesInEditorWindowAsync(pngSnapshot, ctx.Title),
                msg => StatusText.Text = msg);
        }
    }

    private void ShowSilentToast(string message)
    {
        if (!_settings.ShowToastNotifications || _exiting) return;
        try { ToastManager.Show(_settings, message, null, null, null, null, m => StatusText.Text = m); }
        catch { }
    }

    private Task<byte[]?> OpenEditorForPipelineAsync(ExportContext ctx)
    {
        CaptureRecord? record = ctx.SourceRecordId is { } srcId ? _history.GetById(srcId) : null;
        string mode = string.IsNullOrWhiteSpace(record?.Mode) ? Loc.Get("Mode_Edited") : record!.Mode;
        EditorSessionController? session = (record is not null || _settings.SaveToLibrary)
            ? new EditorSessionController(new HistoryEditorCaptureStore(_history), record, mode, ctx.Title ?? "")
            : null;

        return RunEditorModalAsync(ctx.PngBytes, ctx.Title ?? "", session);
    }

    private async Task OpenBytesInEditorWindowAsync(byte[] png, string title)
    {
        try
        {
            using var ms = new MemoryStream(png, writable: false);
            using var bmp = new Bitmap(ms);
            await OpenEditorForPipelineAsync(new ExportContext
            {
                Settings = _settings,
                PngBytes = png,
                Width = bmp.Width,
                Height = bmp.Height,
                Title = title
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("Failed to open image in Editor from toast: " + ex.Message);
        }
    }

    /// <summary>
    /// Runs EditorWindow modally bound to an optional <see cref="EditorSessionController"/>. Non-closing Save
    /// and Apply both update an existing Library record in place (never appending duplicate rows).
    /// </summary>
    private Task<byte[]?> RunEditorModalAsync(byte[] png, string title, EditorSessionController? session)
    {
        byte[]? lastSavedBytes = null;
        CaptureRecord? lastSavedRecord = null;

        var editor = new EditorWindow(png, _settings, session, BuildDestinationDeps(), title, "PrintSync");
        editor.SavedToLibrary += record =>
        {
            try { lastSavedBytes = File.ReadAllBytes(record.FilePath); } catch { lastSavedBytes = null; }
            lastSavedRecord = record;
            RefreshRecentAfterLibrarySave(record);
            _currentRecordId = record.Id;
        };
        if (IsVisible) editor.Owner = this;
        else editor.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        bool? ok = editor.ShowDialog();
        if (ok != true || editor.EditedPng is not byte[] edited) return Task.FromResult<byte[]?>(null);

        string status = Loc.Get("Status_EditedSaved");
        if (session is not null && (session.CurrentRecord is not null || _settings.SaveToLibrary))
        {
            try
            {
                if (lastSavedBytes is null || !lastSavedBytes.AsSpan().SequenceEqual(edited))
                {
                    int w, h;
                    using (var ms = new MemoryStream(edited, writable: false))
                    using (var bmp = new Bitmap(ms)) { w = bmp.Width; h = bmp.Height; }
                    EditorSaveResult saved = session.Save(edited, w, h);
                    lastSavedRecord = saved.Record;
                }
                if (lastSavedRecord is not null)
                {
                    _currentRecordId = lastSavedRecord.Id;
                    RefreshRecentAfterLibrarySave(lastSavedRecord);
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("Failed to persist edited image to Library: " + ex.Message);
                status = Loc.Format("Status_EditedLibraryFailed", ex.Message);
            }
        }

        PresentPng(edited, BuildInfoLine(edited), status);
        return Task.FromResult<byte[]?>(edited);
    }

    private static string BuildInfoLine(byte[] png)
    {
        int width, height;
        using (var ms = new MemoryStream(png, writable: false))
        using (var bmp = new Bitmap(ms)) { width = bmp.Width; height = bmp.Height; }
        return $"{width} × {height} px · PNG · {Loc.Get("Mode_Edited")}";
    }

    private void RefreshRecentAfterLibrarySave(CaptureRecord record)
    {
        long? selectedId = (RecentList.SelectedItem as RecentItem)?.Id;
        try
        {
            _allRecent.Clear();
            foreach (CaptureRecord r in _history.GetRecent(_settings.MaxHistory))
                _allRecent.Add(new RecentItem(r));
            ApplyRecentFilter();

            long keepId = selectedId ?? record.Id;
            RecentItem? toSelect = _recent.FirstOrDefault(r => r.Id == keepId);
            _suppressSelection = true;
            RecentList.SelectedItem = toSelect;
            _suppressSelection = false;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Failed to refresh recent list after Library save: " + ex.Message);
        }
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
        CaptureInfo.Text = Loc.Get("Status_ReadyLibrary");
        CopyButton.IsEnabled = false;
        SaveButton.IsEnabled = false;
        EditButton.IsEnabled = false;
        CopyTextButton.IsEnabled = false;
        UpdateUploadButton();
    }

    private void Edit_Click(object sender, RoutedEventArgs e) => OpenEditor();

    private void OpenEditor()
    {
        if (_lastPng is null) return;
        try
        {
            CaptureRecord? record = _currentRecordId is { } id ? _history.GetById(id) : null;
            string mode = string.IsNullOrWhiteSpace(record?.Mode) ? Loc.Get("Mode_Edited") : record!.Mode;
            EditorSessionController? session = (record is not null || _settings.SaveToLibrary)
                ? new EditorSessionController(new HistoryEditorCaptureStore(_history), record, mode, record?.Title ?? "")
                : null;
            _ = RunEditorModalAsync(_lastPng, record?.Title ?? "", session);
        }
        catch (Exception ex) { StatusText.Text = Loc.Format("Error_ReadEdited", ex.Message); }
    }

    private void OpenLastInExplorer()
    {
        string? path = _settings.LastExportedFilePath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            try { path = _history.GetLatestCaptureFilePath(); } catch { path = null; }
        }

        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            RevealInExplorer(path);
            return;
        }

        try
        {
            string fallbackDir = Directory.Exists(_settings.EffectiveOutputDirectory)
                ? _settings.EffectiveOutputDirectory
                : Path.Combine(AppSettings.DataDirectory, "Library");
            Directory.CreateDirectory(fallbackDir);
            System.Diagnostics.Process.Start("explorer.exe", $"\"{fallbackDir}\"");
        }
        catch (Exception ex)
        {
            AppLog.Warn("OpenLastInExplorer failed: " + ex.Message);
        }
    }

    private async void OpenLastInEditor()
    {
        byte[]? png = _lastPng;
        try
        {
            string? latest = _history.GetLatestCaptureFilePath();
            if (!string.IsNullOrWhiteSpace(latest) && File.Exists(latest)) png = await File.ReadAllBytesAsync(latest);
            else if (png is null && !string.IsNullOrWhiteSpace(_settings.LastExportedFilePath) && File.Exists(_settings.LastExportedFilePath))
                png = await File.ReadAllBytesAsync(_settings.LastExportedFilePath);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Failed to load last capture for editing: " + ex.Message);
        }

        if (png is not null)
            await OpenBytesInEditorWindowAsync(png, "");
        else
            ShowSilentToast(Loc.Get("Status_NoLastCaptureToOpen"));
    }

    private void Uploads_Click(object sender, RoutedEventArgs e)
    {
        var menu = new Forms.ContextMenuStrip { ShowImageMargin = false };
        DarkMenuRenderer.Apply(menu);

        IReadOnlyList<UploadRecord> uploads;
        try { uploads = _history.GetRecentUploads(20); }
        catch { uploads = Array.Empty<UploadRecord>(); }

        if (uploads.Count == 0)
        {
            menu.Items.Add(new Forms.ToolStripMenuItem(Loc.Get("Uploads_Empty")) { Enabled = false });
        }
        else
        {
            menu.Items.Add(new Forms.ToolStripMenuItem(Loc.Get("Uploads_Hint")) { Enabled = false });
            foreach (UploadRecord u in uploads)
            {
                string url = u.Url;
                var item = new Forms.ToolStripMenuItem(Loc.Format("Uploads_CopyLinkFmt", Shorten(url, 46)))
                {
                    ToolTipText = $"{u.Timestamp.ToLocalTime():yyyy-MM-dd HH:mm} · {u.Provider} · {url}"
                };
                item.Click += async (_, _) =>
                {
                    bool ok = await ClipboardHelper.CopyTextAsync(url);
                    StatusText.Text = ok ? Loc.Get("Status_LinkCopiedShort") : Loc.Get("Status_ClipboardCopyFailed");
                };
                menu.Items.Add(item);
            }
        }

        menu.Closed += (_, _) =>
        {
            foreach (Forms.ToolStripItem it in menu.Items) { try { it.Dispose(); } catch { } }
            try { menu.Dispose(); } catch { }
        };

        var p = UploadsButton.PointToScreen(new Point(0, UploadsButton.ActualHeight));
        menu.Show(new Drawing.Point((int)p.X, (int)p.Y));
    }

    // ----- M6: scrolling capture, animated GIF and recipes -----

    private async void ScrollingCapture_Click(object sender, RoutedEventArgs e) => await StartScrollingCaptureAsync();

    private async Task StartScrollingCaptureAsync(PostCaptureRequest? postOverride = null)
    {
        if (_busy) return;
        _busy = true;
        bool wasVisible = IsVisible;
        try
        {
            if (IsVisible) Hide();
            await RunDelayAsync();
            await Task.Delay(150);

            var overlay = new WindowPickOverlay(WindowCapture.GetWindows());
            if (overlay.ShowDialog() != true || overlay.SelectedWindow is not WindowInfo selected)
            {
                if (wasVisible) ShowMain();
                return;
            }

            StatusText.Text = Loc.Get("Status_ScrollingStart");
            var service = new ScrollingCaptureService();
            using Bitmap stitched = await service.CaptureAsync(selected, maxSteps: 14);
            await SetCaptureAsync(stitched, Loc.Get("Mode_Scrolling"), selected.Title, selected.ProcessName, postOverride);
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.Format("Error_CaptureFailed", ex.Message);
            if (wasVisible) ShowMain();
        }
        finally
        {
            _busy = false;
        }
    }

    private async void RecordGif_Click(object sender, RoutedEventArgs e) => await StartRecordGifAsync();

    private async Task StartRecordGifAsync()
    {
        if (_busy) return;
        _busy = true;
        List<Bitmap>? frames = null;
        try
        {
            Hide();
            await RunDelayAsync();
            using (Bitmap screen = ScreenCapture.CaptureVirtualScreen())
            {
                var overlay = new CaptureOverlay(ScreenCapture.ToBitmapSource(screen));
                if (overlay.ShowDialog() != true || overlay.SelectedPixelRect is not Int32Rect rect)
                {
                    ShowMain();
                    return;
                }

                int sx = WindowCapture.VirtualScreenX + rect.X;
                int sy = WindowCapture.VirtualScreenY + rect.Y;
                int duration = GifRecorder.DurationChoices.Contains(_settings.GifDurationSeconds) ? _settings.GifDurationSeconds : 5;
                var progress = new Progress<int>(p => StatusText.Text = Loc.Format("Status_GifRecording", p + "%"));
                frames = await GifRecorder.RecordAsync(sx, sy, rect.Width, rect.Height, duration, percentProgress: progress);
            }

            StatusText.Text = Loc.Get("Status_GifEncoding");
            byte[] gif = await Task.Run(() => GifEncoder.Encode(frames, GifRecorder.DelayCentisecondsForFps()));
            ShowMain();

            var dialog = new SaveFileDialog
            {
                Title = Loc.Get("Action_RecordGif"),
                Filter = "GIF image (*.gif)|*.gif",
                DefaultExt = ".gif",
                AddExtension = true,
                FileName = _settings.BuildFileName(DateTime.Now) + ".gif"
            };
            if (dialog.ShowDialog(this) != true) return;

            string path = Path.ChangeExtension(dialog.FileName, ".gif");
            await File.WriteAllBytesAsync(path, gif);
            byte[] previewPng = ScreenCapture.ToPng(frames[0]);
            PresentPng(previewPng, $"{frames[0].Width} × {frames[0].Height} px · GIF", Loc.Format("Status_GifSaved", path));
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.Format("Error_CaptureFailed", ex.Message);
            ShowMain();
        }
        finally
        {
            if (frames is not null)
                foreach (Bitmap f in frames) f.Dispose();
            _busy = false;
        }
    }

    private void Recipes_Click(object sender, RoutedEventArgs e)
    {
        var menu = new Forms.ContextMenuStrip { ShowImageMargin = false };
        DarkMenuRenderer.Apply(menu);

        if (_settings.Recipes.Count == 0)
        {
            menu.Items.Add(new Forms.ToolStripMenuItem(Loc.Get("Menu_NoRecipes")) { Enabled = false });
        }
        else
        {
            foreach (CaptureRecipe recipe in _settings.Recipes)
            {
                CaptureRecipe captured = recipe;
                var item = new Forms.ToolStripMenuItem(captured.Name) { ToolTipText = captured.Mode };
                item.Click += (_, _) => _ = RunRecipeAsync(captured);
                menu.Items.Add(item);
            }
            menu.Items.Add(new Forms.ToolStripSeparator());
        }

        var manage = new Forms.ToolStripMenuItem(Loc.Get("Menu_ManageRecipes"));
        manage.Click += (_, _) => OpenSettings();
        menu.Items.Add(manage);

        Point origin = RecipesButton.TranslatePoint(new Point(0, RecipesButton.ActualHeight), this);
        Point screen = PointToScreen(origin);
        menu.Show(new Drawing.Point((int)screen.X, (int)screen.Y));
    }

    private async Task RunRecipeAsync(CaptureRecipe recipe)
    {
        if (_busy) return;
        int previousDelaySec = _settings.DelaySeconds;
        int previousDelayMs = _settings.DelayMilliseconds;
        _settings.DelaySeconds = recipe.DelaySeconds;
        _settings.DelayMilliseconds = recipe.DelaySeconds * 1000;

        PostCaptureRequest postOverride = recipe.PostAction switch
        {
            CaptureRecipe.PostCopy => new PostCaptureRequest(AppSettings.PostModeAuto, ["copy_image"]),
            CaptureRecipe.PostEdit => new PostCaptureRequest(AppSettings.PostModeAuto, ["open_editor"]),
            CaptureRecipe.PostPicker => new PostCaptureRequest(AppSettings.PostModePicker),
            CaptureRecipe.PostSaveDirect => new PostCaptureRequest(AppSettings.PostModeAuto, ["save_direct"]),
            CaptureRecipe.PostUpload => new PostCaptureRequest(AppSettings.PostModeAuto, ["upload"]),
            _ => new PostCaptureRequest(AppSettings.PostModePreview)
        };

        StatusText.Text = Loc.Format("Status_RecipeRunning", recipe.Name);
        try
        {
            switch (recipe.Mode)
            {
                case CaptureRecipe.ModeFullscreen:
                    await StartFullscreenCaptureAsync(postOverride);
                    break;
                case CaptureRecipe.ModeWindow:
                    await StartWindowPickAsync(postOverride);
                    break;
                default:
                    await StartRegionCaptureAsync(postOverride);
                    break;
            }
        }
        finally
        {
            _settings.DelaySeconds = previousDelaySec;
            _settings.DelayMilliseconds = previousDelayMs;
            UpdateDelayUi();
        }
    }

    private async void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_lastPng is null) return;
        bool ok = await ClipboardHelper.CopyImageAsync(_lastPng, _settings.ClipboardFormats);
        StatusText.Text = ok ? Loc.Get("Status_ImageCopied") : Loc.Get("Status_ClipboardCopyFailed");
    }

    private async void CopyText_Click(object sender, RoutedEventArgs e) => await ExtractTextAsync();

    private async Task ExtractTextAsync()
    {
        if (_lastPng is null || _ocrBusy) return;
        _ocrBusy = true;
        byte[] png = _lastPng;
        long? recordId = _currentRecordId;
        CopyTextButton.IsEnabled = false;
        StatusText.Text = Loc.Get("Status_OcrReading");
        try
        {
            OcrResult result = await _ocr.RecognizeAsync(png);
            string text = result.Text.Trim();
            if (text.Length == 0)
            {
                StatusText.Text = Loc.Format("Status_OcrNoText", result.ProviderName);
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
                    historyWarning = Loc.Format("Status_OcrLibraryWarn", ex.Message);
                }
            }

            bool copied = await TryCopyTextAsync(text);
            StatusText.Text = copied
                ? Loc.Format("Status_OcrCopied", text.Length, result.ProviderName, historyWarning)
                : Loc.Format("Status_OcrCopyBusy", result.ProviderName, historyWarning);
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.Format("Status_OcrFailed", ex.Message);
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
            Title = Loc.Get("Dialog_SaveCapture"),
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
            if (_settings.TemplateUsesCounter)
            {
                _settings.AdvanceFilenameCounter();
                SaveSettings();
            }
            StatusText.Text = Loc.Format("Status_Saved", ImageEncoder.DisplayName(format), path);
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.Format("Status_SaveFailed", ex.Message);
        }
    }

    private async void Upload_Click(object sender, RoutedEventArgs e) => await UploadCurrentAsync();

    private async Task UploadCurrentAsync()
    {
        if (_lastPng is null || _uploadBusy) return;
        _uploadBusy = true;
        UpdateUploadButton();
        StatusText.Text = Loc.Get("Status_Uploading");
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
            if (_settings.TemplateUsesCounter)
            {
                _settings.AdvanceFilenameCounter();
                SaveSettings();
            }

            if (!string.IsNullOrWhiteSpace(result.Url))
            {
                bool copied = await TryCopyTextAsync(result.Url);
                StatusText.Text = Loc.Format(copied ? "Status_UploadedLinkCopied" : "Status_Uploaded", result.ProviderName, result.Url);
            }
            else
            {
                StatusText.Text = Loc.Format("Status_UploadedNoLink", result.ProviderName);
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.Format("Status_UploadFailed", ex.Message);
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
            StatusText.Text = Loc.Format("Status_LibraryLoadError", ex.Message);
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
        string normalizedQuery = LibraryFilter.FoldAccents(query);
        IEnumerable<RecentItem> matches = query.Length == 0
            ? _allRecent
            : _allRecent.Where(r => LibraryFilter.Matches(r.OcrText, r.Title, r.Mode, r.FilePath, r.Timestamp, normalizedQuery));

        _suppressSelection = true;
        _recent.Clear();
        foreach (RecentItem item in matches) _recent.Add(item);
        _suppressSelection = false;

        RecentCountText.Text = query.Length == 0
            ? $"{_allRecent.Count} / {_settings.MaxHistory}"
            : Loc.Format("Recent_FilteredCount", _recent.Count, _allRecent.Count);
    }

    /// <summary>Drops combining marks so "ola" matches "Olá" and vice versa.</summary>
    private static string FoldAccents(string value) => LibraryFilter.FoldAccents(value);

    private void RecentList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection) return;
        if (RecentList.SelectedItem is not RecentItem item) return;

        try
        {
            byte[] png = File.ReadAllBytes(item.FilePath);
            _currentRecordId = item.Id;
            string info = $"{item.Width} × {item.Height} px · PNG · {item.Mode}";
            PresentPng(png, info, Loc.Format("Status_OpenedLibrary", item.Timestamp.ToLocalTime().ToString("HH:mm:ss")));
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.Format("Status_CaptureOpenError", ex.Message);
        }
    }

    private void RecentList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source) return;
        if (ItemsControl.ContainerFromElement(RecentList, source) is not ListBoxItem container) return;
        if (container.DataContext is RecentItem item)
        {
            e.Handled = true;
            OpenLibraryItemInEditor(item);
        }
    }

    private void OpenLibraryItemInEditor(RecentItem item)
    {
        try
        {
            CaptureRecord? record = _history.GetById(item.Id);
            string path = record?.FilePath ?? item.FilePath;
            if (!File.Exists(path))
            {
                StatusText.Text = Loc.Format("Status_CaptureOpenError", path);
                return;
            }
            byte[] png = File.ReadAllBytes(path);
            _currentRecordId = item.Id;
            string mode = record?.Mode ?? item.Mode;
            string title = record?.Title ?? item.Title;
            var session = new EditorSessionController(new HistoryEditorCaptureStore(_history), record, mode, title);
            _ = RunEditorModalAsync(png, title, session);
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.Format("Status_CaptureOpenError", ex.Message);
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
        DarkMenuRenderer.Apply(menu);
        var editItem = new Forms.ToolStripMenuItem(Loc.Get("Action_Edit"));
        editItem.Click += (_, _) => OpenLibraryItemInEditor(item);
        menu.Items.Add(editItem);
        menu.Items.Add(new Forms.ToolStripSeparator());

        var copy = new Forms.ToolStripMenuItem(Loc.Get("Action_CopyImage")) { Enabled = _lastPng is not null };
        copy.Click += async (_, _) =>
        {
            if (_lastPng is null) return;
            bool ok = await ClipboardHelper.CopyImageAsync(_lastPng, _settings.ClipboardFormats);
            StatusText.Text = ok ? Loc.Get("Status_ImageCopied") : Loc.Get("Status_ClipboardCopyFailed");
        };
        menu.Items.Add(copy);

        var openFolder = new Forms.ToolStripMenuItem("Show in Explorer");
        openFolder.Click += (_, _) => RevealInExplorer(item.FilePath);
        menu.Items.Add(openFolder);

        menu.Items.Add(new Forms.ToolStripSeparator());
        var delete = new Forms.ToolStripMenuItem(Loc.Get("Recent_DeleteToolTip"));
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
            StatusText.Text = Loc.Format("Status_DeleteError", ex.Message);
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
        StatusText.Text = Loc.Get("Status_CaptureDeleted");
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
