using System.Drawing.Drawing2D;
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
        _menu.Opening += (_, _) => BuildMenu();
        _menu.ShowImageMargin = false;

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = CreateIcon(),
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
                "PrintSync is still running",
                "Captures and hotkeys stay available here. Right-click the tray icon to exit.",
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

        var region = new Forms.ToolStripMenuItem("Capture region") { Font = new Drawing.Font(_menu.Font, Drawing.FontStyle.Bold) };
        region.Click += (_, _) => _region();
        _menu.Items.Add(region);

        var full = new Forms.ToolStripMenuItem("Capture full screen");
        full.Click += (_, _) => _fullscreen();
        _menu.Items.Add(full);

        var windowMenu = new Forms.ToolStripMenuItem("Capture window");
        var pick = new Forms.ToolStripMenuItem("Pick a window with the mouse...");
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
            windowMenu.DropDownItems.Add(new Forms.ToolStripMenuItem("(no capturable windows)") { Enabled = false });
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

        var delayMenu = new Forms.ToolStripMenuItem("Delay");
        int currentDelay = _getDelay();
        foreach (int seconds in AppSettings.DelayChoices)
        {
            var item = new Forms.ToolStripMenuItem(seconds == 0 ? "Off" : $"{seconds} seconds")
            {
                Checked = seconds == currentDelay
            };
            int value = seconds;
            item.Click += (_, _) => _setDelay(value);
            delayMenu.DropDownItems.Add(item);
        }
        _menu.Items.Add(delayMenu);

        var settings = new Forms.ToolStripMenuItem("Settings...");
        settings.Click += (_, _) => _openSettings();
        _menu.Items.Add(settings);

        _menu.Items.Add(new Forms.ToolStripSeparator());

        var show = new Forms.ToolStripMenuItem("Show PrintSync");
        show.Click += (_, _) => _show();
        _menu.Items.Add(show);

        var exit = new Forms.ToolStripMenuItem("Exit");
        exit.Click += (_, _) => _exit();
        _menu.Items.Add(exit);
    }

    private static string Shorten(string text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return "(untitled)";
        text = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return text.Length <= max ? text : text[..(max - 1)] + "…";
    }

    /// <summary>Draws a small PrintSync badge at runtime (no external icon asset needed).</summary>
    private static Drawing.Icon CreateIcon()
    {
        using var bmp = new Drawing.Bitmap(32, 32);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(Drawing.Color.Transparent);

            using var path = RoundedRect(new Drawing.RectangleF(1, 1, 30, 30), 8);
            using var fill = new Drawing.SolidBrush(Drawing.Color.FromArgb(232, 216, 166));
            g.FillPath(fill, path);

            using var font = new Drawing.Font("Segoe UI", 11f, Drawing.FontStyle.Bold, Drawing.GraphicsUnit.Pixel);
            using var text = new Drawing.SolidBrush(Drawing.Color.FromArgb(21, 19, 12));
            using var format = new Drawing.StringFormat
            {
                Alignment = Drawing.StringAlignment.Center,
                LineAlignment = Drawing.StringAlignment.Center
            };
            g.DrawString("PS", font, text, new Drawing.RectangleF(0, 1, 32, 32), format);
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var temp = Drawing.Icon.FromHandle(hIcon);
            return (Drawing.Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static GraphicsPath RoundedRect(Drawing.RectangleF rect, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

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
