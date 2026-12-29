using PrintSync.Services.Capture;
using PrintSync.Services.Localization;
using PrintSync.Services.Logging;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace PrintSync.Services;

/// <summary>Named actions for the tray icon so callbacks are never swapped by positional mistakes.</summary>
public sealed record TrayActions
{
    public Action ShowMain { get; init; } = static () => { };
    public Func<Task> Region { get; init; } = static () => Task.CompletedTask;
    public Func<Task> LastRegion { get; init; } = static () => Task.CompletedTask;
    public Func<Task> Fullscreen { get; init; } = static () => Task.CompletedTask;
    public Func<Task> PickWindow { get; init; } = static () => Task.CompletedTask;
    public Action<WindowInfo> CaptureWindow { get; init; } = static _ => { };
    public Func<Task> ActiveWindow { get; init; } = static () => Task.CompletedTask;
    public Action<ScreenPreset, int> CapturePreset { get; init; } = static (_, _) => { };
    public Action<int> FixedSize { get; init; } = static _ => { };
    public Func<Task> Scrolling { get; init; } = static () => Task.CompletedTask;
    public Func<Task> RecordGif { get; init; } = static () => Task.CompletedTask;
    public Func<Task> ClipboardImage { get; init; } = static () => Task.CompletedTask;
    public Func<Task> TextMode { get; init; } = static () => Task.CompletedTask;
    public Action OpenImageFile { get; init; } = static () => { };
    public Action<CaptureRecipe> RunRecipe { get; init; } = static _ => { };
    public Action ManageRecipes { get; init; } = static () => { };
    public Action OpenLastInExplorer { get; init; } = static () => { };
    public Action OpenLastInEditor { get; init; } = static () => { };
    public Action QuickPreferences { get; init; } = static () => { };
    public Action OpenSettings { get; init; } = static () => { };
    public Action<int> SetDelay { get; init; } = static _ => { };
    public Action<string> SetPostCaptureMode { get; init; } = static _ => { };
    public Action<bool> SetCaptureCursor { get; init; } = static _ => { };
    public Action Exit { get; init; } = static () => { };
}

/// <summary>
/// System tray icon v2: full context menu rebuilt on open with current settings, monitor/halves presets,
/// fixed-size presets, recipes, post-capture mode radios, delay, cursor checkbox and configurable
/// left / double-click actions with a timer disambiguating single vs double click.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Forms.Timer _clickTimer;
    private readonly TrayClickStateMachine _clickMachine = new();
    private long _lastDoubleClickTick = -10000;

    private readonly TrayActions _actions;
    private readonly Func<AppSettings> _getSettings;
    private readonly SynchronizationContext? _syncContext;
    private CancellationTokenSource? _thumbCts;
    private bool _balloonShown;
    private bool _disposed;

    public TrayIconService(TrayActions actions, Func<AppSettings> getSettings)
    {
        _actions = actions;
        _getSettings = getSettings;
        _syncContext = SynchronizationContext.Current;

        _menu = new Forms.ContextMenuStrip();
        DarkMenuRenderer.Apply(_menu);
        _menu.Opening += (_, _) => BuildMenu();
        _menu.Closed += (_, _) => CancelWindowThumbnails();

        _clickTimer = new Forms.Timer { Interval = Math.Max(100, Forms.SystemInformation.DoubleClickTime) };
        _clickTimer.Tick += (_, _) =>
        {
            _clickTimer.Stop();
            foreach (string action in _clickMachine.OnTimerTick(Environment.TickCount64, _getSettings().TrayLeftClickAction))
                RunTrayAction(action);
        };

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = LoadAppIcon(),
            Text = "PrintSync",
            Visible = true,
            ContextMenuStrip = _menu
        };
        _notifyIcon.MouseClick += OnNotifyMouseClick;
        _notifyIcon.MouseDoubleClick += OnNotifyMouseDoubleClick;
        RefreshHideTrayIcon();
    }

    /// <summary>M19.5 HideTrayIcon: hides the tray icon while keeping the app reachable via hotkeys and IPC.</summary>
    public void RefreshHideTrayIcon()
    {
        if (_disposed) return;
        try { _notifyIcon.Visible = !_getSettings().HideTrayIcon; }
        catch (Exception ex) { AppLog.Warn("Could not update tray icon visibility", ex); }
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

    private void OnNotifyMouseClick(object? sender, Forms.MouseEventArgs e)
    {
        if (e.Button != Forms.MouseButtons.Left) return;
        if (Environment.TickCount64 - _lastDoubleClickTick < 80) return;

        AppSettings s = _getSettings();
        foreach (string action in _clickMachine.OnLeftClick(Environment.TickCount64, s.TrayLeftClickAction, s.TrayDoubleClickAction, Forms.SystemInformation.DoubleClickTime))
            RunTrayAction(action);

        if (_clickMachine.HasPendingSingleClick)
        {
            _clickTimer.Interval = Math.Max(100, Forms.SystemInformation.DoubleClickTime);
            _clickTimer.Start();
        }
        else
        {
            _clickTimer.Stop();
        }
    }

    private void OnNotifyMouseDoubleClick(object? sender, Forms.MouseEventArgs e)
    {
        if (e.Button != Forms.MouseButtons.Left) return;
        _lastDoubleClickTick = Environment.TickCount64;
        _clickTimer.Stop();
        foreach (string action in _clickMachine.OnDoubleClick(_getSettings().TrayDoubleClickAction))
            RunTrayAction(action);
    }

    private void RunTrayAction(string actionId)
    {
        switch (actionId)
        {
            case "context_menu":
                try { _menu.Show(Forms.Control.MousePosition); }
                catch (Exception ex) { AppLog.Warn("Could not show the tray context menu", ex); }
                break;
            case "show_main": _actions.ShowMain(); break;
            case "capture_region": _ = _actions.Region(); break;
            case "capture_last_region": _ = _actions.LastRegion(); break;
            case "capture_window_pick": _ = _actions.PickWindow(); break;
            case "capture_fullscreen": _ = _actions.Fullscreen(); break;
            case "capture_clipboard": _ = _actions.ClipboardImage(); break;
            case "capture_text_mode": _ = _actions.TextMode(); break;
            case "open_last_in_explorer": _actions.OpenLastInExplorer(); break;
            case "open_last_in_editor": _actions.OpenLastInEditor(); break;
            case "open_settings": _actions.OpenSettings(); break;
            case "none":
            default:
                break;
        }
    }

    public void RefreshTheme()
    {
        DarkMenuRenderer.Apply(_menu);
        RefreshHideTrayIcon();
    }

    private void BuildMenu()
    {
        CancelWindowThumbnails();
        foreach (Forms.ToolStripItem old in _menu.Items.Cast<Forms.ToolStripItem>().ToList()) old.Dispose();
        _menu.Items.Clear();
        DarkMenuRenderer.ReserveChecks(_menu);

        var loc = Localizer.Instance;
        AppSettings s = _getSettings();
        Dictionary<string, HotkeyBinding> hotkeys;
        try { hotkeys = s.Hotkeys.ResolveAll(); } catch { hotkeys = new Dictionary<string, HotkeyBinding>(); }
        string? Hk(string action) => hotkeys.TryGetValue(action, out var b) ? b.ToString() : null;

        var region = new Forms.ToolStripMenuItem(loc.Get("Tray_CaptureRegion"))
        {
            Font = new Drawing.Font(_menu.Font, Drawing.FontStyle.Bold),
            ShortcutKeyDisplayString = Hk("region") ?? ""
        };
        region.Click += (_, _) => _ = _actions.Region();
        _menu.Items.Add(region);

        var lastRegion = new Forms.ToolStripMenuItem(loc.Get("Tray_LastRegion")) { ShortcutKeyDisplayString = Hk(HotkeySettings.ActionLastRegion) ?? "" };
        lastRegion.Click += (_, _) => _ = _actions.LastRegion();
        _menu.Items.Add(lastRegion);

        var full = new Forms.ToolStripMenuItem(loc.Get("Tray_CaptureFull")) { ShortcutKeyDisplayString = Hk("fullscreen") ?? "" };
        AddFullScreenPresetItems(full.DropDownItems, loc, (preset, idx) => _actions.CapturePreset(preset, idx));
        _menu.Items.Add(full);

        var windowMenu = new Forms.ToolStripMenuItem(loc.Get("Tray_CaptureWindow"));
        var pick = new Forms.ToolStripMenuItem(loc.Get("Menu_PickWindow")) { ShortcutKeyDisplayString = Hk("window_pick") ?? "" };
        pick.Click += (_, _) => _ = _actions.PickWindow();
        windowMenu.DropDownItems.Add(pick);

        var active = new Forms.ToolStripMenuItem(loc.Get("Tray_ActiveWindow")) { ShortcutKeyDisplayString = Hk(HotkeySettings.ActionActiveWindow) ?? "" };
        active.Click += (_, _) => _ = _actions.ActiveWindow();
        windowMenu.DropDownItems.Add(active);
        windowMenu.DropDownItems.Add(new Forms.ToolStripSeparator());

        List<WindowInfo> windows;
        try { windows = WindowCapture.GetWindows(); }
        catch { windows = []; }

        var windowItems = new List<Forms.ToolStripMenuItem>();
        int maxTitleLen = Math.Clamp(s.WindowMenuMaxTitleLength, 20, 200);
        if (windows.Count == 0)
        {
            windowMenu.DropDownItems.Add(new Forms.ToolStripMenuItem(loc.Get("Menu_NoWindows")) { Enabled = false });
        }
        else
        {
            foreach (WindowInfo window in windows.Take(30))
            {
                var item = new Forms.ToolStripMenuItem(Shorten(window.Title, maxTitleLen))
                {
                    ImageScaling = Forms.ToolStripItemImageScaling.None,
                    Tag = window, // Full WindowInfo kept intact in Tag (never the truncated string).
                    ToolTipText = window.Title
                };
                item.Click += (_, _) => _actions.CaptureWindow(window);
                windowMenu.DropDownItems.Add(item);
                windowItems.Add(item);
            }

            if (s.ShowWindowThumbnails)
            {
                DarkMenuRenderer.ReserveImages(windowMenu.DropDown);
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

        // Fixed size presets submenu.
        var fixedMenu = new Forms.ToolStripMenuItem(loc.Get("Tray_FixedSize"));
        List<Drawing.Size> fixedSizes = FixedSizePreset.ParseList(s.FixedSizes);
        for (int i = 0; i < fixedSizes.Count; i++)
        {
            Drawing.Size sz = fixedSizes[i];
            int index = i;
            var item = new Forms.ToolStripMenuItem($"{sz.Width} × {sz.Height}")
            {
                ShortcutKeyDisplayString = (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)
            };
            item.Click += (_, _) => _actions.FixedSize(index);
            fixedMenu.DropDownItems.Add(item);
        }
        _menu.Items.Add(fixedMenu);

        _menu.Items.Add(new Forms.ToolStripSeparator());

        var scrolling = new Forms.ToolStripMenuItem(loc.Get("Action_Scrolling"));
        scrolling.Click += (_, _) => _ = _actions.Scrolling();
        _menu.Items.Add(scrolling);

        var gif = new Forms.ToolStripMenuItem(loc.Get("Action_RecordGif"));
        gif.Click += (_, _) => _ = _actions.RecordGif();
        _menu.Items.Add(gif);

        var clipboard = new Forms.ToolStripMenuItem(loc.Get("Tray_ClipboardImage")) { ShortcutKeyDisplayString = Hk(HotkeySettings.ActionClipboardImage) ?? "" };
        clipboard.Click += (_, _) => _ = _actions.ClipboardImage();
        _menu.Items.Add(clipboard);

        var textMode = new Forms.ToolStripMenuItem(loc.Get("Tray_TextMode"));
        textMode.Click += (_, _) => _ = _actions.TextMode();
        _menu.Items.Add(textMode);

        var openFile = new Forms.ToolStripMenuItem(loc.Get("Tray_OpenImageFile"));
        openFile.Click += (_, _) => _actions.OpenImageFile();
        _menu.Items.Add(openFile);

        var recipesMenu = new Forms.ToolStripMenuItem(loc.Get("Action_Recipes"));
        List<CaptureRecipe> trayRecipes = s.Recipes.Where(r => r.ShowInTrayMenu).ToList();
        if (trayRecipes.Count == 0)
        {
            recipesMenu.DropDownItems.Add(new Forms.ToolStripMenuItem(loc.Get("Menu_NoRecipes")) { Enabled = false });
        }
        else
        {
            foreach (CaptureRecipe recipe in trayRecipes)
            {
                CaptureRecipe captured = recipe;
                var rItem = new Forms.ToolStripMenuItem(Shorten(captured.Name, 48)) { ToolTipText = captured.Name };
                rItem.Click += (_, _) => _actions.RunRecipe(captured.Clone());
                recipesMenu.DropDownItems.Add(rItem);
            }
        }
        recipesMenu.DropDownItems.Add(new Forms.ToolStripSeparator());
        var manageRecipes = new Forms.ToolStripMenuItem(loc.Get("Menu_ManageRecipes"));
        manageRecipes.Click += (_, _) => _actions.ManageRecipes();
        recipesMenu.DropDownItems.Add(manageRecipes);
        _menu.Items.Add(recipesMenu);

        _menu.Items.Add(new Forms.ToolStripSeparator());

        var postMenu = new Forms.ToolStripMenuItem(loc.Get("Settings_PostCaptureMode"));
        AddPostModeRadio(postMenu, loc.Get("PostMode_Preview"), AppSettings.PostModePreview, s.PostCaptureMode);
        AddPostModeRadio(postMenu, loc.Get("PostMode_Picker"), AppSettings.PostModePicker, s.PostCaptureMode);
        AddPostModeRadio(postMenu, loc.Get("PostMode_Auto"), AppSettings.PostModeAuto, s.PostCaptureMode);
        _menu.Items.Add(postMenu);

        var cursorToggle = new Forms.ToolStripMenuItem(loc.Get("Settings_CaptureCursor")) { Checked = s.CaptureMousepointer };
        cursorToggle.Click += (_, _) => _actions.SetCaptureCursor(!_getSettings().CaptureMousepointer);
        _menu.Items.Add(cursorToggle);

        var delayMenu = new Forms.ToolStripMenuItem(loc.Get("Tray_Delay"));
        foreach (int seconds in AppSettings.TrayDelayChoices)
        {
            var item = new Forms.ToolStripMenuItem(DelayLabel(loc, seconds))
            {
                Checked = (s.DelayMilliseconds <= 0 || s.DelayMilliseconds % 1000 == 0) && seconds == s.DelaySeconds
            };
            int value = seconds;
            item.Click += (_, _) => _actions.SetDelay(value);
            delayMenu.DropDownItems.Add(item);
        }
        _menu.Items.Add(delayMenu);

        _menu.Items.Add(new Forms.ToolStripSeparator());

        var openLastLoc = new Forms.ToolStripMenuItem(loc.Get("Tray_OpenLastLocation"));
        openLastLoc.Click += (_, _) => _actions.OpenLastInExplorer();
        _menu.Items.Add(openLastLoc);

        var quickPrefs = new Forms.ToolStripMenuItem(loc.Get("Tray_QuickPreferences"));
        quickPrefs.Click += (_, _) => _actions.QuickPreferences();
        _menu.Items.Add(quickPrefs);

        var settings = new Forms.ToolStripMenuItem(loc.Get("Tray_Settings"));
        settings.Click += (_, _) => _actions.OpenSettings();
        _menu.Items.Add(settings);

        var show = new Forms.ToolStripMenuItem(loc.Get("Tray_Show"));
        show.Click += (_, _) => _actions.ShowMain();
        _menu.Items.Add(show);

        _menu.Items.Add(new Forms.ToolStripSeparator());

        var exit = new Forms.ToolStripMenuItem(loc.Get("Tray_Exit"));
        exit.Click += (_, _) => _actions.Exit();
        _menu.Items.Add(exit);

        // Submenus only take the theme once their items exist.
        DarkMenuRenderer.Apply(_menu);
    }

    internal static string DelayLabel(Localizer loc, int seconds) => seconds switch
    {
        0 => loc.Get("Delay_Off"),
        1 => loc.Get("Delay_SecondOne"),
        _ => loc.Format("Delay_SecondsFull", seconds)
    };

    private void AddPostModeRadio(Forms.ToolStripMenuItem parent, string label, string mode, string current)
    {
        var item = new Forms.ToolStripMenuItem(label) { Checked = AppSettings.NormalizePostCaptureMode(current) == mode };
        item.Click += (_, _) => _actions.SetPostCaptureMode(mode);
        parent.DropDownItems.Add(item);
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
        catch (Exception ex) { AppLog.Warn("Could not load the embedded tray icon; falling back to the executable icon", ex); }

        try
        {
            string? exe = Environment.ProcessPath;
            if (exe is not null) return Drawing.Icon.ExtractAssociatedIcon(exe) ?? Drawing.SystemIcons.Application;
        }
        catch (Exception ex) { AppLog.Warn("Could not load the tray icon from the executable; using the default icon", ex); }
        return Drawing.SystemIcons.Application;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _clickTimer.Stop();
        _clickTimer.Dispose();
        CancelWindowThumbnails();
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
    }
}
