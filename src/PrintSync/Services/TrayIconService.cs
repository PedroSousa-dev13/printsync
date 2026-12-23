using PrintSync.Services.Capture;
using PrintSync.Services.Localization;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace PrintSync.Services;

/// <summary>
/// System tray icon and context menu. The menu is rebuilt every time it opens so the
/// window list, monitor presets, cursor toggle, delay radios and settings are always current.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Action _show;
    private readonly Action _region;
    private readonly Action _fullscreen;
    private readonly Action _pickWindow;
    private readonly Action<WindowInfo> _captureWindow;
    private readonly Func<int> _getDelay;
    private readonly Action<int> _setDelay;
    private readonly Action _openSettings;
    private readonly Action _exit;
    private readonly Action? _lastRegion;
    private readonly Action? _activeWindow;
    private readonly Action? _clipboardImage;
    private readonly Action? _openImageFile;
    private readonly Action<ScreenPreset, int>? _capturePreset;
    private readonly Func<bool>? _getCaptureCursor;
    private readonly Action<bool>? _setCaptureCursor;
    private readonly Func<bool>? _getShowThumbnails;
    private readonly SynchronizationContext? _syncContext;
    private CancellationTokenSource? _thumbCts;
    private bool _balloonShown;
    private bool _disposed;

    public TrayIconService(
        Action show,
        Action region,
        Action fullscreen,
        Action pickWindow,
        Action<WindowInfo> captureWindow,
        Func<int> getDelay,
        Action<int> setDelay,
        Action openSettings,
        Action exit,
        Action? lastRegion = null,
        Action? activeWindow = null,
        Action? clipboardImage = null,
        Action? openImageFile = null,
        Action<ScreenPreset, int>? capturePreset = null,
        Func<bool>? getCaptureCursor = null,
        Action<bool>? setCaptureCursor = null,
        Func<bool>? getShowThumbnails = null)
    {
        _show = show;
        _region = region;
        _fullscreen = fullscreen;
        _pickWindow = pickWindow;
        _captureWindow = captureWindow;
        _getDelay = getDelay;
        _setDelay = setDelay;
        _openSettings = openSettings;
        _exit = exit;
        _lastRegion = lastRegion;
        _activeWindow = activeWindow;
        _clipboardImage = clipboardImage;
        _openImageFile = openImageFile;
        _capturePreset = capturePreset;
        _getCaptureCursor = getCaptureCursor;
        _setCaptureCursor = setCaptureCursor;
        _getShowThumbnails = getShowThumbnails;
        _syncContext = SynchronizationContext.Current;

        _menu = new Forms.ContextMenuStrip();
        DarkMenuRenderer.Apply(_menu);
        _menu.Opening += (_, _) => BuildMenu();
        _menu.Closed += (_, _) => CancelWindowThumbnails();
        _menu.ShowImageMargin = false;

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = LoadAppIcon(),
            Text = "PrintSync",
            Visible = true,
            ContextMenuStrip = _menu
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) _show();
        };
    }

    public void ShowHideHintOnce()
    {
        if (_balloonShown) return;
        _balloonShown = true;
        try
        {
            _notifyIcon.ShowBalloonTip(
                2500,
                Localizer.Instance.Get("Tray_HintTitle"),
                Localizer.Instance.Get("Tray_HintBody"),
                Forms.ToolTipIcon.Info);
        }
        catch
        {
            // Balloon tips can be disabled by the system; never let that break hiding.
        }
    }

    private void BuildMenu()
    {
        CancelWindowThumbnails();
        foreach (Forms.ToolStripItem old in _menu.Items) old.Dispose();
        _menu.Items.Clear();

        var loc = Localizer.Instance;

        var region = new Forms.ToolStripMenuItem(loc.Get("Tray_CaptureRegion")) { Font = new Drawing.Font(_menu.Font, Drawing.FontStyle.Bold) };
        region.Click += (_, _) => _region();
        _menu.Items.Add(region);

        if (_lastRegion is not null)
        {
            var lastRegion = new Forms.ToolStripMenuItem(loc.Get("Tray_LastRegion"));
            lastRegion.Click += (_, _) => _lastRegion();
            _menu.Items.Add(lastRegion);
        }

        var full = new Forms.ToolStripMenuItem(loc.Get("Tray_CaptureFull"));
        full.Click += (_, _) => _fullscreen();
        if (_capturePreset is not null)
        {
            AddFullScreenPresetItems(full.DropDownItems, loc, _capturePreset);
        }
        _menu.Items.Add(full);

        var windowMenu = new Forms.ToolStripMenuItem(loc.Get("Tray_CaptureWindow"));
        var pick = new Forms.ToolStripMenuItem(loc.Get("Menu_PickWindow"));
        pick.Click += (_, _) => _pickWindow();
        windowMenu.DropDownItems.Add(pick);

        if (_activeWindow is not null)
        {
            var active = new Forms.ToolStripMenuItem(loc.Get("Tray_ActiveWindow"));
            active.Click += (_, _) => _activeWindow();
            windowMenu.DropDownItems.Add(active);
        }
        windowMenu.DropDownItems.Add(new Forms.ToolStripSeparator());

        List<WindowInfo> windows;
        try { windows = WindowCapture.GetWindows(); }
        catch { windows = []; }

        var windowItems = new List<Forms.ToolStripMenuItem>();
        if (windows.Count == 0)
        {
            windowMenu.DropDownItems.Add(new Forms.ToolStripMenuItem(loc.Get("Menu_NoWindows")) { Enabled = false });
        }
        else
        {
            foreach (var window in windows.Take(30))
            {
                var item = new Forms.ToolStripMenuItem(Shorten(window.Title, 56))
                {
                    ImageScaling = Forms.ToolStripItemImageScaling.None
                };
                item.Click += (_, _) => _captureWindow(window);
                windowMenu.DropDownItems.Add(item);
                windowItems.Add(item);
            }

            bool showThumbs = _getShowThumbnails?.Invoke() ?? false;
            if (showThumbs)
            {
                var capturedItems = windowItems.ToList();
                var capturedWindows = windows.Take(30).ToList();
                var dropDown = windowMenu.DropDown;
                dropDown.Opened += async (_, _) =>
                {
                    _thumbCts?.Cancel();
                    _thumbCts?.Dispose();
                    _thumbCts = new CancellationTokenSource();
                    CancellationToken token = _thumbCts.Token;
                    SynchronizationContext context = _syncContext ?? SynchronizationContext.Current ?? new SynchronizationContext();
                    await WindowThumbnailProvider.PopulateThumbnailsAsync(dropDown, capturedItems, capturedWindows, token, context);
                };
                dropDown.Closed += (_, _) =>
                {
                    CancelWindowThumbnails();
                    WindowThumbnailProvider.DisposeItemImages(capturedItems);
                };
            }
        }
        _menu.Items.Add(windowMenu);

        if (_clipboardImage is not null)
        {
            var clipboard = new Forms.ToolStripMenuItem(loc.Get("Tray_ClipboardImage"));
            clipboard.Click += (_, _) => _clipboardImage();
            _menu.Items.Add(clipboard);
        }

        if (_openImageFile is not null)
        {
            var openFile = new Forms.ToolStripMenuItem(loc.Get("Tray_OpenImageFile"));
            openFile.Click += (_, _) => _openImageFile();
            _menu.Items.Add(openFile);
        }

        var delayMenu = new Forms.ToolStripMenuItem(loc.Get("Tray_Delay"));
        int currentDelay = _getDelay();
        foreach (int seconds in AppSettings.DelayChoices)
        {
            var item = new Forms.ToolStripMenuItem(seconds == 0 ? loc.Get("Delay_Off") : loc.Format("Delay_SecondsFull", seconds))
            {
                Checked = seconds == currentDelay
            };
            int value = seconds;
            item.Click += (_, _) => _setDelay(value);
            delayMenu.DropDownItems.Add(item);
        }
        _menu.Items.Add(delayMenu);

        if (_getCaptureCursor is not null && _setCaptureCursor is not null)
        {
            var cursorToggle = new Forms.ToolStripMenuItem(loc.Get("Settings_CaptureCursor"))
            {
                Checked = _getCaptureCursor()
            };
            cursorToggle.Click += (_, _) => _setCaptureCursor(!_getCaptureCursor());
            _menu.Items.Add(cursorToggle);
        }

        _menu.Items.Add(new Forms.ToolStripSeparator());

        var settings = new Forms.ToolStripMenuItem(loc.Get("Tray_Settings"));
        settings.Click += (_, _) => _openSettings();
        _menu.Items.Add(settings);

        var show = new Forms.ToolStripMenuItem(loc.Get("Tray_Show"));
        show.Click += (_, _) => _show();
        _menu.Items.Add(show);

        var exit = new Forms.ToolStripMenuItem(loc.Get("Tray_Exit"));
        exit.Click += (_, _) => _exit();
        _menu.Items.Add(exit);
    }

    public static void AddFullScreenPresetItems(Forms.ToolStripItemCollection target, Localizer loc, Action<ScreenPreset, int> action)
    {
        List<MonitorInfo> monitors;
        try { monitors = Monitors.GetMonitors(); } catch { monitors = []; }

        void AddItem(string text, ScreenPreset preset, int monitorIndex)
        {
            var item = new Forms.ToolStripMenuItem(text);
            item.Click += (_, _) => action(preset, monitorIndex);
            target.Add(item);
        }

        AddItem(loc.Get("Screen_AllMonitors"), ScreenPreset.All, 0);
        foreach (var m in monitors)
            AddItem(m.DisplayName, ScreenPreset.Monitor, m.Index);

        target.Add(new Forms.ToolStripSeparator());
        AddItem(loc.Get("Screen_LeftHalf"), ScreenPreset.LeftHalf, 0);
        AddItem(loc.Get("Screen_RightHalf"), ScreenPreset.RightHalf, 0);
        AddItem(loc.Get("Screen_TopHalf"), ScreenPreset.TopHalf, 0);
        AddItem(loc.Get("Screen_BottomHalf"), ScreenPreset.BottomHalf, 0);
    }

    private void CancelWindowThumbnails()
    {
        try
        {
            _thumbCts?.Cancel();
            _thumbCts?.Dispose();
        }
        catch { }
        _thumbCts = null;
    }

    private static string Shorten(string text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return Localizer.Instance.Get("Window_Untitled");
        text = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return text.Length <= max ? text : text[..(max - 1)] + "…";
    }

    private static Drawing.Icon LoadAppIcon()
    {
        try
        {
            var uri = new Uri("pack://application:,,,/Assets/PrintSync.ico");
            var resource = System.Windows.Application.GetResourceStream(uri);
            if (resource is not null)
            {
                using var stream = resource.Stream;
                using var icon = new Drawing.Icon(stream);
                return (Drawing.Icon)icon.Clone();
            }
        }
        catch { }

        try
        {
            string? exe = Environment.ProcessPath;
            if (exe is not null) return Drawing.Icon.ExtractAssociatedIcon(exe) ?? Drawing.SystemIcons.Application;
        }
        catch { }
        return Drawing.SystemIcons.Application;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelWindowThumbnails();
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
    }
}
