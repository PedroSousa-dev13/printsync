using System.Drawing;
using System.Runtime.InteropServices;

namespace PrintSync.Services.Capture;

/// <summary>
/// Captures a window repeatedly while scrolling it via WM_MOUSEWHEEL messages (does not steal
/// mouse focus) and stitches the results into one tall image.
/// </summary>
public sealed class ScrollingCaptureService
{
    private const uint WmMouseWheel = 0x020A;
    private const uint SmtoAbortIfHung = 0x0002;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam,
        uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    public async Task<Bitmap> CaptureAsync(WindowInfo window, int maxSteps = 14, CancellationToken cancellationToken = default,
        IProgress<string>? progress = null)
    {
        Bitmap accumulated = WindowCapture.Capture(window);
        try
        {
            // Wheel delta of -720 (6 detents) scrolls roughly most of a page in typical apps.
            int scrollDelta = -Math.Clamp(window.Rect.Height / 2, 120, 720);

            for (int step = 1; step < maxSteps; step++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                SendWheel(window.Handle, scrollDelta, window.Rect);
                await Task.Delay(420, cancellationToken).ConfigureAwait(false);

                using Bitmap next = WindowCapture.Capture(window);
                int? overlap = ScrollingStitcher.FindOverlap(accumulated, next);
                if (overlap is not int ov)
                {
                    progress?.Report("Scrolling capture finished: bottom of page reached.");
                    break;
                }

                int beforeHeight = accumulated.Height;
                Bitmap combined = ScrollingStitcher.Append(accumulated, next, ov);
                accumulated.Dispose();
                accumulated = combined;

                if (accumulated.Height >= ScrollingStitcher.MaxCanvasHeight)
                {
                    progress?.Report("Scrolling capture reached the maximum image height.");
                    break;
                }
                if (accumulated.Height <= beforeHeight + 2) break;
            }

            return accumulated;
        }
        catch
        {
            accumulated.Dispose();
            throw;
        }
    }

    private static void SendWheel(IntPtr hwnd, int delta, Rectangle rect)
    {
        int x = rect.Left + Math.Max(8, rect.Width / 2);
        int y = rect.Top + Math.Max(8, rect.Height / 2);
        IntPtr wParam = new((int)((uint)delta << 16));
        IntPtr lParam = new((y << 16) | (x & 0xFFFF));
        SendMessageTimeout(hwnd, WmMouseWheel, wParam, lParam, SmtoAbortIfHung, 600, out _);
    }
}
