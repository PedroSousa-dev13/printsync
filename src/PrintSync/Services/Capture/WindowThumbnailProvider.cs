using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace PrintSync.Services.Capture;

/// <summary>
/// Background window thumbnail loader with a 3-second per-HWND cache, max 2 concurrent captures,
/// skipping minimized windows. Caches immutable PNG bytes so each menu owns disposable Image instances.
/// </summary>
public static class WindowThumbnailProvider
{
    private const int MaxConcurrent = 2;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(3);
    private static readonly SemaphoreSlim Gate = new(MaxConcurrent, MaxConcurrent);
    private static readonly ConcurrentDictionary<IntPtr, (byte[] Png, DateTime TimestampUtc)> Cache = new();

    public static async Task PopulateThumbnailsAsync(
        System.Windows.Forms.ToolStripDropDown menu,
        IEnumerable<System.Windows.Forms.ToolStripMenuItem> items,
        IEnumerable<WindowInfo> windows,
        CancellationToken cancellationToken,
        SynchronizationContext uiContext)
    {
        var pairs = items.Zip(windows, (item, win) => (item, win)).Take(12).ToList();

        // 1) Immediate small icons for instant feedback (before any background capture).
        foreach ((var item, var win) in pairs)
        {
            if (cancellationToken.IsCancellationRequested || item.IsDisposed) continue;
            try
            {
                using var iconBmp = WindowIconHelper.GetSmallIconBitmap(win.Handle);
                if (iconBmp is not null && !item.IsDisposed)
                    item.Image = new Bitmap(iconBmp);
            }
            catch { }
        }

        // 2) Background thumbnails for non-minimized windows (bounded concurrency).
        var tasks = pairs
            .Where(p => !p.win.IsMinimized && !WindowCapture.IsWindowMinimized(p.win.Handle))
            .Select(async pair =>
            {
                await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    byte[]? png = await GetThumbnailPngAsync(pair.win).ConfigureAwait(false);
                    if (png is null || cancellationToken.IsCancellationRequested || menu.IsDisposed) return;

                    uiContext.Post(_ =>
                    {
                        if (cancellationToken.IsCancellationRequested || menu.IsDisposed || pair.item.IsDisposed) return;
                        try
                        {
                            var oldImage = pair.item.Image;
                            pair.item.Image = CreateImageFromPng(png);
                            oldImage?.Dispose();
                        }
                        catch { }
                    }, null);
                }
                finally
                {
                    Gate.Release();
                }
            });

        try { await Task.WhenAll(tasks).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
    }

    /// <summary>Disposes all Image instances attached to items on menu close (owned by the menu only).</summary>
    public static void DisposeItemImages(IEnumerable<System.Windows.Forms.ToolStripMenuItem> items)
    {
        foreach (var item in items)
        {
            try
            {
                if (item.IsDisposed) continue;
                var img = item.Image;
                item.Image = null;
                img?.Dispose();
            }
            catch { }
        }
    }

    private static async Task<byte[]?> GetThumbnailPngAsync(WindowInfo window)
    {
        try
        {
            DateTime now = DateTime.UtcNow;
            if (Cache.TryGetValue(window.Handle, out var entry) && now - entry.TimestampUtc < CacheTtl)
                return entry.Png;

            byte[] png = await Task.Run(() =>
            {
                using Bitmap full = WindowCapture.Capture(window, null);
                int w = Math.Min(128, Math.Max(1, full.Width));
                int h = Math.Max(1, (int)Math.Round(full.Height * (w / (double)Math.Max(1, full.Width))));
                using var thumb = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(thumb))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.DrawImage(full, 0, 0, w, h);
                }
                using var ms = new MemoryStream();
                thumb.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }).ConfigureAwait(false);

            Cache[window.Handle] = (png, now);
            return png;
        }
        catch
        {
            return null;
        }
    }

    private static Bitmap CreateImageFromPng(byte[] png)
    {
        using var ms = new MemoryStream(png);
        using var temp = Image.FromStream(ms);
        return new Bitmap(temp);
    }

    public static void ClearCache()
    {
        Cache.Clear();
    }

    private static class WindowIconHelper
    {
        private const int WmGetIcon = 0x007F;
        private const int IconSmall2 = 2;
        private const uint SmtoAbortIfHung = 0x0002;

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessageTimeout(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

        public static Bitmap? GetSmallIconBitmap(IntPtr hwnd)
        {
            // SendMessageTimeout returns non-zero on success and places the icon handle in lpdwResult.
            IntPtr ok = SendMessageTimeout(hwnd, WmGetIcon, new IntPtr(IconSmall2), IntPtr.Zero, SmtoAbortIfHung, 150, out IntPtr hIcon);
            if (ok == IntPtr.Zero || hIcon == IntPtr.Zero) return null;

            // Handle is owned by the window (WM_GETICON): clone into a managed Icon and dispose the clone only.
            using var icon = Icon.FromHandle(hIcon);
            return icon.ToBitmap();
        }
    }
}
