using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using PrintSync.Services.Capture;

namespace PrintSync.Services;

public sealed class WindowInfo
{
    public IntPtr Handle { get; init; }
    public string Title { get; init; } = "";
    public Rectangle Rect { get; init; }
    public int ProcessId { get; init; }
    public string ProcessName { get; init; } = "";
    public bool IsMinimized { get; init; }
    public override string ToString() => Title;
}

/// <summary>Win32 helpers for enumerating top-level windows and capturing a single window.</summary>
public static class WindowCapture
{
    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExAppWindow = 0x00040000L;
    private const int DwmwaExtendedFrameBounds = 9;
    private const int DwmwaCloaked = 14;

    private static readonly ConcurrentDictionary<uint, string> ProcessNameCache = new();

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect lpRect);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out Rect pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    public static int VirtualScreenX => GetSystemMetrics(76);
    public static int VirtualScreenY => GetSystemMetrics(77);
    public static int VirtualScreenWidth => Math.Max(1, GetSystemMetrics(78));
    public static int VirtualScreenHeight => Math.Max(1, GetSystemMetrics(79));

    public static bool IsWindowMinimized(IntPtr hWnd) => hWnd != IntPtr.Zero && IsIconic(hWnd);

    /// <summary>True when the handle still refers to an existing top-level window.</summary>
    public static bool IsWindowAlive(IntPtr hWnd) => hWnd != IntPtr.Zero && IsWindow(hWnd);

    /// <summary>Returns visible top-level windows in z-order (topmost first).</summary>
    public static List<WindowInfo> GetWindows()
    {
        var result = new List<WindowInfo>();
        uint ownPid = (uint)Environment.ProcessId;

        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd)) return true;

            int titleLen = GetWindowTextLength(hWnd);
            if (titleLen == 0) return true;

            GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == ownPid) return true;

            if (DwmGetWindowAttribute(hWnd, DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            long exStyle = GetWindowLongPtr(hWnd, GwlExStyle).ToInt64();
            if ((exStyle & WsExToolWindow) != 0 && (exStyle & WsExAppWindow) == 0)
                return true;

            Rectangle rect = GetBounds(hWnd);
            if (rect.Width < 80 || rect.Height < 40) return true;

            string title = ReadTitle(hWnd, titleLen);
            if (title.Length == 0) return true;

            result.Add(CreateWindowInfo(hWnd, title, rect, pid));
            return true;
        }, IntPtr.Zero);

        return result;
    }

    /// <summary>
    /// Builds a WindowInfo directly from an HWND without applying the 80x40 or title-length filters
    /// of GetWindows() (needed for ActiveWindow capture). Ignores invisible or zero-sized windows.
    /// </summary>
    public static WindowInfo? GetWindowInfo(IntPtr hWnd, bool ignoreOwnProcess = true)
    {
        if (hWnd == IntPtr.Zero || !IsWindow(hWnd) || !IsWindowVisible(hWnd)) return null;
        if (DwmGetWindowAttribute(hWnd, DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            return null;

        GetWindowThreadProcessId(hWnd, out uint pid);
        if (ignoreOwnProcess && pid == (uint)Environment.ProcessId) return null;

        Rectangle rect = GetBounds(hWnd);
        if (rect.Width < 1 || rect.Height < 1) return null;

        string title = ReadTitle(hWnd, GetWindowTextLength(hWnd));
        if (title.Length == 0) title = ResolveProcessName(pid) is { Length: > 0 } pn ? pn : LocalizedUntitled();
        return CreateWindowInfo(hWnd, title, rect, pid);
    }

    /// <summary>Returns the current foreground window (excluding PrintSync itself), or null.</summary>
    public static WindowInfo? GetActiveWindowInfo()
    {
        IntPtr hwnd = GetForegroundWindow();
        return GetWindowInfo(hwnd, ignoreOwnProcess: true);
    }

    /// <summary>
    /// Captures the foreground window's Title and ProcessName BEFORE PrintSync hides itself (M12 {title}/{app} tokens).
    /// Ignores PrintSync's own windows/process so capturing from our MainWindow never embeds "PrintSync" as title.
    /// </summary>
    public static (string Title, string AppName) GetForegroundTitleAndApp()
    {
        try
        {
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return ("", "");
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == (uint)Environment.ProcessId) return ("", "");
            string title = ReadTitle(hwnd, GetWindowTextLength(hwnd));
            return (title, ResolveProcessName(pid));
        }
        catch
        {
            return ("", "");
        }
    }

    private static string LocalizedUntitled() => Localization.Localizer.Instance.Get("Window_Untitled");

    private static WindowInfo CreateWindowInfo(IntPtr hWnd, string title, Rectangle rect, uint pid) => new()
    {
        Handle = hWnd,
        Title = title,
        Rect = rect,
        ProcessId = (int)pid,
        ProcessName = ResolveProcessName(pid),
        IsMinimized = IsIconic(hWnd)
    };

    private static string ReadTitle(IntPtr hWnd, int titleLen)
    {
        if (titleLen <= 0) return "";
        var sb = new StringBuilder(Math.Max(256, titleLen + 1));
        GetWindowText(hWnd, sb, sb.Capacity);
        return sb.ToString().Trim();
    }

    public static string ResolveProcessName(uint pid)
    {
        if (pid == 0) return "";
        if (ProcessNameCache.TryGetValue(pid, out string? cached)) return cached;

        string name = "";
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            name = WindowCaptureRules.StripExeExtension(proc.ProcessName);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException or SystemException)
        {
            // Process exited or protected: leave empty (rules simply won't match).
        }
        ProcessNameCache[pid] = name;
        return name;
    }

    public static Rectangle GetBounds(IntPtr hWnd)
    {
        if (DwmGetWindowAttribute(hWnd, DwmwaExtendedFrameBounds, out Rect r, Marshal.SizeOf<Rect>()) == 0
            && r.Right > r.Left && r.Bottom > r.Top)
        {
            return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
        }
        if (GetWindowRect(hWnd, out Rect wr))
            return Rectangle.FromLTRB(wr.Left, wr.Top, wr.Right, wr.Bottom);
        return Rectangle.Empty;
    }

    /// <summary>Pure helper: screen rectangle represented after applying border crop margins to a window.</summary>
    public static Rectangle GetEffectiveScreenRect(Rectangle windowRect, AppSettings? settings)
    {
        if (settings is null) return windowRect;
        Rectangle inner = RoundedCornerMask.ComputeCropRect(
            Math.Max(1, windowRect.Width), Math.Max(1, windowRect.Height),
            settings.WindowCropLeft, settings.WindowCropTop, settings.WindowCropRight, settings.WindowCropBottom);
        return new Rectangle(windowRect.X + inner.X, windowRect.Y + inner.Y, inner.Width, inner.Height);
    }

    /// <summary>
    /// Captures a window honoring WindowCaptureMode ("auto", "screen" = as displayed, "printwindow"),
    /// per-process WindowCaptureRules, border crop, optional transparent rounded corners and optional cursor.
    /// </summary>
    public static Bitmap Capture(WindowInfo window, AppSettings? settings = null)
    {
        Rectangle rect = GetBounds(window.Handle);
        if (rect.Width < 1 || rect.Height < 1) rect = window.Rect;
        rect = new Rectangle(rect.X, rect.Y, Math.Max(1, rect.Width), Math.Max(1, rect.Height));

        string mode = AppSettings.NormalizeWindowCaptureMode(settings?.WindowCaptureMode);
        bool transparentCorners = settings?.WindowTransparentCorners ?? false;

        if (settings is not null)
        {
            WindowCaptureRule? rule = WindowCaptureRules.FindRule(settings.WindowCaptureRules, window.ProcessName);
            if (rule is not null)
            {
                string overrideMode = WindowCaptureRules.NormalizeModeOverride(rule.ModeOverride);
                if (overrideMode == WindowCaptureRules.ModeScreen) mode = "screen";
                else if (overrideMode == WindowCaptureRules.ModePrintWindow) mode = "printwindow";
                if (rule.RemoveCorners.HasValue) transparentCorners = rule.RemoveCorners.Value;
            }
        }

        Bitmap raw = CaptureRaw(window.Handle, rect, mode);
        Bitmap cropped = raw;
        if (settings is not null &&
            (settings.WindowCropLeft > 0 || settings.WindowCropTop > 0 || settings.WindowCropRight > 0 || settings.WindowCropBottom > 0))
        {
            cropped = RoundedCornerMask.CropMargins(raw, settings.WindowCropLeft, settings.WindowCropTop, settings.WindowCropRight, settings.WindowCropBottom);
            raw.Dispose();
        }

        if (transparentCorners && settings is not null)
        {
            Bitmap rounded = RoundedCornerMask.Apply(
                cropped, settings.WindowCornerRadiusPx, (CornerMask)settings.WindowCornerMaskFlags);
            cropped.Dispose();
            cropped = rounded;
        }

        if (settings?.CaptureMousepointer == true)
        {
            Rectangle effectiveRect = GetEffectiveScreenRect(rect, settings);
            CursorCapture.DrawCursorOnBitmap(cropped, effectiveRect);
        }

        return cropped;
    }

    private static Bitmap CaptureRaw(IntPtr hwnd, Rectangle rect, string normalizedMode)
    {
        if (normalizedMode == "screen")
            return ScreenCapture.CaptureRegion(rect.X, rect.Y, rect.Width, rect.Height);

        var bmp = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        bool ok;
        using (var g = Graphics.FromImage(bmp))
        {
            IntPtr hdc = g.GetHdc();
            try
            {
                ok = hwnd != IntPtr.Zero && PrintWindow(hwnd, hdc, 2 /* PW_RENDERFULLCONTENT */);
            }
            finally
            {
                g.ReleaseHdc(hdc);
            }
        }

        if (ok) return bmp;

        bmp.Dispose();
        var fallback = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(fallback))
        {
            g.Clear(Color.Transparent);
            g.CopyFromScreen(rect.X, rect.Y, 0, 0, new Size(rect.Width, rect.Height), CopyPixelOperation.SourceCopy);
        }
        return fallback;
    }
}
