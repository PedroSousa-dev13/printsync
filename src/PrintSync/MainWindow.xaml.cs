using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PrintSync.Services;
using PrintSync.Services.Theme;
using PrintSync.Services.Capture;
using PrintSync.Services.Destinations;
using PrintSync.Services.Diagnostics;
using PrintSync.Services.Export;
using PrintSync.Services.Editor;
using PrintSync.Services.Ipc;
using PrintSync.Services.Integrations;
using PrintSync.Services.Logging;
using PrintSync.Services.Mcp;
using PrintSync.Services.Ocr;
using PrintSync.Services.Performance;
using PrintSync.Services.Scan;
using PrintSync.Services.Video;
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
    private readonly BackgroundOcrIndexer _ocrIndexer;
    private readonly PrintSyncTools _mcpTools;
    private readonly UploadService _upload = new();
    private readonly List<RecentItem> _allRecent = [];
    private readonly ObservableCollection<RecentItem> _recent = [];
    private readonly TrayIconService _tray;

    private HotkeyManager? _hotkeyManager;
    private IpcServer? _ipcServer;
    private System.IO.FileSystemWatcher? _settingsWatcher;
    private System.Threading.Timer? _reloadDebounceTimer;
    private System.Threading.Timer? _workingSetTimer;
    private DateTime _hiddenSinceUtc = DateTime.MinValue;
    private DateTime _lastOwnSaveUtc = DateTime.MinValue;
    private bool _settingsDialogOpen;

    private byte[]? _lastPng;
    private long? _currentRecordId;
    private string _currentQrText = "";
    private bool _printScreenHotkeyRegistered;
    private PrintScreenKeyHook? _printScreenKeyHook;
    private bool _ocrBusy;
    private bool _uploadBusy;
    private bool _busy;
    private bool _exiting;
    private bool _hiddenHintShown;
    private bool _suppressSelection;
    private int _recentLoadVersion;

    private static Localizer Loc => Localizer.Instance;

    public MainWindow()
    {
        _settings = AppSettings.Load();
        Loc.SetLanguagePreference(_settings.Language);

        try
        {
            Directory.CreateDirectory(_settings.EffectiveOutputDirectory);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not create the configured capture folder '{_settings.EffectiveOutputDirectory}'", ex);
        }

        InitializeComponent();
        UpdateWindowStateButton();

        _history = new HistoryStore(_settings.MaxHistory);
        _ocrIndexer = new BackgroundOcrIndexer(_history, _ocr,
            (id, text) => Dispatcher.BeginInvoke(() => OnBackgroundOcrIndexed(id, text)),
            settingsProvider: () => _settings);
        _mcpTools = CreateMcpTools();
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
                TextMode = () => StartTextModeCaptureAsync(),
                OpenImageFile = OpenImageFileFromDialog,
                RunRecipe = r => _ = RunRecipeAsync(r),
                ManageRecipes = () => OpenRecipesManager(),
                OpenLastInExplorer = OpenLastInExplorer,
                OpenLastInEditor = OpenLastInEditor,
                QuickPreferences = () => OpenQuickPreferences(),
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
        UpdateHotkeyUi();
        Loc.LanguageChanged += (_, _) =>
        {
            UpdateDelayUi();
            UpdateHotkeyUi();
            ApplyRecentFilter();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);
        WorkAreaMaximizer.Attach(this);
        _hotkeyManager = new HotkeyManager(_hwnd);
        RegisterHotkeys();
        ApplyStartupPreference();
        ApplyPrintScreenOnStartup();
        StartIpcAndWatcher();
        SystemEvents.UserPreferenceChanged += OnSystemPreferencesChanged;
        _workingSetTimer = new System.Threading.Timer(_ => TrimWorkingSetIfIdle(), null, 5000, 5000);
        ScheduleOcrPrewarm();
        ApplyRdpRendering();
        AppLog.Info($"MainWindow initialized (hwnd={_hwnd}, hotkeys={string.Join(",", _settings.Hotkeys.ResolveAll().Keys)}, optimizeForRdp={_settings.EffectiveOptimizeForRdp})");
        if (App.StartMinimized)
        {
            Hide();
            _hiddenSinceUtc = DateTime.UtcNow;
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
            if (string.Equals(Path.GetExtension(path), ".psync", StringComparison.OrdinalIgnoreCase))
            {
                EditorDocument document = ProjectFileService.LoadDocument(path);
                string title = Path.GetFileNameWithoutExtension(path);
                using Bitmap rendered = document.Render();
                byte[] projectPng = ScreenCapture.ToPng(rendered);
                EditorSessionController? projectSession = _settings.SaveToLibrary
                    ? CreateEditorSession(null, Loc.Get("Mode_Edited"), title)
                    : null;
                await RunEditorModalAsync(projectPng, title, projectSession, document);
                return;
            }

            using Bitmap bmp = ScreenCapture.LoadBitmapAnyFormat(path);
            await SetCaptureAsync(bmp, Loc.Get("Mode_Opened"), Path.GetFileName(path), "", forceShowMain: true, saveCaptureToFolder: false);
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
            _hiddenSinceUtc = DateTime.UtcNow;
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
        _ocrIndexer.Dispose();
        _mcpTools.Dispose();
        _ocr.Dispose();
        _upload.Dispose();
        _workingSetTimer?.Dispose();
        _workingSetTimer = null;
        SystemEvents.UserPreferenceChanged -= OnSystemPreferencesChanged;
        base.OnClosed(e);
    }

    /// <summary>Preloads OCR ONNX models in the background so the first OCR action is not slow.</summary>
    private void ScheduleOcrPrewarm()
    {
        if (!_settings.AutoOcrIndexing || !_settings.PrewarmOcr) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(3000);
                using Bitmap tiny = new(8, 8);
                using (Drawing.Graphics g = Drawing.Graphics.FromImage(tiny)) g.Clear(Drawing.Color.White);
                byte[] png = ScreenCapture.ToPng(tiny);
                await _ocr.RecognizeAsync(png);
                AppLog.Info("OCR models prewarmed");
            }
            catch (Exception ex)
            {
                AppLog.Warn("OCR prewarm failed: " + ex.Message);
            }
        });
    }

    private void ApplyRdpRendering()
    {
        BitmapScalingMode mode = _settings.EffectiveOptimizeForRdp
            ? BitmapScalingMode.LowQuality
            : BitmapScalingMode.HighQuality;
        try
        {
            RenderOptions.SetBitmapScalingMode(RecentList, mode);
            if (PreviewImage is not null) RenderOptions.SetBitmapScalingMode(PreviewImage, mode);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Could not apply RDP rendering mode", ex);
        }
    }

    private void TrimWorkingSetIfIdle()
    {
        if (!_settings.MinimizeWorkingSetSize || IsVisible || _hiddenSinceUtc == DateTime.MinValue) return;
        if ((DateTime.UtcNow - _hiddenSinceUtc).TotalSeconds < 10) return;
        _hiddenSinceUtc = DateTime.MinValue;
        if (PerformanceTuning.TrimWorkingSet())
            AppLog.Info("Trimmed process working set");
    }

    private void OnSystemPreferencesChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General) return;
        if (!string.Equals(_settings.UiTheme, ThemeService.System, StringComparison.OrdinalIgnoreCase)) return;
        try { Dispatcher.BeginInvoke(new Action(() => ApplySettingsToRuntime())); }
        catch (Exception ex) { AppLog.Warn("Could not refresh theme after a system preference change", ex); }
    }

    /// <summary>Applies all settings that affect the running UI (theme, hotkeys, language, Library size, upload UI).</summary>
    private void ApplySettingsToRuntime()
    {
        ThemeService.Apply(_settings.UiTheme);
        _tray.RefreshTheme();
        Loc.SetLanguagePreference(_settings.Language);
        _history.MaxItems = _settings.MaxHistory;
        _history.Trim();
        LoadRecent();
        ApplyHotkeys();
        ApplyStartupPreference();
        EnsurePrintScreenStateApplied();
        UpdateDelayUi();
        UpdateUploadButton();
        UpdatePrintButton();
        ApplyRdpRendering();
        _tray.RefreshHideTrayIcon();
    }

    /// <summary>Synchronizes the HKCU Run entry with the persisted preference (enabled by default).</summary>
    private void ApplyStartupPreference()
    {
        if (AppSettings.DataDirectoryOverride is not null) return;
        try
        {
            var startup = new StartupService();
            if (_settings.RunAtStartup)
            {
                string command = startup.BuildCommand();
                if (command.Length > 0 && !startup.IsEnabled(command))
                    startup.SetEnabled(true);
            }
            else if (startup.IsEnabled())
            {
                startup.SetEnabled(false);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Could not apply the Windows startup preference", ex);
        }
    }

    private bool EnsureSettingsAllowed()
    {
        if (!_settings.DisableSettings) return true;
        MessageBox.Show(
            Loc.Get("Settings_DisabledMessage"),
            "PrintSync", MessageBoxButton.OK, MessageBoxImage.Information);
        return false;
    }

    private void OpenQuickPreferences()
    {
        if (!EnsureSettingsAllowed()) return;
        var dialog = new QuickSettingsWindow(_settings);
        if (IsVisible) dialog.Owner = this;
        else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (dialog.ShowDialog() != true) return;
        dialog.ApplyTo(_settings);
        SaveSettings();
        ApplySettingsToRuntime();
        StatusText.Text = Loc.Get("Status_SettingsSaved");
    }

    private void RegisterHotkeys() => ApplyHotkeys();

    private void ApplyHotkeys()
    {
        if (_hotkeyManager is null || _hwnd == IntPtr.Zero) return;
        if (!_settings.HotkeysEnabled)
        {
            _hotkeyManager.UnregisterAll();
            UpdateHotkeyUi();
            StatusText.Text = Loc.Get("Status_HotkeysDisabled");
            return;
        }
        var report = _hotkeyManager.Apply(BuildHotkeysWithRecipes());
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

    private static string RecipeHotkeyAction(string recipeId) => "recipe:" + recipeId;

    private Dictionary<string, HotkeyBinding> BuildHotkeysWithRecipes()
    {
        var map = _settings.Hotkeys.ResolveAll();
        foreach (CaptureRecipe recipe in _settings.Recipes)
        {
            if (string.IsNullOrWhiteSpace(recipe.Hotkey)) continue;
            if (!HotkeyBinding.TryParse(recipe.Hotkey, out HotkeyBinding binding) || !binding.IsValid) continue;
            if (map.Values.Any(existing => existing.ConflictsWith(binding))) continue;
            map[RecipeHotkeyAction(recipe.Id)] = binding;
        }
        return map;
    }

    private string FormatHotkeyBindingLabel(string action)
    {
        if (action.StartsWith("recipe:", StringComparison.Ordinal))
        {
            string id = action["recipe:".Length..];
            CaptureRecipe? recipe = _settings.Recipes.FirstOrDefault(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            return recipe?.Name ?? action;
        }
        var all = BuildHotkeysWithRecipes();
        return all.TryGetValue(action, out var b) ? b.ToString() : action;
    }

    private void ReRegisterHotkeys() => ApplyHotkeys();

    /// <summary>Updates the status line and empty-state hint with the active hotkeys.</summary>
    private void UpdateHotkeyUi()
    {
        var (region, full, window) = _settings.Hotkeys.Resolve();
        StatusText.Text = Loc.Get("Status_ReadyLibrary");
        EmptySubtitle.Text = _settings.HotkeysEnabled
            ? Loc.Format("Empty_Subtitle", region.ToString())
            : Loc.Get("Empty_NoHotkeys");
        RegionHotkeyHint.Visibility = FullscreenHotkeyHint.Visibility = WindowHotkeyHint.Visibility =
            _settings.HotkeysEnabled ? Visibility.Visible : Visibility.Collapsed;
        RegionHotkeyHint.Text = region.ToString();
        FullscreenHotkeyHint.Text = full.ToString();
        WindowHotkeyHint.Text = window.ToString();
    }

    private void UnregisterHotkeys()
    {
        _hotkeyManager?.UnregisterAll();
        StopPrintScreenCapture();
        if (_hwnd == IntPtr.Zero) return;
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
    private bool IsPrintScreenCaptureActive => (_printScreenKeyHook is { IsActive: true }) || _printScreenHotkeyRegistered;

    private bool ApplyPrintScreenSetting(bool userInitiated)
    {
        if (!_settings.UsePrintScreenKey)
        {
            StopPrintScreenCapture();
            if (_settings.PrintScreenBackupPending && !_printScreen.Disable(_settings))
            {
                SaveSettings();
                ReportPrintScreenProblem(userInitiated, Loc.Get("Error_RestorePrintScreen"));
                return false;
            }

            SaveSettings();
            AppLog.Info("Print Screen takeover disabled");
            return true;
        }

        if (IsPrintScreenCaptureActive)
        {
            // Already active (idempotent save); still ensure Windows' Snipping Tool setting stays paused.
            if (!_printScreen.Enable(_settings))
            {
                SaveSettings();
                ReportPrintScreenProblem(userInitiated, Loc.Get("Error_ChangePrintScreen"));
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

        // Preferred path: low-level keyboard hook swallows plain PrtSc before Windows 11 shell /
        // Snipping Tool can open its overlay. Modifier chords pass through (e.g. Greenshot Ctrl+PrtSc).
        var hook = new PrintScreenKeyHook(Dispatcher, () =>
        {
            if (!_exiting) _ = RunPrintScreenActionAsync();
        });
        if (hook.Start())
        {
            _printScreenKeyHook = hook;
            AppLog.Info("Print Screen takeover active via keyboard hook");
        }
        else
        {
            hook.Dispose();
            AppLog.Warn("Keyboard hook unavailable; falling back to RegisterHotKey for Print Screen");
        }

        // Fallback or legacy registration (hook swallows the key so WM_HOTKEY won't double-fire).
        if (!_printScreenHotkeyRegistered && _hwnd != IntPtr.Zero)
            _printScreenHotkeyRegistered = RegisterHotKey(_hwnd, HotkeyPrintScreenId, ModNoRepeat, VkSnapshot);

        if (!IsPrintScreenCaptureActive)
        {
            // Neither hook nor RegisterHotKey worked: undo registry change and roll toggle back.
            StopPrintScreenCapture();
            _settings.UsePrintScreenKey = false;
            _printScreen.Disable(_settings);
            SaveSettings();
            ReportPrintScreenProblem(userInitiated, Loc.Get("Error_PrintScreenBusy"));
            return false;
        }

        SaveSettings();
        return true;
    }

    private void StopPrintScreenCapture()
    {
        _printScreenKeyHook?.Dispose();
        _printScreenKeyHook = null;
        if (_printScreenHotkeyRegistered && _hwnd != IntPtr.Zero)
            UnregisterHotKey(_hwnd, HotkeyPrintScreenId);
        _printScreenHotkeyRegistered = false;
    }

    private void EnsurePrintScreenStateApplied()
    {
        bool shouldBeActive = _settings.UsePrintScreenKey || _settings.PrintScreenBackupPending;
        if (shouldBeActive != IsPrintScreenCaptureActive)
            ApplyPrintScreenSetting(userInitiated: false);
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

    private Task RunHotkeyActionAsync(string action)
    {
        if (action.StartsWith("recipe:", StringComparison.Ordinal))
        {
            string recipeId = action["recipe:".Length..];
            CaptureRecipe? recipe = _settings.Recipes.FirstOrDefault(r => r.Id.Equals(recipeId, StringComparison.OrdinalIgnoreCase));
            return recipe is null ? Task.CompletedTask : RunRecipeAsync(recipe.Clone());
        }
        return action switch
        {
            "region" => StartRegionCaptureAsync(),
            "fullscreen" => StartFullscreenCaptureAsync(),
            "window_pick" => StartWindowPickAsync(),
            HotkeySettings.ActionLastRegion => StartLastRegionCaptureAsync(),
            HotkeySettings.ActionActiveWindow => StartActiveWindowCaptureAsync(),
            HotkeySettings.ActionClipboardImage => CaptureClipboardImageAsync(),
            _ => Task.CompletedTask
        };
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
        _hiddenSinceUtc = DateTime.MinValue;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Maximized;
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
            case "mcp_call":
                return HandleMcpCallAsync(request);
            default:
                return Task.FromResult(IpcResponse.Fail(request.Id, $"Unknown IPC command: {request.Cmd}"));
        }
    }

    // ----- M18 MCP bridge to the live instance -----

    private PrintSyncTools CreateMcpTools() => new(_ocr, new McpToolHost
    {
        SettingsProvider = () => _settings,
        WindowsProvider = () => WindowCapture.GetWindows(),
        ActiveWindowProvider = () => WindowCapture.GetActiveWindowInfo(),
        MonitorsProvider = () => Monitors.GetMonitors(),
        CaptureRegion = (rect, cursor) => ScreenCapture.CaptureRegion(rect.X, rect.Y, rect.Width, rect.Height, cursor),
        CaptureWindow = (window, settings) => WindowCapture.Capture(window, settings),
        ClipboardImageProvider = () => ClipboardHelper.TryGetImageAsync(),
        CaptureDirectoryProvider = () => Path.Combine(AppSettings.DataDirectory, PrintSyncTools.CaptureFolderName),
        LibrarySaver = (png, width, height, mode, title, processName) =>
        {
            CaptureRecord record = _history.Add(png, width, height, mode, title, processName);
            if (_settings.AutoOcrIndexing) _ocrIndexer.Enqueue(record.Id, record.FilePath);
            return record;
        },
        RecipeRunner = RunMcpRecipeAsync,
        SupportsInteractiveRecipes = true
    });

    private async Task<IpcResponse> HandleMcpCallAsync(IpcRequest request)
    {
        string tool = "";
        JsonElement arguments = default;
        string? clientName = null;
        if (request.Args is JsonElement argsEl && argsEl.ValueKind == JsonValueKind.Object)
        {
            if (argsEl.TryGetProperty("tool", out JsonElement toolEl) && toolEl.ValueKind == JsonValueKind.String)
                tool = toolEl.GetString() ?? "";
            if (argsEl.TryGetProperty("arguments", out JsonElement argEl))
                arguments = argEl.Clone();
            if (argsEl.TryGetProperty("clientName", out JsonElement clientEl) && clientEl.ValueKind == JsonValueKind.String)
                clientName = clientEl.GetString();
        }
        if (string.IsNullOrWhiteSpace(tool))
            return IpcResponse.Fail(request.Id, "Missing MCP tool name.");
        if (!_settings.McpEnabled)
            return IpcResponse.Fail(request.Id, Loc.Get("Mcp_DisabledMessage"));

        bool isCaptureTool = tool is "capture_screen" or "capture_last_region" or "capture_clipboard" or "capture_window";
        bool hideForCapture = IsVisible && tool is "capture_screen" or "capture_last_region";
        bool wasVisible = IsVisible;
        try
        {
            if (hideForCapture)
            {
                Hide();
                await Task.Delay(120);
            }
            JsonNode result = await _mcpTools.CallAsync(tool, arguments, clientName);
            if ((isCaptureTool || tool == "run_recipe") && _settings.NotifyOnMcpCapture)
            {
                string label = string.IsNullOrWhiteSpace(clientName) ? "MCP" : clientName!;
                ShowSilentToast(Loc.Format("Mcp_CaptureToast", label));
            }
            return IpcResponse.Success(request.Id, JsonSerializer.SerializeToElement(result));
        }
        catch (Exception ex)
        {
            AppLog.Warn($"MCP tool '{tool}' failed", ex);
            return IpcResponse.Fail(request.Id, ex.Message);
        }
        finally
        {
            if (hideForCapture && wasVisible && !IsVisible)
            {
                try { Show(); } catch { }
            }
        }
    }

    private async Task<RecipeRunResult> RunMcpRecipeAsync(CaptureRecipe recipe)
    {
        var deps = new RecipePipelineDependencies
        {
            Ocr = _ocr,
            Headless = false,
            SettingsProvider = () => _settings,
            DestinationDeps = BuildDestinationDeps(),
            CaptureAsync = CaptureForRecipeStepAsync,
            EmergencySave = SaveEmergencyRecipeCapture,
            ConfirmPrompt = step => ConfirmRecipeStep(recipe, step)
        };
        return await RecipePipelineRunner.RunAsync(recipe, deps);
    }

    private bool ConfirmRecipeStep(CaptureRecipe recipe, RecipeStep step)
    {
        bool Ask() => MessageBox.Show(
            step.PromptText.Length > 0 ? step.PromptText : recipe.Name,
            recipe.Name, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;
        return Dispatcher.CheckAccess() ? Ask() : Dispatcher.Invoke(Ask);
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
            ApplySettingsToRuntime();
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
        int delay = _settings.EffectiveDelayMilliseconds;
        DelayButtonText.Text = delay switch
        {
            0 => Loc.Get("Capture_NoDelay"),
            _ when delay % 1000 != 0 => $"{delay} ms",
            _ => Loc.Format("Delay_Seconds", delay / 1000)
        };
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
        if (!EnsureSettingsAllowed()) return;
        bool printScreenBefore = _settings.UsePrintScreenKey;
        var dialog = new SettingsWindow(_settings);
        dialog.ShowUploadsHistory = anchor => ShowUploadsMenu(anchor, dialog);
        dialog.RequestOcrBackfill = () =>
        {
            if (!_settings.AutoOcrIndexing) return 0;
            var pending = _history.GetUnindexedRecords(500).Select(r => (r.Id, r.FilePath)).ToList();
            if (pending.Count > 0) _ocrIndexer.EnqueueBackfill(pending);
            return pending.Count;
        };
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
        bool openRecipesManager = dialog.OpenRecipesManagerRequested;
        if (dialog.ProfileImported)
        {
            _settings = AppSettings.Load();
            ApplySettingsToRuntime();
            StatusText.Text = Loc.Get("Status_ProfileImported");
            return;
        }
        Loc.SetLanguagePreference(_settings.Language);

        if (confirmed)
        {
            dialog.ApplyTo(_settings);
            Loc.SetLanguagePreference(_settings.Language);

            bool printScreenChanged = printScreenBefore != _settings.UsePrintScreenKey
                                      || (_settings.UsePrintScreenKey && !IsPrintScreenCaptureActive);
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
            ApplySettingsToRuntime();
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
        if (openRecipesManager)
            OpenRecipesManager();
    }

    private void OpenRecipesManager()
    {
        var manager = new RecipesManagerWindow(_settings.Recipes);
        manager.TestRecipeAsync = TestRecipePipelineAsync;
        if (IsVisible) manager.Owner = this;
        else manager.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (manager.ShowDialog() != true) return;
        _settings.Recipes = CaptureRecipe.NormalizeList(manager.Recipes);
        SaveSettings();
        ReRegisterHotkeys();
        UpdateHotkeyUi();
        StatusText.Text = Loc.Format("Status_RecipesSaved", _settings.Recipes.Count);
    }

    private async Task<RecipeRunResult> TestRecipePipelineAsync(CaptureRecipe recipe)
    {
        var deps = new RecipePipelineDependencies
        {
            Ocr = _ocr,
            Headless = true,
            SettingsProvider = () => _settings,
            DestinationDeps = BuildDestinationDeps(),
            CaptureAsync = CaptureForRecipeStepAsync,
            EmergencySave = SaveEmergencyRecipeCapture
        };
        return await RecipePipelineRunner.RunAsync(recipe, deps);
    }

    private void SaveEmergencyRecipeCapture(byte[] png, string title)
    {
        try
        {
            using var bmp = new Bitmap(new MemoryStream(png));
            CaptureRecord record = _history.Add(png, bmp.Width, bmp.Height, "Recipe", title ?? "", "");
            if (_settings.AutoOcrIndexing) _ocrIndexer.Enqueue(record.Id, record.FilePath);
        }
        catch (Exception ex)
        {
            AppLog.Error("Emergency recipe Library save failed", ex);
        }
    }

    private Task<Bitmap?> CaptureForRecipeStepAsync(RecipeStep step, CancellationToken ct)
    {
        // The pipeline may resume on a thread-pool thread after OCR/async steps; overlays require the UI thread.
        if (!Dispatcher.CheckAccess())
            return Dispatcher.InvokeAsync(() => CaptureForRecipeStepAsyncCore(step, ct)).Task.Unwrap();
        return CaptureForRecipeStepAsyncCore(step, ct);
    }

    private async Task<Bitmap?> CaptureForRecipeStepAsyncCore(RecipeStep step, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string mode = step.Mode;
        if (mode == "clipboard")
        {
            byte[]? png = await ClipboardHelper.TryGetImageAsync();
            if (png is null || png.Length == 0) throw new InvalidOperationException(Loc.Get("Status_ClipboardNoImage"));
            return new Bitmap(new MemoryStream(png, writable: false));
        }

        bool wasVisible = IsVisible;
        try
        {
            if (mode == "last_region")
            {
                var virtualBounds = new Drawing.Rectangle(
                    WindowCapture.VirtualScreenX, WindowCapture.VirtualScreenY,
                    WindowCapture.VirtualScreenWidth, WindowCapture.VirtualScreenHeight);
                if (!PixelRegionHelper.TryParse(_settings.LastCapturedRegion, out Drawing.Rectangle region) ||
                    PixelRegionHelper.Intersect(region, virtualBounds) is not Drawing.Rectangle clipped)
                    throw new InvalidOperationException(Loc.Get("Status_NoLastRegion"));
                if (IsVisible) Hide();
                await Task.Delay(100, ct);
                return ScreenCapture.CaptureRegion(clipped.X, clipped.Y, clipped.Width, clipped.Height, _settings.CaptureMousepointer);
            }

            if (IsVisible) Hide();
            await Task.Delay(120, ct);
            if (mode == "fullscreen") return ScreenCapture.CaptureVirtualScreen();
            if (mode == "window")
            {
                var picker = new WindowPickOverlay(WindowCapture.GetWindows());
                bool? picked = picker.ShowDialog();
                WindowInfo? selected = picker.SelectedWindow;
                if (picked != true || selected is null) return null;
                return WindowCapture.Capture(selected, _settings);
            }

            using Bitmap screen = ScreenCapture.CaptureVirtualScreen();
            BitmapSource source = ScreenCapture.ToBitmapSource(screen);
            var overlay = new CaptureOverlay(source, _settings.SelectionImmediateOnMouseUp);
            bool? ok = overlay.ShowDialog();
            if (ok != true || overlay.SelectedPixelRect is not Int32Rect pxRect) return null;
            return ScreenCapture.Crop(screen, pxRect);
        }
        catch
        {
            if (wasVisible && !IsVisible) { try { Show(); } catch { } }
            throw;
        }
    }

    private async Task RunRecipePipelineAsync(CaptureRecipe recipe)
    {
        if (_busy) return;
        _busy = true;
        using IDisposable ocrPause = _ocrIndexer.PauseScope();
        bool wasVisible = IsVisible;
        StatusText.Text = Loc.Format("Status_RecipeRunning", recipe.Name);
        try
        {
            var deps = new RecipePipelineDependencies
            {
                Ocr = _ocr,
                Headless = false,
                SettingsProvider = () => _settings,
                DestinationDeps = BuildDestinationDeps(),
                CaptureAsync = CaptureForRecipeStepAsync,
                EmergencySave = SaveEmergencyRecipeCapture,
                ConfirmPrompt = step => ConfirmRecipeStep(recipe, step)
            };
            RecipeRunResult result = await RecipePipelineRunner.RunAsync(recipe, deps);
            if (result.ImagePng is { Length: > 0 } png)
            {
                using var bmp = new Bitmap(new MemoryStream(png));
                _currentRecordId = null;
                PresentPng(png, $"{bmp.Width} × {bmp.Height} px · PNG · {recipe.Name}", StatusText.Text);
            }
            if (result.Cancelled)
            {
                if (wasVisible) ShowMain();
                else StatusText.Text = Loc.Format("Status_RecipeCancelled", recipe.Name);
            }
            else if (result.Success)
            {
                string summary = result.SavedPath ?? result.Url
                    ?? (result.TextResult is { Length: > 0 } text ? ShortenToastText(text) : Loc.Format("Status_RecipeDone", recipe.Name));
                if (wasVisible) { ShowMain(); StatusText.Text = summary; }
                else ShowSilentToast(summary);
            }
            else
            {
                string message = Loc.Format("Status_RecipeFailed", recipe.Name, result.Error ?? "");
                if (wasVisible) { ShowMain(); StatusText.Text = message; }
                else ShowSilentToast(message);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Recipe pipeline failed", ex);
            if (wasVisible) ShowMain();
            StatusText.Text = ex.Message;
        }
        finally
        {
            _busy = false;
        }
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

    private void WindowStateButton_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void MainWindow_StateChanged(object? sender, EventArgs e) => UpdateWindowStateButton();

    private void UpdateWindowStateButton()
    {
        if (WindowStateButton is null) return;
        WindowStateButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        WindowStateButton.ToolTip = Loc.Get("Tooltip_MaximizeRestore");
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    private void QuickPreferences_Click(object sender, RoutedEventArgs e) => OpenQuickPreferences();

    private void OpenImage_Click(object sender, RoutedEventArgs e) => OpenImageFileFromDialog();

    private async void PasteImage_Click(object sender, RoutedEventArgs e) => await CaptureClipboardImageAsync();

    private async void RegionCapture_Click(object sender, RoutedEventArgs e) => await StartRegionCaptureAsync();

    /// <summary>Global hotkey to show next to a menu entry; empty when the action has none.</summary>
    private string MenuShortcut(string action)
    {
        try { return _settings.Hotkeys.ResolveAll().TryGetValue(action, out HotkeyBinding binding) ? binding.ToString() : ""; }
        catch { return ""; }
    }

    private static Forms.ToolStripMenuItem MenuEntry(string text, Action action, string shortcut = "", string? toolTip = null)
    {
        var item = new Forms.ToolStripMenuItem(text) { ShortcutKeyDisplayString = shortcut, ToolTipText = toolTip };
        item.Click += (_, _) => action();
        return item;
    }

    private void FullscreenCapture_Click(object sender, RoutedEventArgs e) =>
        DarkMenuRenderer.ShowBelow(BuildFullscreenMenu(), FullscreenButton);

    private Forms.ContextMenuStrip BuildFullscreenMenu()
    {
        // The default capture comes first; monitor and half-screen presets follow (M11).
        var menu = new Forms.ContextMenuStrip();
        Forms.ToolStripMenuItem defaultItem = MenuEntry(Loc.Get("Action_Fullscreen"),
            () => _ = StartFullscreenCaptureAsync(), MenuShortcut("fullscreen"));
        defaultItem.Font = new Drawing.Font(menu.Font, Drawing.FontStyle.Bold);
        menu.Items.Add(defaultItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        TrayIconService.AddFullScreenPresetItems(menu.Items, Loc, (preset, monitorIndex) => _ = StartScreenPresetCaptureAsync(preset, monitorIndex));
        return menu;
    }

    private void Delay_Click(object sender, RoutedEventArgs e) =>
        DarkMenuRenderer.ShowBelow(BuildDelayMenu(), DelayButton);

    private Forms.ContextMenuStrip BuildDelayMenu()
    {
        var menu = new Forms.ContextMenuStrip();
        DarkMenuRenderer.ReserveChecks(menu);
        bool wholeSeconds = _settings.DelayMilliseconds <= 0 || _settings.DelayMilliseconds % 1000 == 0;
        foreach (int seconds in AppSettings.TrayDelayChoices)
        {
            int value = seconds;
            Forms.ToolStripMenuItem item = MenuEntry(TrayIconService.DelayLabel(Loc, value), () => SetDelay(value));
            item.Checked = wholeSeconds && value == _settings.DelaySeconds;
            menu.Items.Add(item);
        }
        return menu;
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
        bool showThumbs = _settings.ShowWindowThumbnails;
        if (showThumbs && windows.Count > 0) DarkMenuRenderer.ReserveImages(menu);

        Forms.ToolStripMenuItem pick = MenuEntry(Loc.Get("Menu_PickWindow"), () => _ = StartWindowPickAsync(), MenuShortcut("window_pick"));
        pick.Font = new Drawing.Font(menu.Font, Drawing.FontStyle.Bold);
        menu.Items.Add(pick);
        menu.Items.Add(MenuEntry(Loc.Get("Menu_ActiveWindow"), () => _ = StartActiveWindowCaptureAsync(),
            MenuShortcut(HotkeySettings.ActionActiveWindow)));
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
                    ImageScaling = Forms.ToolStripItemImageScaling.None,
                    ToolTipText = window.Title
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
            try { thumbCts.Dispose(); } catch { }
        };

        if (showThumbs && windows.Count > 0)
        {
            _ = WindowThumbnailProvider.PopulateThumbnailsAsync(menu, itemList, windows, thumbCts.Token, uiContext);
        }

        DarkMenuRenderer.ShowBelow(menu, WindowButton);
    }

    private static string Shorten(string text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return Loc.Get("Window_Untitled");
        text = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return text.Length <= max ? text : text[..(max - 1)] + "…";
    }

    // ----- Capture flows -----

    private async Task RunDelayAsync()
    {
        int ms = _settings.EffectiveDelayMilliseconds;
        if (ms > 0)
        {
            if (ms >= 1000 && ms % 1000 == 0)
                await CountdownWindow.RunAsync(ms / 1000);
            else
                await Task.Delay(ms);
        }
        await RunWaitForStabilizationAsync();
    }

    private async Task RunWaitForStabilizationAsync()
    {
        if (!_settings.CaptureWaitEnabled) return;
        try
        {
            var rect = new Drawing.Rectangle(
                WindowCapture.VirtualScreenX, WindowCapture.VirtualScreenY,
                WindowCapture.VirtualScreenWidth, WindowCapture.VirtualScreenHeight);
            ScreenStabilizer stabilizer = ScreenStabilizer.ForScreenRectangle(rect);
            await stabilizer.WaitUntilStableAsync(_settings.CaptureWaitTimeoutMs, _settings.CaptureWaitStableMs);
        }
        catch (Exception ex)
        {
            AppLog.Warn("CaptureWait failed: " + ex.Message);
        }
    }

    private async Task StartRegionCaptureAsync(PostCaptureRequest? postOverride = null)
    {
        if (_busy) return;
        _busy = true;
        using IDisposable ocrPause = _ocrIndexer.PauseScope();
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
                await SetCaptureAsync(cropped, Loc.Get("Mode_Region"), fgTitle, fgApp, postOverride, copyOnly: overlay.CopyOnlyRequested);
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
                await SetCaptureAsync(cropped, Loc.Get("Mode_FixedSize"), fgTitle, fgApp, postOverride, copyOnly: overlay.CopyOnlyRequested);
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
            var overlay = new WindowPickOverlay(windows, _settings);
            bool? ok = overlay.ShowDialog();
            WindowInfo? selected = overlay.SelectedWindow;
            Drawing.Rectangle? snappedRect = overlay.SelectedRect;
            if (ok != true || (selected is null && snappedRect is null))
            {
                if (wasVisible) ShowMain();
                return;
            }

            await RunDelayAsync();
            if (IsVisible) Hide();
            if (snappedRect is Drawing.Rectangle snap)
            {
                using Bitmap bmp = ScreenCapture.CaptureRegion(snap.X, snap.Y, snap.Width, snap.Height, _settings.CaptureMousepointer);
                await SetCaptureAsync(bmp, Loc.Get("Mode_Window"), selected?.Title ?? "", selected?.ProcessName ?? "", postOverride);
            }
            else
            {
                using Bitmap bmp = WindowCapture.Capture(selected!, _settings);
                await SetCaptureAsync(bmp, Loc.Get("Mode_Window"), selected!.Title, selected.ProcessName, postOverride);
            }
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
        using IDisposable ocrPause = _ocrIndexer.PauseScope();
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
            catch (Exception ex)
            {
                AppLog.Warn("Could not compare the monitor layout signature", ex);
            }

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

    private async void TextMode_Click(object sender, RoutedEventArgs e) => await StartTextModeCaptureAsync();

    private async Task StartTextModeCaptureAsync()
    {
        if (_busy) return;
        _busy = true;
        using IDisposable ocrPause = _ocrIndexer.PauseScope();
        bool wasVisible = IsVisible;
        Window? indicator = null;
        try
        {
            if (IsVisible) Hide();
            await RunDelayAsync();
            using Bitmap screen = ScreenCapture.CaptureVirtualScreen();
            byte[] png = ScreenCapture.ToPng(screen);
            BitmapSource source = ScreenCapture.ToBitmapSource(screen);
            indicator = ShowTextModeIndicator();
            OcrResult ocr;
            try { ocr = await _ocr.RecognizeAsync(png); }
            finally { CloseTextModeIndicator(indicator); indicator = null; }

            List<OcrBlock> blocks = (ocr.Blocks ?? []).Where(b => !string.IsNullOrWhiteSpace(b.Text) && b.Width > 0 && b.Height > 0).ToList();
            if (blocks.Count == 0)
            {
                if (wasVisible) ShowMain();
                else ShowSilentToast(Loc.Get("TextMode_NoText"));
                return;
            }

            var overlay = new TextSelectOverlayWindow(source, blocks);
            bool? ok = overlay.ShowDialog();
            if (ok == true && !string.IsNullOrWhiteSpace(overlay.UrlToOpen))
            {
                string url = overlay.UrlToOpen!;
                if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
                    string openedMsg = Loc.Format("TextMode_UrlOpened", ShortenToastText(url));
                    if (wasVisible) { ShowMain(); StatusText.Text = openedMsg; }
                    else ShowSilentToast(openedMsg);
                }
                else if (wasVisible) ShowMain();
                return;
            }

            if (ok == true && !string.IsNullOrWhiteSpace(overlay.SelectedText))
            {
                string text = overlay.SelectedText!;
                await ClipboardHelper.CopyTextAsync(text);
                string copiedMsg = Loc.Format("TextMode_CopiedToast", ShortenToastText(text));
                if (wasVisible)
                {
                    ShowMain();
                    StatusText.Text = copiedMsg;
                }
                else if (_settings.TextModePostAction == AppSettings.TextModeCopyAndShow)
                {
                    StatusText.Text = copiedMsg;
                    ShowMain();
                }
                else ShowSilentToast(copiedMsg);
                return;
            }

            if (wasVisible) ShowMain();
        }
        catch (Exception ex)
        {
            AppLog.Error("Screen text mode failed", ex);
            CloseTextModeIndicator(indicator);
            if (wasVisible) ShowMain();
            else ShowSilentToast(Loc.Format("Error_CaptureFailed", ex.Message));
        }
        finally
        {
            _busy = false;
        }
    }

    private static string ShortenToastText(string text)
    {
        string flat = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        while (flat.Contains("  ", StringComparison.Ordinal)) flat = flat.Replace("  ", " ");
        return flat.Length <= 60 ? flat : flat[..60] + "…";
    }

    private static Window? ShowTextModeIndicator()
    {
        try
        {
            var text = new System.Windows.Controls.TextBlock
            {
                Text = Loc.Get("TextMode_Recognizing"),
                Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF2, 0xF1, 0xEC)),
                FontSize = 14,
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI Semibold")
            };
            var border = new System.Windows.Controls.Border
            {
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0xE6, 0x0B, 0x0D, 0x12)),
                BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x66, 0xE8, 0xD8, 0xA6)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(20, 12, 20, 12),
                Child = text
            };
            var window = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = System.Windows.Media.Brushes.Transparent,
                Topmost = true,
                ShowInTaskbar = false,
                ShowActivated = false,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Content = border
            };
            window.Show();
            return window;
        }
        catch { return null; }
    }

    private static void CloseTextModeIndicator(Window? window)
    {
        try { window?.Close(); }
        catch (Exception ex) { AppLog.Warn("Could not close the text-mode indicator window", ex); }
    }

    private async Task CaptureClipboardImageAsync(PostCaptureRequest? postOverride = null)
    {
        if (_busy) return;
        _busy = true;
        using IDisposable ocrPause = _ocrIndexer.PauseScope();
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
        PostCaptureRequest? postOverride = null, bool forceShowMain = false, bool saveCaptureToFolder = true, bool copyOnly = false)
    {
        byte[] png = ScreenCapture.ToPng(bmp);
        string info = $"{bmp.Width} × {bmp.Height} px · PNG · {mode}";
        string status = Loc.Format("Status_CapturedOnly", mode);
        string? automaticSaveError = null;
        string? librarySaveError = null;
        _currentRecordId = null;
        HideQrBanner();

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

        // Ctrl+C from the selection overlay: put the image on the clipboard immediately,
        // before any Library/folder disk writes, then close without opening the app.
        bool? immediateCopyResult = null;
        if (copyOnly)
        {
            immediateCopyResult = await ClipboardHelper.CopyImageAsync(png, _settings.ClipboardFormats);
            status = immediateCopyResult == true ? Loc.Get("Status_ImageCopied") : Loc.Get("Status_ClipboardCopyFailed");
        }

        if (_settings.SaveToLibrary)
        {
            CaptureRecord? record = null;
            try
            {
                record = _history.Add(png, bmp.Width, bmp.Height, mode ?? "", title ?? "", appName ?? "");
                status = Loc.Format("Status_CapturedSaved", mode ?? "");
            }
            catch (Exception ex)
            {
                AppLog.Error("Failed to save the capture to Library", ex);
                librarySaveError = Loc.Format("Status_CapturedLibraryFailed", mode ?? "", ex.Message);
                status = librarySaveError;
            }
            if (record is not null)
            {
                ctx.SourceRecordId = record.Id;
                ctx.LibraryFilePath = record.FilePath;
                _currentRecordId = record.Id;
                try { AddToRecent(record); }
                catch (Exception ex) { AppLog.Warn("Failed to show the newly saved capture in Recent", ex); }
                try { if (_settings.AutoOcrIndexing) _ocrIndexer.Enqueue(record.Id, record.FilePath); }
                catch (Exception ex) { AppLog.Warn("Failed to queue background OCR for the new capture", ex); }
            }
        }

        if (saveCaptureToFolder)
        {
            try
            {
                string? savedPath = await AutomaticCaptureSaveService.SaveAsync(ctx);
                if (savedPath is not null)
                {
                    SaveSettings();
                    if (librarySaveError is null)
                        status = Loc.Format("Status_CapturedToFolder", mode ?? "", savedPath);
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("Failed to automatically save the capture to the output folder", ex);
                automaticSaveError = Loc.Format("Status_AutoSaveFailed", ex.Message);
                status = automaticSaveError;
            }
        }

        PresentPng(png, info, status);

        // M20.1 opt-in QR/barcode scan: never opens links automatically, stores text for Library search.
        if (_settings.ScanQrOnCapture)
        {
            try
            {
                IReadOnlyList<DecodedCode> codes = await Task.Run(
                    () => BarcodeService.Decode(bmp, _settings.ScanQrFormats));
                if (codes.Count > 0)
                {
                    string joined = string.Join(Environment.NewLine, codes.Select(c => c.Text));
                    ShowQrBanner(codes[0].Text);
                    if (_currentRecordId is { } qrId) _history.SetQrText(qrId, joined);
                }
            }
            catch (Exception ex) { AppLog.Warn("QR/barcode scan on capture failed", ex); }
        }

        await RunPostCaptureAsync(ctx, copyOnly ? new PostCaptureRequest(AppSettings.PostModeAuto, ["copy_image"]) : postOverride,
            forceShowMain && !copyOnly, immediateCopyResult);
        if (automaticSaveError is not null || librarySaveError is not null)
        {
            StatusText.Text = string.Join(" · ", new[] { automaticSaveError, librarySaveError }.OfType<string>());
            if (!copyOnly) ShowMain();
        }
    }

    private DestinationDependencies BuildDestinationDeps() => new()
    {
        SettingsProvider = () => _settings,
        History = _history,
        Ocr = _ocr,
        Upload = _upload,
        OpenEditorAsync = OpenEditorForPipelineAsync
    };

    private async Task RunPostCaptureAsync(ExportContext ctx, PostCaptureRequest? postOverride, bool forceShowMain, bool? preCopiedResult = null)
    {
        if (preCopiedResult is bool alreadyCopied)
        {
            string message = alreadyCopied ? Loc.Get("Status_ImageCopied") : Loc.Get("Status_ClipboardCopyFailed");
            var copySummary = new DestinationDispatchSummary { Context = ctx, LastMessage = message };
            copySummary.Results.Add(alreadyCopied
                ? DestinationResult.Ok("copy_image", message)
                : DestinationResult.Fail("copy_image", message));
            ApplyPostPipelineOutcome(copySummary, forceShowMain: false);
            return;
        }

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
            var available = dispatcher.GetAvailableInOrder(ctx.Settings, ctx, DestinationCatalog.BuildPickerOrder(ctx.Settings));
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

            string? toastFile = summary.LastOutputPath ?? ctx.OutputPath ?? ctx.LibraryFilePath;
            byte[] pngSnapshot = ctx.PngBytes;
            string? url = summary.LastUrl;
            ToastManager.Show(
                _settings,
                message,
                ScreenCapture.FromPng(pngSnapshot),
                toastFile,
                url,
                () => _ = OpenBytesInEditorWindowAsync(pngSnapshot, ctx.Title, ctx.SourceRecordId),
                msg => StatusText.Text = msg);
        }
    }

    private void ShowSilentToast(string message)
    {
        if (!_settings.ShowToastNotifications || _exiting) return;
        try { ToastManager.Show(_settings, message, null, null, null, null, m => StatusText.Text = m); }
        catch (Exception ex) { AppLog.Warn("Could not show toast notification", ex); }
    }

    private sealed class ProtectedSidecarStore(string reason) : IEditorProjectSidecarStore
    {
        public void SaveSidecar(string recordFilePath, byte[] png, IReadOnlyList<Annotation> annotations) => throw new IOException(reason);
        public void SaveSidecar(string recordFilePath, byte[] png, EditorDocument document) => throw new IOException(reason);
    }

    private EditorSessionController CreateEditorSession(CaptureRecord? record, string mode, string title, bool blockSidecarSave = false) =>
        new(
            new HistoryEditorCaptureStore(_history),
            record,
            mode,
            title,
            clearOcrTextProvider: () => true,
            sidecarStore: !_settings.SaveEditableProjectsInLibrary ? null
                : blockSidecarSave ? new ProtectedSidecarStore(Loc.Get("Editor_SidecarProtected"))
                : new EditorProjectSidecarStore());

    private EditorDocument? TryLoadLibraryProject(string recordFilePath, byte[] png, CaptureRecord? record, out string? warning, out bool blockSidecarSave)
    {
        warning = null;
        blockSidecarSave = false;
        if (!_settings.SaveEditableProjectsInLibrary) return null;
        string sidecarPath = ProjectFileService.GetSidecarPath(recordFilePath);
        if (!File.Exists(sidecarPath)) return null;
        try
        {
            EditorDocument? document = ProjectFileService.LoadMatchingSidecar(sidecarPath, png, record?.EditableProjectState ?? -1);
            if (document is not null) return document;
            AppLog.Warn($"Editable sidecar is not current for the Library image: '{sidecarPath}'");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not load editable sidecar '{sidecarPath}': {ex.Message}");
        }

        try
        {
            string recoveryPath = ProjectFileService.PreserveUnmatchedSidecar(sidecarPath);
            warning = Loc.Format("Editor_SidecarRecovered", recoveryPath);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not preserve editable sidecar '{sidecarPath}'", ex);
            blockSidecarSave = File.Exists(sidecarPath);
            warning = Loc.Format("Editor_SidecarRecoveryFailed", sidecarPath);
        }
        return null;
    }

    private async Task<(CaptureRecord? Record, bool Detached)> ResolveEditorRecordAsync(CaptureRecord? record, byte[] png)
    {
        if (record is null) return (null, false);
        try
        {
            if (File.Exists(record.FilePath)
                && (await File.ReadAllBytesAsync(record.FilePath)).AsSpan().SequenceEqual(png))
                return (record, false);
        }
        catch (Exception ex) { AppLog.Warn("Could not compare the preview with its Library image", ex); }
        // Keep the displayed image as a separate copy rather than overwriting a newer or unavailable record.
        return (null, true);
    }

    private async Task<byte[]?> OpenEditorForPipelineAsync(ExportContext ctx)
    {
        CaptureRecord? record = ctx.SourceRecordId is { } srcId ? _history.GetById(srcId) : null;
        var resolvedRecord = await ResolveEditorRecordAsync(record, ctx.PngBytes);
        record = resolvedRecord.Record;
        bool detached = resolvedRecord.Detached;
        if (detached)
        {
            ctx.SourceRecordId = null;
            ctx.LibraryFilePath = null;
        }
        string mode = string.IsNullOrWhiteSpace(record?.Mode) ? Loc.Get("Mode_Edited") : record!.Mode;
        string? warning = detached ? Loc.Get("Editor_PreviewDetached") : null;
        bool blockSidecarSave = false;
        EditorDocument? document = record is not null
            ? TryLoadLibraryProject(record.FilePath, ctx.PngBytes, record, out warning, out blockSidecarSave)
            : null;
        EditorSessionController? session = (record is not null || _settings.SaveToLibrary)
            ? CreateEditorSession(record, mode, ctx.Title ?? "", blockSidecarSave)
            : null;

        byte[]? edited = await RunEditorModalAsync(ctx.PngBytes, ctx.Title ?? "", session, document, warning);
        if (edited is not null && session?.CurrentRecord is { } saved)
        {
            ctx.SourceRecordId = saved.Id;
            ctx.LibraryFilePath = saved.FilePath;
        }
        return edited;
    }

    private async Task OpenBytesInEditorWindowAsync(byte[] png, string title, long? sourceRecordId = null)
    {
        try
        {
            CaptureRecord? record = sourceRecordId is long id ? _history.GetById(id) : null;
            if (record is not null && File.Exists(record.FilePath))
            {
                png = await File.ReadAllBytesAsync(record.FilePath);
                title = record.Title;
            }
            else record = null;
            using var ms = new MemoryStream(png, writable: false);
            using var bmp = new Bitmap(ms);
            await OpenEditorForPipelineAsync(new ExportContext
            {
                Settings = _settings,
                PngBytes = png,
                Width = bmp.Width,
                Height = bmp.Height,
                Title = title,
                SourceRecordId = record?.Id,
                LibraryFilePath = record?.FilePath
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
    private async Task<byte[]?> RunEditorModalAsync(byte[] png, string title, EditorSessionController? session, EditorDocument? document = null, string? openWarning = null)
    {
        Task<byte[]?>? lastSavedRead = null;
        CaptureRecord? lastSavedRecord = null;
        var editor = document is null
            ? new EditorWindow(png, _settings, session, BuildDestinationDeps(), title, "PrintSync")
            : new EditorWindow(document, _settings, session, BuildDestinationDeps(), title, "PrintSync");
        editor.SavedToLibrary += record =>
        {
            lastSavedRecord = record;
            lastSavedRead = ReadSavedPreviewAsync(record);
            RefreshRecentAfterLibrarySave(record);
            _currentRecordId = record.Id;
            try { if (_settings.AutoOcrIndexing) _ocrIndexer.Enqueue(record.Id, record.FilePath); }
            catch (Exception ex) { AppLog.Warn("Failed to queue background OCR after editor save", ex); }
        };
        if (!string.IsNullOrWhiteSpace(openWarning)) editor.ShowInitialWarning(openWarning);
        if (IsVisible) editor.Owner = this;
        else editor.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        bool? ok = editor.ShowDialog();
        byte[]? lastSavedBytes = lastSavedRead is null ? null : await lastSavedRead;
        if (ok != true || editor.EditedPng is not byte[] edited)
        {
            if (lastSavedRecord is not null)
            {
                if (lastSavedBytes is not null)
                {
                    _currentRecordId = lastSavedRecord.Id;
                    PresentPng(lastSavedBytes, BuildInfoLine(lastSavedBytes), Loc.Get("Status_EditedSaved"));
                }
                else
                {
                    // The previous preview no longer represents this Library record; avoid editing it in place.
                    _currentRecordId = null;
                    StatusText.Text = Loc.Get("Status_SavedPreviewRefreshFailed");
                }
            }
            return null;
        }

        string status = Loc.Get(session is null ? "Status_EditedOnly" : "Status_EditedSaved");
        PresentPng(edited, BuildInfoLine(edited), status);
        return edited;
    }

    private static async Task<byte[]?> ReadSavedPreviewAsync(CaptureRecord record)
    {
        try { return await File.ReadAllBytesAsync(record.FilePath); }
        catch (Exception ex)
        {
            AppLog.Warn("Could not refresh the preview after the Library save", ex);
            return null;
        }
    }

    private static string BuildInfoLine(byte[] png)
    {
        int width, height;
        using (var ms = new MemoryStream(png, writable: false))
        using (var bmp = new Bitmap(ms)) { width = bmp.Width; height = bmp.Height; }
        return $"{width} × {height} px · PNG · {Loc.Get("Mode_Edited")}";
    }

    private void OnBackgroundOcrIndexed(long id, string text)
    {
        try
        {
            RecentItem? item = _allRecent.FirstOrDefault(r => r.Id == id);
            if (item is not null) item.OcrText = text;
            if (SearchBox.Text.Length > 0) ApplyRecentFilter();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Failed to refresh Library after background OCR: " + ex.Message);
        }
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
        UpdatePrintButton();
        UpdateUploadButton();
    }

    private void UpdateUploadButton()
    {
        bool configured = UploadService.IsConfigured(_settings);
        UploadButton.Visibility = configured ? Visibility.Visible : Visibility.Collapsed;
        UploadButton.IsEnabled = _lastPng is not null && !_uploadBusy && configured;
    }

    private void UpdatePrintButton()
    {
        try { PrintButton.IsEnabled = _lastPng is not null && System.Drawing.Printing.PrinterSettings.InstalledPrinters.Count > 0; }
        catch { PrintButton.IsEnabled = false; }
    }

    private void ClearPreview()
    {
        _lastPng = null;
        HideQrBanner();
        PreviewImage.Source = null;
        EmptyState.Visibility = Visibility.Visible;
        CaptureInfo.Text = "";
        CopyButton.IsEnabled = false;
        SaveButton.IsEnabled = false;
        EditButton.IsEnabled = false;
        CopyTextButton.IsEnabled = false;
        UpdatePrintButton();
        UpdateUploadButton();
    }

    private void ShowQrBanner(string text)
    {
        _currentQrText = text;
        QrTextPreview.Text = text.Length > 160 ? text[..160] + "…" : text;
        QrOpenButton.Visibility = BarcodeService.TryGetSafeHttpUrl(text, out _) ? Visibility.Visible : Visibility.Collapsed;
        QrBanner.Visibility = Visibility.Visible;
    }

    private void HideQrBanner()
    {
        _currentQrText = "";
        QrBanner.Visibility = Visibility.Collapsed;
        QrOpenButton.Visibility = Visibility.Collapsed;
    }

    private void QrOpen_Click(object sender, RoutedEventArgs e)
    {
        if (!BarcodeService.TryGetSafeHttpUrl(_currentQrText, out string url)) return;
        if (MessageBox.Show(this, Loc.Format("Qr_OpenConfirm", url), Loc.Get("Qr_Title"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, Loc.Format("Qr_OpenFailed", ex.Message), Loc.Get("Qr_Title"),
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void QrCopy_Click(object sender, RoutedEventArgs e)
    {
        if (_currentQrText.Length == 0) return;
        try
        {
            Clipboard.SetText(_currentQrText);
            StatusText.Text = Loc.Get("Qr_Copied");
        }
        catch (Exception ex) { AppLog.Warn("Could not copy QR text to clipboard", ex); }
    }

    private void QrDismiss_Click(object sender, RoutedEventArgs e) => HideQrBanner();

    private void Edit_Click(object sender, RoutedEventArgs e) => _ = OpenEditorAsync();

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && SearchBox.IsKeyboardFocusWithin && SearchBox.Text.Length > 0)
        {
            SearchBox.Clear();
            e.Handled = true;
        }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.P)
        {
            Print_Click(sender, e);
            e.Handled = true;
        }
    }

    private async void Print_Click(object sender, RoutedEventArgs e)
    {
        if (_lastPng is not { Length: > 0 } png) return;
        try
        {
            int width, height;
            using (var stream = new MemoryStream(png, writable: false))
            using (var bitmap = new Bitmap(stream)) { width = bitmap.Width; height = bitmap.Height; }
            CaptureRecord? record = _currentRecordId is { } id ? _history.GetById(id) : null;
            var context = new ExportContext
            {
                Settings = _settings,
                PngBytes = png,
                Width = width,
                Height = height,
                Title = record?.Title ?? "",
                AppName = "PrintSync",
                Mode = record?.Mode ?? "Preview",
                SourceRecordId = record?.Id,
                LibraryFilePath = record?.FilePath
            };
            var dispatcher = new DestinationDispatcher(CoreDestinationFactory.CreateHandlers(BuildDestinationDeps()));
            DestinationDispatchSummary summary = await dispatcher.RunAsync(_settings, context, ["print"]);
            if (summary.Errors.Count > 0) StatusText.Text = string.Join(" · ", summary.Errors);
            else if (!string.IsNullOrWhiteSpace(summary.LastMessage)) StatusText.Text = summary.LastMessage;
        }
        catch (Exception ex)
        {
            AppLog.Error("Print destination failed", ex);
            StatusText.Text = ex.Message;
        }
    }

    private async Task OpenEditorAsync()
    {
        byte[]? png = _lastPng;
        if (png is null) return;
        try
        {
            CaptureRecord? record = _currentRecordId is { } id ? _history.GetById(id) : null;
            var resolvedRecord = await ResolveEditorRecordAsync(record, png);
            record = resolvedRecord.Record;
            bool detached = resolvedRecord.Detached;
            if (detached) _currentRecordId = null;
            string mode = string.IsNullOrWhiteSpace(record?.Mode) ? Loc.Get("Mode_Edited") : record!.Mode;
            string? warning = detached ? Loc.Get("Editor_PreviewDetached") : null;
            bool blockSidecarSave = false;
            EditorDocument? document = record is not null
                ? TryLoadLibraryProject(record.FilePath, png, record, out warning, out blockSidecarSave)
                : null;
            EditorSessionController? session = (record is not null || _settings.SaveToLibrary)
                ? CreateEditorSession(record, mode, record?.Title ?? "", blockSidecarSave)
                : null;
            _ = RunEditorModalAsync(png, record?.Title ?? "", session, document, warning);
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
        CaptureRecord? record = null;
        try
        {
            record = _history.GetRecent(1).FirstOrDefault();
            if (record is not null && File.Exists(record.FilePath)) png = await File.ReadAllBytesAsync(record.FilePath);
            else if (png is null && !string.IsNullOrWhiteSpace(_settings.LastExportedFilePath) && File.Exists(_settings.LastExportedFilePath))
            {
                record = null;
                using Bitmap exported = ScreenCapture.LoadBitmapAnyFormat(_settings.LastExportedFilePath);
                png = ScreenCapture.ToPng(exported);
            }
            else record = null;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Failed to load last capture for editing: " + ex.Message);
        }

        if (png is not null)
            await OpenBytesInEditorWindowAsync(png, record?.Title ?? "", record?.Id);
        else
            ShowSilentToast(Loc.Get("Status_NoLastCaptureToOpen"));
    }

    internal void ShowUploadsMenu(FrameworkElement anchor, Window owner) =>
        DarkMenuRenderer.ShowBelow(BuildUploadsMenu(owner), anchor);

    private Forms.ContextMenuStrip BuildUploadsMenu(Window owner)
    {
        var menu = new Forms.ContextMenuStrip();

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
                string direct = u.DirectUrl;
                string deleteToken = u.DeleteToken;
                var item = new Forms.ToolStripMenuItem(Shorten(url.Length > 0 ? url : u.Provider, 48))
                {
                    ToolTipText = $"{u.Timestamp.ToLocalTime():yyyy-MM-dd HH:mm} · {u.Provider} · {url}"
                };
                var copyLink = new Forms.ToolStripMenuItem(Loc.Get("Uploads_CopyLink"));
                copyLink.Enabled = url.Length > 0;
                copyLink.Click += async (_, _) =>
                {
                    bool ok = await ClipboardHelper.CopyTextAsync(url);
                    StatusText.Text = ok ? Loc.Get("Status_LinkCopiedShort") : Loc.Get("Status_ClipboardCopyFailed");
                };
                item.DropDownItems.Add(copyLink);

                if (!string.IsNullOrWhiteSpace(direct) && !string.Equals(direct, url, StringComparison.OrdinalIgnoreCase))
                {
                    var copyDirect = new Forms.ToolStripMenuItem(Loc.Get("Uploads_CopyDirect"));
                    copyDirect.Click += async (_, _) =>
                    {
                        bool ok = await ClipboardHelper.CopyTextAsync(direct);
                        StatusText.Text = ok ? Loc.Get("Status_LinkCopiedShort") : Loc.Get("Status_ClipboardCopyFailed");
                    };
                    item.DropDownItems.Add(copyDirect);
                }

                var open = new Forms.ToolStripMenuItem(Loc.Get("Uploads_OpenBrowser"));
                open.Enabled = Services.Scan.BarcodeService.TryGetSafeHttpUrl(url, out _);
                open.Click += (_, _) =>
                {
                    if (Services.Scan.BarcodeService.TryGetSafeHttpUrl(url, out string safe))
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(safe) { UseShellExecute = true });
                };
                item.DropDownItems.Add(open);

                if (u.Provider == "Imgur" && !string.IsNullOrWhiteSpace(deleteToken))
                {
                    item.DropDownItems.Add(new Forms.ToolStripSeparator());
                    var delete = new Forms.ToolStripMenuItem(Loc.Get("Uploads_DeleteImgur"));
                    delete.Click += async (_, _) =>
                    {
                        if (MessageBox.Show(owner, Loc.Format("Uploads_DeleteImgurConfirm", url),
                                Loc.Get("Uploads_Title"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                        try
                        {
                            var client = new Services.Integrations.ImgurClient();
                            await client.DeleteAsync(deleteToken, Services.Integrations.ImgurClient.ConfigFrom(_settings));
                            _history.DeleteUpload(u.Id);
                            StatusText.Text = Loc.Get("Uploads_Deleted");
                        }
                        catch (Exception ex)
                        {
                            MessageBox.Show(owner, Loc.Format("Uploads_DeleteFailed", ex.Message), "PrintSync",
                                MessageBoxButton.OK, MessageBoxImage.Warning);
                        }
                    };
                    item.DropDownItems.Add(delete);
                }

                var removeLocal = new Forms.ToolStripMenuItem(Loc.Get("Uploads_RemoveLocal"));
                removeLocal.Click += (_, _) => { _history.DeleteUpload(u.Id); StatusText.Text = Loc.Get("Uploads_RemovedLocal"); };
                item.DropDownItems.Add(removeLocal);
                menu.Items.Add(item);
            }
            menu.Items.Add(new Forms.ToolStripSeparator());
            var clear = new Forms.ToolStripMenuItem(Loc.Get("Uploads_ClearLocal"));
            clear.Click += (_, _) =>
            {
                if (MessageBox.Show(owner, Loc.Get("Uploads_ClearLocalConfirm"), Loc.Get("Uploads_Title"),
                        MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                _history.ClearUploads();
                StatusText.Text = Loc.Get("Uploads_RemovedLocal");
            };
            menu.Items.Add(clear);
        }

        return menu;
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
                InitialDirectory = Directory.Exists(_settings.EffectiveOutputDirectory) ? _settings.EffectiveOutputDirectory : null,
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

    private void More_Click(object sender, RoutedEventArgs e) =>
        DarkMenuRenderer.ShowBelow(BuildMoreMenu(), MoreButton);

    private Forms.ContextMenuStrip BuildMoreMenu()
    {
        var menu = new Forms.ContextMenuStrip();

        var advanced = new Forms.ToolStripMenuItem(Loc.Get("Menu_AdvancedCapture"));
        advanced.DropDownItems.Add(MenuEntry(Loc.Get("Tray_LastRegion"), () => _ = StartLastRegionCaptureAsync(),
            MenuShortcut(HotkeySettings.ActionLastRegion)));
        advanced.DropDownItems.Add(MenuEntry(Loc.Get("Action_Scrolling"), () => _ = StartScrollingCaptureAsync(),
            toolTip: Loc.Get("Tooltip_Scrolling")));
        advanced.DropDownItems.Add(new Forms.ToolStripSeparator());
        advanced.DropDownItems.Add(MenuEntry(Loc.Get("Action_RecordGif"), () => _ = StartRecordGifAsync(),
            toolTip: Loc.Get("Tooltip_RecordGif")));
        advanced.DropDownItems.Add(MenuEntry(Loc.Get("Action_RecordVideo"), () => _ = StartRecordVideoAsync(),
            toolTip: Loc.Get("Tooltip_RecordVideo")));
        menu.Items.Add(advanced);

        var create = new Forms.ToolStripMenuItem(Loc.Get("Menu_Create"));
        create.DropDownItems.Add(MenuEntry(Loc.Get("Tray_OpenImageFile"), OpenImageFileFromDialog));
        create.DropDownItems.Add(MenuEntry(Loc.Get("Tray_ClipboardImage"), () => _ = CaptureClipboardImageAsync(),
            MenuShortcut(HotkeySettings.ActionClipboardImage)));
        create.DropDownItems.Add(MenuEntry(Loc.Get("Action_Collage"), () => _ = OpenCollageAsync(),
            toolTip: Loc.Get("Tooltip_Collage")));
        menu.Items.Add(create);

        var recipes = new Forms.ToolStripMenuItem(Loc.Get("Action_Recipes"));
        if (_settings.Recipes.Count == 0)
            recipes.DropDownItems.Add(new Forms.ToolStripMenuItem(Loc.Get("Menu_NoRecipes")) { Enabled = false });
        foreach (CaptureRecipe recipe in _settings.Recipes)
        {
            CaptureRecipe captured = recipe;
            recipes.DropDownItems.Add(MenuEntry(Shorten(captured.Name, 48), () => _ = RunRecipeAsync(captured),
                toolTip: $"{captured.Name} · {captured.Mode}"));
        }
        recipes.DropDownItems.Add(new Forms.ToolStripSeparator());
        recipes.DropDownItems.Add(MenuEntry(Loc.Get("Menu_ManageRecipes"), OpenRecipesManager));
        menu.Items.Add(recipes);

        menu.Items.Add(new Forms.ToolStripSeparator());
        var send = new Forms.ToolStripMenuItem(Loc.Get("Menu_Send"));
        send.DropDownItems.Add(MenuEntry(Loc.Get("Dest_Email"), () => _ = RunDirectDestinationAsync("email"),
            toolTip: Loc.Get("Tooltip_Email")));
        if (WindowsShareService.IsSupported())
            send.DropDownItems.Add(MenuEntry(Loc.Get("Dest_WinShare"), () => _ = RunDirectDestinationAsync("win_share"),
                toolTip: Loc.Get("Tooltip_WinShare")));
        menu.Items.Add(send);
        return menu;
    }

    private async Task StartRecordVideoAsync()
    {
        if (_busy) return;
        _busy = true;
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

                string outputDir = _settings.EffectiveOutputDirectory;
                Directory.CreateDirectory(outputDir);
                string path = Path.Combine(outputDir, _settings.BuildFileName(DateTime.Now) + ".mp4");
                var options = new VideoRecorderOptions(
                    sx, sy, rect.Width, rect.Height,
                    _settings.VideoFps, _settings.VideoBitrateMbps,
                    _settings.VideoIncludeCursor, _settings.VideoCaptureSystemAudio, _settings.VideoCaptureMic,
                    path);

                var hud = new VideoRecorderWindow(options)
                {
                    Left = Math.Max(10, sx + rect.Width - 400),
                    Top = Math.Max(10, sy + 10)
                };
                hud.Show();
                await hud.RecordingTask;

                if (hud.ErrorMessage is { Length: > 0 } err)
                {
                    MessageBox.Show(this, Loc.Format("Error_CaptureFailed", err), "PrintSync",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                else if (hud.OutputPath is { Length: > 0 } saved)
                {
                    StatusText.Text = Loc.Format("Status_VideoSaved", saved);
                    string message = Loc.Format("Status_VideoSaved", saved);
                    if (hud.AudioWarning is { Length: > 0 } warn) message += "\n\n" + warn;
                    if (MessageBox.Show(this, message + "\n\n" + Loc.Get("Video_OpenFolder"),
                            Loc.Get("Video_Title"), MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                        RevealInExplorer(saved);
                }
            }
            ShowMain();
        }
        catch (Exception ex)
        {
            StatusText.Text = Loc.Format("Error_CaptureFailed", ex.Message);
            ShowMain();
        }
        finally { _busy = false; }
    }

    private async Task RunDirectDestinationAsync(string destinationId)
    {
        try
        {
            byte[]? png = _lastPng;
            if (png is null)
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
                    using Bitmap region = ScreenCapture.CaptureRegion(
                        WindowCapture.VirtualScreenX + rect.X, WindowCapture.VirtualScreenY + rect.Y, rect.Width, rect.Height);
                    png = ScreenCapture.ToPng(region);
                }
                ShowMain();
            }

            var source = ScreenCapture.FromPng(png);
            var ctx = new ExportContext
            {
                Settings = _settings, PngBytes = png, Width = source.PixelWidth, Height = source.PixelHeight,
                Title = "", Mode = Loc.Get("Mode_Region")
            };
            var dispatcher = new DestinationDispatcher(CoreDestinationFactory.CreateHandlers(BuildDestinationDeps()));
            DestinationDispatchSummary summary = await dispatcher.RunAsync(_settings, ctx, [destinationId]);
            StatusText.Text = summary.LastMessage ?? "";

            // Plan M15.2: on Windows Share failure fall back to the destination picker with alternatives.
            if (summary.Errors.Count > 0)
            {
                MessageBox.Show(this, string.Join("\n", summary.Errors), "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
                if (destinationId == "win_share")
                {
                    var alternatives = dispatcher.GetAvailableInOrder(_settings, ctx,
                        ["open_editor", "copy_image", "save_direct", "save_as", "email"]);
                    var picker = new DestinationPickerWindow(ctx, alternatives);
                    if (picker.ShowDialog() == true && picker.SelectedDestinationId is { Length: > 0 } chosen)
                    {
                        DestinationDispatchSummary alt = await dispatcher.RunAsync(_settings, ctx, [chosen]);
                        StatusText.Text = alt.LastMessage ?? "";
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error($"Direct destination '{destinationId}' failed", ex);
            StatusText.Text = Loc.Format("Error_CaptureFailed", ex.Message);
            ShowMain();
        }
    }

    private async Task OpenCollageAsync()
    {
        try
        {
            var dialog = new CollageWindow(_settings, _history.GetRecent(20), _history.LibraryDirectory) { Owner = this };
            if (dialog.ShowDialog() != true || dialog.ResultPng is not { Length: > 0 } png) return;
            using var ms = new MemoryStream(png, writable: false);
            using var bmp = new Bitmap(ms);
            await SetCaptureAsync(bmp, Loc.Get("Collage_Title"), "");
            StatusText.Text = Loc.Get("Collage_Saved");
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not create collage", ex);
            MessageBox.Show(this, Loc.Format("Collage_Failed", ex.Message), "PrintSync",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task RunRecipeAsync(CaptureRecipe recipe)
    {
        if (recipe.HasCustomSteps)
        {
            await RunRecipePipelineAsync(recipe);
            return;
        }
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
        try
        {
            BitmapSource source = ScreenCapture.FromPng(png);
            var overlay = new TextAreaSelectWindow(source, this);
            if (overlay.ShowDialog() != true || overlay.SelectedRect is not System.Drawing.Rectangle selected)
                return;

            StatusText.Text = Loc.Get("Status_OcrReading");
            (byte[] croppedPng, OcrResult result) = await TextAreaSelection.CropAndRecognizeAreaAsync(_ocr, png, selected);
            string text = TextAreaSelection.ResolveAreaText(result);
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

            if (TextAreaSelection.ShouldShowRegionPicker(_settings.AutoCopyOcrText, result))
            {
                BitmapSource cropSource = ScreenCapture.FromPng(croppedPng);
                var picker = new TextSelectOverlayWindow(
                    cropSource, TextAreaSelection.SelectableBlocks(result), isScreenCapture: false, owner: this);
                bool? picked = picker.ShowDialog();
                if (picked == true && !string.IsNullOrWhiteSpace(picker.UrlToOpen))
                {
                    string url = picker.UrlToOpen!;
                    if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
                        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
                        StatusText.Text = Loc.Format("TextMode_UrlOpened", ShortenToastText(url));
                    }
                    else
                    {
                        StatusText.Text = Loc.Get("Status_OcrCancelled");
                    }
                    return;
                }
                if (picked != true || string.IsNullOrWhiteSpace(picker.SelectedText))
                {
                    StatusText.Text = Loc.Get("Status_OcrCancelled");
                    return;
                }
                string copiedText = picker.SelectedText.Trim();
                StatusText.Text = Loc.Format("Status_OcrCopied", copiedText.Length, result.ProviderName, historyWarning);
                return;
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

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_lastPng is null) return;
        ExportFormat defaultFormat = ImageEncoder.Parse(_settings.ExportFormat);
        var dialog = new SaveFileDialog
        {
            Title = Loc.Get("Dialog_SaveCapture"),
            Filter = SaveDialogFormats.BuildFilter(),
            FilterIndex = SaveDialogFormats.GetFilterIndex(defaultFormat),
            DefaultExt = "." + ImageEncoder.Extension(defaultFormat),
            AddExtension = true,
            InitialDirectory = Directory.Exists(_settings.EffectiveOutputDirectory) ? _settings.EffectiveOutputDirectory : null,
            FileName = _settings.BuildFileName(DateTime.Now)
        };
        if (dialog.ShowDialog(this) != true) return;
        string path = SaveDialogFormats.NormalizePath(dialog.FileName, SaveDialogFormats.GetFormatAtFilterIndex(dialog.FilterIndex));
        ExportFormat format = SaveDialogFormats.FormatForExtension(path, defaultFormat);
        try
        {
            var options = QualityPromptHelper.ApplyInteractiveQuality(_settings, format, this);
            if (options is null) return;
            byte[] encoded = await ImageEncoder.EncodeAsync(_lastPng, format, options, new PrintSync.Services.Integrations.ProcessRunner());
            await File.WriteAllBytesAsync(path, encoded);
            DestinationSaveHelper.RecordAfterExport(_settings, path);
            SaveSettings();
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
            byte[] data = await ImageEncoder.EncodeAsync(png, format, options: null);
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

    private void ClearRecentSearch_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ClearRecentSearch.Visibility = SearchBox.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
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
        try
        {
            _recent.Clear();
            foreach (RecentItem item in matches) _recent.Add(item);
            if (_currentRecordId is long id)
                RecentList.SelectedItem = _recent.FirstOrDefault(item => item.Id == id);
        }
        finally { _suppressSelection = false; }

        RecentCountText.Text = query.Length == 0
            ? _allRecent.Count.ToString()
            : Loc.Format("Recent_FilteredCount", _recent.Count, _allRecent.Count);
    }

    /// <summary>Drops combining marks so "ola" matches "Olá" and vice versa.</summary>
    private static string FoldAccents(string value) => LibraryFilter.FoldAccents(value);

    private async void RecentList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        int version = ++_recentLoadVersion;
        if (_suppressSelection) return;
        if (RecentList.SelectedItem is not RecentItem item) return;

        try
        {
            byte[] png = await File.ReadAllBytesAsync(item.FilePath);
            if (version != _recentLoadVersion) return;
            if (RecentList.SelectedItem is not RecentItem current || current.Id != item.Id) return;
            _currentRecordId = item.Id;
            string info = $"{item.Width} × {item.Height} px · PNG · {item.Mode}";
            PresentPng(png, info, Loc.Format("Status_OpenedLibrary", item.Timestamp.ToLocalTime().ToString("HH:mm:ss")));
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not load the Library image '{item.FilePath}'", ex);
            if (version == _recentLoadVersion)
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

    private async void OpenLibraryItemInEditor(RecentItem item)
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
            byte[] png = await File.ReadAllBytesAsync(path);
            var resolvedRecord = await ResolveEditorRecordAsync(record, png);
            record = resolvedRecord.Record;
            bool detached = resolvedRecord.Detached;
            _currentRecordId = detached ? null : item.Id;
            string mode = record?.Mode ?? item.Mode;
            string title = record?.Title ?? item.Title;
            string? warning = detached ? Loc.Get("Editor_PreviewDetached") : null;
            bool blockSidecarSave = false;
            EditorDocument? document = detached ? null : TryLoadLibraryProject(path, png, record, out warning, out blockSidecarSave);
            EditorSessionController session = CreateEditorSession(record, mode, title, blockSidecarSave);
            _ = RunEditorModalAsync(png, title, session, document, warning);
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
        DarkMenuRenderer.ShowAtCursor(BuildRecentMenu(item), Dispatcher);
    }

    private Forms.ContextMenuStrip BuildRecentMenu(RecentItem item)
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(MenuEntry(Loc.Get("Action_Edit"), () => OpenLibraryItemInEditor(item)));

        Forms.ToolStripMenuItem copy = MenuEntry(Loc.Get("Action_CopyImage"), () => _ = CopyCurrentCaptureAsync(), "Ctrl+C");
        copy.Enabled = _lastPng is not null;
        menu.Items.Add(copy);
        menu.Items.Add(MenuEntry(Loc.Get("Menu_ShowInExplorer"), () => RevealInExplorer(item.FilePath)));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(MenuEntry(Loc.Get("Recent_DeleteToolTip"), () => DeleteRecent(item)));
        return menu;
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

    private async Task CopyCurrentCaptureAsync()
    {
        if (_lastPng is not { Length: > 0 } png) return;
        bool ok = await ClipboardHelper.CopyImageAsync(png, _settings.ClipboardFormats);
        StatusText.Text = ok ? Loc.Get("Status_ImageCopied") : Loc.Get("Status_ClipboardCopyFailed");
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

    private sealed class RecentItem : INotifyPropertyChanged
    {
        private readonly System.Windows.Threading.Dispatcher _dispatcher =
            Application.Current?.Dispatcher ?? System.Windows.Threading.Dispatcher.CurrentDispatcher;
        private ImageSource? _thumbnail;
        private int _thumbnailRequested;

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

        public event PropertyChangedEventHandler? PropertyChanged;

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

        // Load/decode thumbnails off the UI thread so scrolling long Libraries never blocks input.
        public ImageSource? Thumbnail
        {
            get
            {
                if (_thumbnail is null && Interlocked.Exchange(ref _thumbnailRequested, 1) == 0)
                    _ = LoadThumbnailAsync();
                return _thumbnail;
            }
        }

        private async Task LoadThumbnailAsync()
        {
            try
            {
                string path = FilePath;
                ImageSource? image = await Task.Run(() => LoadThumbnail(path)).ConfigureAwait(false);
                if (image is null || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) return;
                if (_dispatcher.CheckAccess()) SetThumbnail(image);
                else _ = _dispatcher.BeginInvoke(new Action(() => SetThumbnail(image)));
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Could not load Library thumbnail for '{FilePath}'", ex);
            }
        }

        private void SetThumbnail(ImageSource image)
        {
            _thumbnail = image;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
        }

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
            catch (Exception ex)
            {
                AppLog.Warn($"Could not decode Library thumbnail for '{path}'", ex);
                return null;
            }
        }
    }
}
