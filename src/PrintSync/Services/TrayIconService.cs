using PrintSync.Services.Localization;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace PrintSync.Services;

/// <summary>
/// System tray icon and context menu. The menu is rebuilt every time it opens so the
/// window list, delay radios and settings are always current.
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
    private bool _balloonShown;

    public TrayIconService(
        Action show,
        Action region,
        Action fullscreen,
        Action pickWindow,
        Action<WindowInfo> captureWindow,
        Func<int> getDelay,
        Action<int> setDelay,
        Action openSettings,
        Action exit)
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

        _menu = new Forms.ContextMenuStrip();
        DarkMenuRenderer.Apply(_menu);
        _menu.Opening += (_, _) => BuildMenu();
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
        _menu.Items.Clear();
        var loc = Localizer.Instance;
        string pickText = loc.Get("Menu_PickWindow");

        var region = new Forms.ToolStripMenuItem(loc.Get("Tray_CaptureRegion")) { Font = new Drawing.Font(_menu.Font, Drawing.FontStyle.Bold) };
        region.Click += (_, _) => _region();
        _menu.Items.Add(region);

        var full = new Forms.ToolStripMenuItem(loc.Get("Tray_CaptureFull"));
        full.Click += (_, _) => _fullscreen();
        _menu.Items.Add(full);

        var windowMenu = new Forms.ToolStripMenuItem(loc.Get("Tray_CaptureWindow"));
        var pick = new Forms.ToolStripMenuItem(pickText);
        pick.Click += (_, _) => _pickWindow();
        windowMenu.DropDownItems.Add(pick);
        windowMenu.DropDownItems.Add(new Forms.ToolStripSeparator());

        List<WindowInfo> windows;
        try
        {
            windows = WindowCapture.GetWindows();
        }
        catch
        {
            windows = [];
        }

        if (windows.Count == 0)
        {
            windowMenu.DropDownItems.Add(new Forms.ToolStripMenuItem(loc.Get("Menu_NoWindows")) { Enabled = false });
        }
        else
        {
            foreach (var window in windows.Take(30))
            {
                var item = new Forms.ToolStripMenuItem(Shorten(window.Title, 56));
                item.Click += (_, _) => _captureWindow(window);
                windowMenu.DropDownItems.Add(item);
            }
        }
        _menu.Items.Add(windowMenu);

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

        var settings = new Forms.ToolStripMenuItem(loc.Get("Tray_Settings"));
        settings.Click += (_, _) => _openSettings();
        _menu.Items.Add(settings);

        _menu.Items.Add(new Forms.ToolStripSeparator());

        var show = new Forms.ToolStripMenuItem(loc.Get("Tray_Show"));
        show.Click += (_, _) => _show();
        _menu.Items.Add(show);

        var exit = new Forms.ToolStripMenuItem(loc.Get("Tray_Exit"));
        exit.Click += (_, _) => _exit();
        _menu.Items.Add(exit);
    }

    private static string Shorten(string text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return Localizer.Instance.Get("Window_Untitled");
        text = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return text.Length <= max ? text : text[..(max - 1)] + "…";
    }

    /// <summary>Loads the bundled multi-resolution icon from application resources, with a fallback.</summary>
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
        catch
        {
            // Fall back to the executable icon below.
        }

        try
        {
            string? exe = Environment.ProcessPath;
            if (exe is not null) return Drawing.Icon.ExtractAssociatedIcon(exe) ?? Drawing.SystemIcons.Application;
        }
        catch
        {
            // Last-resort fallback.
        }
        return Drawing.SystemIcons.Application;
    }

    private bool _disposed;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
    }
}
