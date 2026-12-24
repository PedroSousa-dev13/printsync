using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using PrintSync.Services.Capture;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace PrintSync.Services;

/// <summary>DataObject that tracks temporary streams/bitmaps so they can be disposed after OLE copy completes.</summary>
public sealed class ClipboardImageDataObject : Forms.DataObject
{
    private readonly List<IDisposable> _owned = new();

    internal void Track(IDisposable resource) => _owned.Add(resource);

    public void DisposeResources()
    {
        foreach (IDisposable d in _owned)
        {
            try { d.Dispose(); } catch { }
        }
        _owned.Clear();
    }
}

/// <summary>
/// Clipboard multi-format writer (PNG stream + DIB/Bitmap + CF_HTML) with anti-lock retries.
/// Must run on an STA thread: public async helpers automatically marshal to WPF's STA Dispatcher
/// (or a dedicated STA thread) when invoked from MTA code.
/// </summary>
public static class ClipboardHelper
{
    private const int MaxAttempts = 8;
    private const int RetryDelayMs = 40;

    /// <summary>Builds the multi-format DataObject without touching the OS clipboard (unit-testable).</summary>
    public static Forms.DataObject BuildImageDataObject(byte[] pngBytes, IEnumerable<string>? formats = null)
    {
        if (pngBytes is null || pngBytes.Length == 0) throw new ArgumentException("PNG bytes required.", nameof(pngBytes));
        var formatsList = AppSettings.NormalizeClipboardFormats(formats);
        var dataObject = new ClipboardImageDataObject();

        foreach (string fmt in formatsList)
        {
            switch (fmt)
            {
                case "PNG":
                {
                    var ms = new MemoryStream(pngBytes, writable: false);
                    dataObject.Track(ms);
                    dataObject.SetData("PNG", true, ms);
                    break;
                }
                case "DIB":
                {
                    using (var input = new MemoryStream(pngBytes, writable: false))
                    using (var temp = new Drawing.Bitmap(input))
                    {
                        // Independent copy detached from the MemoryStream lifetime; preserves 32bpp alpha.
                        var bmp = new Drawing.Bitmap(temp.Width, temp.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        using (var g = Drawing.Graphics.FromImage(bmp))
                        {
                            g.DrawImageUnscaled(temp, 0, 0);
                        }
                        dataObject.Track(bmp);
                        dataObject.SetData(Forms.DataFormats.Bitmap, true, bmp);
                    }
                    break;
                }
                case "HTML":
                    dataObject.SetData(Forms.DataFormats.Html, true, ClipboardHtmlBuilder.BuildImageFragment(pngBytes));
                    break;
                case "HTMLDATAURL":
                {
                    string fragment = ClipboardHtmlBuilder.BuildImageFragment(pngBytes);
                    dataObject.SetData("HTMLDATAURL", true, fragment);
                    dataObject.SetData(Forms.DataFormats.Html, true, fragment);
                    break;
                }
            }
        }

        return dataObject;
    }

    public static void ReleasePayloadResources(Forms.DataObject dataObject)
    {
        if (dataObject is ClipboardImageDataObject owned) owned.DisposeResources();
    }

    public static async Task<bool> CopyImageAsync(byte[] pngBytes, IEnumerable<string>? formats = null, CancellationToken ct = default)
    {
        return await RunOnStaAsync(() =>
        {
            var dataObject = BuildImageDataObject(pngBytes, formats);
            try
            {
                return SetDataObjectWithRetry(() => Forms.Clipboard.SetDataObject(dataObject, copy: true), ct);
            }
            finally
            {
                ReleasePayloadResources(dataObject);
            }
        }).ConfigureAwait(false);
    }

    public static async Task<bool> CopyTextAsync(string text, CancellationToken ct = default)
    {
        if (text is null) text = "";
        return await RunOnStaAsync(() =>
        {
            // WinForms Clipboard.SetText throws on empty text; copy an empty string via DataObject instead.
            if (text.Length == 0)
            {
                var obj = new Forms.DataObject();
                obj.SetData(Forms.DataFormats.UnicodeText, true, "");
                return SetDataObjectWithRetry(() => Forms.Clipboard.SetDataObject(obj, copy: true), ct);
            }
            return SetDataObjectWithRetry(() => Forms.Clipboard.SetText(text, Forms.TextDataFormat.UnicodeText), ct);
        }).ConfigureAwait(false);
    }

    public static async Task<byte[]?> TryGetImageAsync(CancellationToken ct = default)
    {
        return await RunOnStaAsync(() =>
            ClipboardReaderService.TryReadImagePngAsync().GetAwaiter().GetResult()).ConfigureAwait(false);
    }

    private static bool SetDataObjectWithRetry(Action setAction, CancellationToken ct)
    {
        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                setAction();
                return true;
            }
            catch (Exception ex) when (IsClipboardBusyException(ex))
            {
                if (attempt == MaxAttempts - 1) return false;
                Thread.Sleep(RetryDelayMs); // Synchronous retry loop runs inside the STA action.
            }
        }
        return false;
    }

    private static bool IsClipboardBusyException(Exception ex) =>
        ex is ExternalException or IOException or COMException;

    /// <summary>Runs a function on an STA thread (current thread if STA, WPF Dispatcher if present, else a dedicated STA thread).</summary>
    public static async Task<T> RunOnStaAsync<T>(Func<T> func)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            return func();

        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.HasShutdownStarted)
            return await dispatcher.InvokeAsync(func).Task.ConfigureAwait(false);

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { tcs.SetResult(func()); }
            catch (Exception ex) { tcs.SetException(ex); }
        }) { IsBackground = true, Name = "PrintSync-ClipboardSTA" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return await tcs.Task.ConfigureAwait(false);
    }
}
