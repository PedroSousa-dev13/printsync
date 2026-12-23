using System.Drawing;

namespace PrintSync.Services.Capture;

public enum ScreenPreset { All, Primary, Monitor, LeftHalf, RightHalf, TopHalf, BottomHalf }

/// <summary>Pure geometry for full-screen presets (all monitors, specific monitor, halves of virtual desktop).</summary>
public static class ScreenPresetCalculator
{
    public static Rectangle Compute(
        ScreenPreset preset,
        IReadOnlyList<MonitorInfo> monitors,
        Rectangle virtualBounds,
        int monitorIndex = 0)
    {
        if (monitors is null || monitors.Count == 0) return ClampSize(virtualBounds);

        Rectangle union = GetUnion(monitors, virtualBounds);
        MonitorInfo primary = monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];

        switch (preset)
        {
            case ScreenPreset.All:
                return ClampSize(union);

            case ScreenPreset.Primary:
                return ClampSize(primary.Bounds.Width > 0 ? primary.Bounds : union);

            case ScreenPreset.Monitor:
            {
                int idx = monitors.Count == 1 ? 0 : Math.Clamp(monitorIndex, 0, monitors.Count - 1);
                return ClampSize(monitors[idx].Bounds);
            }

            case ScreenPreset.LeftHalf:
                return new Rectangle(union.Left, union.Top, Math.Max(1, union.Width / 2), union.Height);

            case ScreenPreset.RightHalf:
            {
                int w = Math.Max(1, union.Width - union.Width / 2);
                return new Rectangle(union.Right - w, union.Top, w, union.Height);
            }

            case ScreenPreset.TopHalf:
                return new Rectangle(union.Left, union.Top, union.Width, Math.Max(1, union.Height / 2));

            case ScreenPreset.BottomHalf:
            {
                int h = Math.Max(1, union.Height - union.Height / 2);
                return new Rectangle(union.Left, union.Bottom - h, union.Width, h);
            }

            default:
                return ClampSize(union);
        }
    }

    public static Rectangle GetUnion(IReadOnlyList<MonitorInfo> monitors, Rectangle fallback)
    {
        if (monitors.Count == 0) return ClampSize(fallback);
        int left = monitors.Min(m => m.Bounds.Left);
        int top = monitors.Min(m => m.Bounds.Top);
        int right = monitors.Max(m => m.Bounds.Right);
        int bottom = monitors.Max(m => m.Bounds.Bottom);
        return Rectangle.FromLTRB(left, top, right, bottom);
    }

    private static Rectangle ClampSize(Rectangle r) =>
        new(r.X, r.Y, Math.Max(1, r.Width), Math.Max(1, r.Height));
}
