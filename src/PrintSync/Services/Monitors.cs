using System.Drawing;
using System.Runtime.InteropServices;

namespace PrintSync.Services;

public sealed record MonitorInfo(
    int Index,
    string DeviceName,
    string DisplayName,
    Rectangle Bounds,
    Rectangle WorkArea,
    bool IsPrimary,
    double DpiScale);

/// <summary>Enumerates physical/logical monitors with physical-pixel bounds, work areas and DPI scale.</summary>
public static class Monitors
{
    private const int MonitorInfoFPrimary = 1;

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref NativeRect lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfoEx lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int cbSize;
        public NativeRect rcMonitor;
        public NativeRect rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    public static List<MonitorInfo> GetMonitors()
    {
        var raw = new List<(string Device, Rectangle Bounds, Rectangle Work, bool Primary, double Scale)>();

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr _, ref NativeRect _, IntPtr _) =>
        {
            var info = new MonitorInfoEx { cbSize = Marshal.SizeOf<MonitorInfoEx>() };
            if (GetMonitorInfo(hMonitor, ref info))
            {
                double scale = 1.0;
                try
                {
                    if (GetDpiForMonitor(hMonitor, 0 /* MDT_EFFECTIVE_DPI */, out uint dx, out _) == 0 && dx > 0)
                        scale = dx / 96.0;
                }
                catch
                {
                    // Older systems or non-standard display drivers: fall back to 1.0.
                }
                raw.Add((
                    info.szDevice ?? "",
                    Rectangle.FromLTRB(info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Right, info.rcMonitor.Bottom),
                    Rectangle.FromLTRB(info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom),
                    (info.dwFlags & MonitorInfoFPrimary) != 0,
                    scale));
            }
            return true;
        }, IntPtr.Zero);

        if (raw.Count == 0)
        {
            var fallback = new Rectangle(0, 0, WindowCapture.VirtualScreenWidth, WindowCapture.VirtualScreenHeight);
            double sysScale = GetFallbackSystemScale();
            return new List<MonitorInfo> { new(0, "\\\\.\\DISPLAY1", "Monitor 1", fallback, fallback, true, sysScale) };
        }

        // Left-to-right, then top-to-bottom so "Monitor 1" is deterministic.
        var ordered = raw.OrderBy(r => r.Bounds.X).ThenBy(r => r.Bounds.Y).ToList();
        var result = new List<MonitorInfo>(ordered.Count);
        for (int i = 0; i < ordered.Count; i++)
        {
            var m = ordered[i];
            string label = $"{m.Bounds.Width}×{m.Bounds.Height}" + (m.Primary ? " ★" : "");
            result.Add(new MonitorInfo(i, m.Device, $"Monitor {i + 1} ({label})", m.Bounds, m.Work, m.Primary, m.Scale));
        }
        return result;
    }

    public static Rectangle GetVirtualBounds(IReadOnlyList<MonitorInfo>? monitors = null)
    {
        monitors ??= GetMonitors();
        if (monitors.Count == 0)
            return new Rectangle(WindowCapture.VirtualScreenX, WindowCapture.VirtualScreenY, WindowCapture.VirtualScreenWidth, WindowCapture.VirtualScreenHeight);

        int left = monitors.Min(m => m.Bounds.Left);
        int top = monitors.Min(m => m.Bounds.Top);
        int right = monitors.Max(m => m.Bounds.Right);
        int bottom = monitors.Max(m => m.Bounds.Bottom);
        return Rectangle.FromLTRB(left, top, right, bottom);
    }

    /// <summary>Stable signature of monitor topology used to validate saved LastCapturedRegion.</summary>
    public static string ComputeDeviceSignature(IReadOnlyList<MonitorInfo> monitors) =>
        string.Join(";", monitors.Select(m => $"{m.DeviceName}:{m.Bounds.X},{m.Bounds.Y},{m.Bounds.Width}x{m.Bounds.Height}"));

    public static string CurrentDeviceSignature() => ComputeDeviceSignature(GetMonitors());

    private static double GetFallbackSystemScale()
    {
        try { uint dpi = GetDpiForSystem(); return dpi > 0 ? dpi / 96.0 : 1.0; }
        catch { return 1.0; }
    }
}
