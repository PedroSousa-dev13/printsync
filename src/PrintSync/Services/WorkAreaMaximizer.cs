using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace PrintSync.Services;

/// <summary>
/// Keeps borderless (WindowStyle=None) windows inside the monitor work area when maximized.
/// Without this Windows maximizes them past the screen edges and underneath the taskbar,
/// which hides the status bar.
/// </summary>
public static class WorkAreaMaximizer
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const uint MonitorDefaultToNearest = 2;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    /// <summary>Call once the window handle exists (OnSourceInitialized or later).</summary>
    public static void Attach(Window window)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);

        // A window declared as Maximized in XAML can be sized before the hook above exists.
        window.Loaded += (_, _) => FitIfMaximized(window, hwnd);
        window.StateChanged += (_, _) => FitIfMaximized(window, hwnd);
    }

    /// <summary>Keep fixed dialog headers and footers in reach, including on scaled displays.</summary>
    internal static void ConstrainDialog(Window window)
    {
        window.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (!TryGetMonitor(handle, out NativeMonitorInfo info)) return;
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window);
            double width = Math.Max(1, (info.Work.Right - info.Work.Left) / dpi.DpiScaleX - 24);
            double height = Math.Max(1, (info.Work.Bottom - info.Work.Top) / dpi.DpiScaleY - 24);
            window.MinWidth = Math.Min(width, window.MinWidth);
            window.MinHeight = Math.Min(height, window.MinHeight);
            window.MaxWidth = Math.Min(width, window.MaxWidth);
            window.MaxHeight = Math.Min(height, window.MaxHeight);
        };
    }

    /// <summary>Maximized bounds relative to the monitor origin, as WM_GETMINMAXINFO expects them.</summary>
    internal static (int X, int Y, int Width, int Height) MaximizedBounds(NativeRect monitor, NativeRect work) =>
        (work.Left - monitor.Left, work.Top - monitor.Top, work.Right - work.Left, work.Bottom - work.Top);

    private static void FitIfMaximized(Window window, IntPtr hwnd)
    {
        if (window.WindowState != WindowState.Maximized || !TryGetMonitor(hwnd, out NativeMonitorInfo info)) return;
        NativeRect work = info.Work;
        if (GetWindowRect(hwnd, out NativeRect current) && current == work) return;
        SetWindowPos(hwnd, IntPtr.Zero, work.Left, work.Top, work.Right - work.Left, work.Bottom - work.Top,
            SwpNoZOrder | SwpNoActivate);
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Not marked as handled: WPF still has to apply MinWidth/MinHeight to the same structure.
        if (msg == WmGetMinMaxInfo && TryGetMonitor(hwnd, out NativeMonitorInfo info))
        {
            MinMaxInfo limits = Marshal.PtrToStructure<MinMaxInfo>(lParam);
            var (x, y, width, height) = MaximizedBounds(info.Monitor, info.Work);
            limits.MaxPosition = new NativePoint { X = x, Y = y };
            limits.MaxSize = new NativePoint { X = width, Y = height };
            Marshal.StructureToPtr(limits, lParam, false);
        }
        return IntPtr.Zero;
    }

    private static bool TryGetMonitor(IntPtr hwnd, out NativeMonitorInfo info)
    {
        info = new NativeMonitorInfo { Size = Marshal.SizeOf<NativeMonitorInfo>() };
        IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        return monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal record struct NativeRect(int Left, int Top, int Right, int Bottom);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref NativeMonitorInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
