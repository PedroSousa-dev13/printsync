using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace PrintSync.Services;

public sealed class WindowInfo
{
    public IntPtr Handle { get; init; }
    public string Title { get; init; } = "";
    public Rectangle Rect { get; init; }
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

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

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

            var sb = new StringBuilder(titleLen + 1);
            GetWindowText(hWnd, sb, sb.Capacity);
            string title = sb.ToString().Trim();
            if (title.Length == 0) return true;

            result.Add(new WindowInfo { Handle = hWnd, Title = title, Rect = rect });
            return true;
        }, IntPtr.Zero);

        return result;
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

    /// <summary>
    /// Captures a window using PrintWindow (works for occluded windows on modern Windows).
    /// Falls back to a screen crop if PrintWindow fails.
    /// </summary>
    public static Bitmap Capture(WindowInfo window)
    {
        Rectangle rect = window.Rect;
        if (rect.Width < 1 || rect.Height < 1)
            rect = new Rectangle(rect.X, rect.Y, Math.Max(1, rect.Width), Math.Max(1, rect.Height));

        var bmp = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        bool ok;
        using (var g = Graphics.FromImage(bmp))
        {
            IntPtr hdc = g.GetHdc();
            try
            {
                ok = PrintWindow(window.Handle, hdc, 2 /* PW_RENDERFULLCONTENT */);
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
            g.CopyFromScreen(rect.X, rect.Y, 0, 0, new Size(rect.Width, rect.Height), CopyPixelOperation.SourceCopy);
        }
        return fallback;
    }
}
