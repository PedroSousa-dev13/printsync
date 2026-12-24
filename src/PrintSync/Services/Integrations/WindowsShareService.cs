using System.IO;
using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Streams;
using PrintSync.Services.Logging;

namespace PrintSync.Services.Integrations;

/// <summary>
/// Native Windows Share UI (WinRT DataTransferManager) for desktop (Win32/WPF) windows.
/// Uses IDataTransferManagerInterop (IID verified from Windows SDK ShObjIdl_core.h).
/// </summary>
public sealed class WindowsShareService
{
    private static readonly Guid IID_IActivationFactory = new("00000035-0000-0000-C000-000000000046");
    private static readonly Guid IID_IDataTransferManagerInterop = new("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8");
    private static readonly Guid IID_IUnknown = new("00000000-0000-0000-C000-000000000046");

    public static bool IsSupported() => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240);

    /// <summary>
    /// Presents the Windows Share flyout for <paramref name="pngBytes"/>. Returns once the flyout is shown
    /// (not when sharing finishes); the returned task never blocks the caller indefinitely.
    /// </summary>
    public async Task ShareAsync(byte[] pngBytes, string title, CancellationToken ct = default)
    {
        if (!IsSupported()) throw new PlatformNotSupportedException("Windows Share requires Windows 10 or later.");
        string dir = Path.Combine(Path.GetTempPath(), "PrintSync", "Share");
        Directory.CreateDirectory(dir);
        CleanOldTempFiles(dir);
        string tempPath = Path.Combine(dir, $"share-{Guid.NewGuid():N}.png");
        await File.WriteAllBytesAsync(tempPath, pngBytes, ct);

        // Share UI needs a real HWND. Reuse a visible main window, otherwise create a small helper window.
        IntPtr ownerHwnd = ResolveOwnerWindowHandle();
        bool ownsHelper = ownerHwnd == IntPtr.Zero;
        System.Windows.Window? helper = null;
        if (ownsHelper)
        {
            ownerHwnd = CreateOffscreenHelperWindow(out helper);
        }

        DataTransferManager? manager = null;
        IntPtr managerUnknown = IntPtr.Zero;
        var streamRefs = new List<object>(); // keep references alive until sharing completes
        var files = new List<IStorageItem>();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        StorageFile? storageFile = null;

        try
        {
            storageFile = await StorageFile.GetFileFromPathAsync(tempPath).AsTask(ct);
            RandomAccessStreamReference bitmapRef = RandomAccessStreamReference.CreateFromFile(storageFile);
            streamRefs.Add(bitmapRef);
            files.Add(storageFile);

            IntPtr factory = GetActivationFactory("Windows.ApplicationModel.DataTransfer.DataTransferManager");
            try
            {
                int hr = Marshal.QueryInterface(factory, IID_IDataTransferManagerInterop, out IntPtr interopPtr);
                Marshal.ThrowExceptionForHR(hr);
                var interop = (IDataTransferManagerInterop)Marshal.GetObjectForIUnknown(interopPtr);
                try
                {
                    Marshal.ThrowExceptionForHR(interop.GetForWindow(ownerHwnd, IID_IUnknown, out managerUnknown));
                    manager = (DataTransferManager)Marshal.GetObjectForIUnknown(managerUnknown);
                }
                finally
                {
                    Marshal.FinalReleaseComObject(interop);
                    Marshal.Release(interopPtr);
                }
            }
            finally { Marshal.Release(factory); }

            DataTransferManager capturedManager = manager;
            string shareTitle = string.IsNullOrWhiteSpace(title) ? "PrintSync" : title;

            void OnDataRequested(DataTransferManager sender, DataRequestedEventArgs args)
            {
                DataRequest request = args.Request;
                DataRequestDeferral deferral = request.GetDeferral();
                try
                {
                    request.Data.Properties.Title = shareTitle;
                    if (streamRefs.FirstOrDefault() is RandomAccessStreamReference bmpRef)
                        request.Data.SetBitmap(bmpRef);
                    if (files.Count > 0) request.Data.SetStorageItems(files);
                    // ShareCompleted/ShareCanceled live on DataPackage in WinRT (not DataTransferManager).
                    request.Data.ShareCompleted += (_, _) => completion.TrySetResult();
                    request.Data.ShareCanceled += (_, _) => completion.TrySetResult();
                }
                catch (Exception ex) { AppLog.Warn("Windows Share DataRequested fill failed: " + ex.Message); }
                finally { deferral.Complete(); }
            }

            capturedManager.DataRequested += OnDataRequested;
            try
            {
                Marshal.ThrowExceptionForHR(ShowViaInterop(ownerHwnd));
            }
            catch
            {
                capturedManager.DataRequested -= OnDataRequested;
                throw;
            }

            // Release handlers after ShareCompleted/cancel, or after 5 minutes (target app may read the file late).
            _ = Task.Run(async () =>
            {
                using var timeoutCts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                try { await completion.Task.WaitAsync(timeoutCts.Token); }
                catch { /* timeout */ }
                try
                {
                    capturedManager.DataRequested -= OnDataRequested;
                    capturedManager = null!;
                }
                catch { }
                try { if (manager is not null) Marshal.FinalReleaseComObject(manager); } catch { }
            });
        }
        catch
        {
            await CleanupTempAsync(tempPath);
            throw;
        }
        finally
        {
            // Keep helper window alive until ShareCompleted/timeout (handled below).
            if (ownsHelper && helper is not null)
                ScheduleHelperClose(helper, completion.Task);
        }

    }

    private static int ShowViaInterop(IntPtr hwnd)
    {
        IntPtr factory = GetActivationFactory("Windows.ApplicationModel.DataTransfer.DataTransferManager");
        try
        {
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(factory, IID_IDataTransferManagerInterop, out IntPtr p));
            try
            {
                var interop = (IDataTransferManagerInterop)Marshal.GetObjectForIUnknown(p);
                try { return interop.ShowShareUIForWindow(hwnd); }
                finally { Marshal.FinalReleaseComObject(interop); }
            }
            finally { Marshal.Release(p); }
        }
        finally { Marshal.Release(factory); }
    }

    private static async void ScheduleHelperClose(System.Windows.Window helper, Task completion)
    {
        try { await Task.WhenAny(completion, Task.Delay(TimeSpan.FromMinutes(5))); }
        catch { }
        try
        {
            if (helper.Dispatcher.CheckAccess()) helper.Close();
            else await helper.Dispatcher.InvokeAsync(helper.Close);
        }
        catch { }
    }

    public static IntPtr ResolveOwnerWindowHandle()
    {
        var main = System.Windows.Application.Current?.MainWindow;
        if (main is { IsVisible: true } m)
        {
            IntPtr h = new System.Windows.Interop.WindowInteropHelper(m).Handle;
            if (h != IntPtr.Zero) return h;
        }
        return IntPtr.Zero;
    }

    public static IntPtr CreateOffscreenHelperWindow(out System.Windows.Window? window)
    {
        window = new System.Windows.Window
        {
            Width = 1,
            Height = 1,
            WindowStyle = System.Windows.WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
            Opacity = 0.01,
            Left = -10000,
            Top = -10000,
            Title = "PrintSync Share"
        };
        window.Show();
        IntPtr h = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        return h;
    }

    public static void CleanOldTempFiles(string dir, int maxAgeHours = 24)
    {
        try
        {
            DateTime cutoff = DateTime.UtcNow.AddHours(-maxAgeHours);
            foreach (string file in Directory.GetFiles(dir, "*.png"))
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff)
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
        catch { }
    }

    private static async Task CleanupTempAsync(string path)
    {
        try { await Task.Delay(5000); if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static IntPtr GetActivationFactory(string className)
    {
        IntPtr hstr = IntPtr.Zero;
        try
        {
            WindowsCreateString(className, (uint)className.Length, out hstr);
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(hstr, IID_IActivationFactory, out IntPtr factory));
            return factory;
        }
        finally
        {
            if (hstr != IntPtr.Zero) WindowsDeleteString(hstr);
        }
    }

    [DllImport("api-ms-win-core-winrt-string-l1-1-0.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string sourceString, uint length, out IntPtr hstring);

    [DllImport("api-ms-win-core-winrt-string-l1-1-0.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, Guid iid, out IntPtr factory);

    [ComImport, Guid("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDataTransferManagerInterop
    {
        [PreserveSig] int GetForWindow(IntPtr appWindow, Guid riid, out IntPtr dataTransferManager);
        [PreserveSig] int ShowShareUIForWindow(IntPtr appWindow);
    }
}
