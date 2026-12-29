using System.Runtime.InteropServices;
using PrintSync.Services.Localization;

namespace PrintSync.Services.Integrations.Com;

/// <summary>Late-binding Office COM application factory (no PIAs bundled).</summary>
public static class ComAppFactory
{
    [DllImport("oleaut32.dll", ExactSpelling = true, PreserveSig = false)]
    private static extern void GetActiveObject(ref Guid rclsid, IntPtr pvReserved,
        [MarshalAs(UnmanagedType.IUnknown)] out object ppvk);

    public static bool IsProgIdAvailable(string progId)
    {
        if (string.IsNullOrWhiteSpace(progId)) return false;
        try { return Type.GetTypeFromProgID(progId, throwOnError: false) is not null; }
        catch { return false; }
    }

    /// <summary>Attaches to a running Office instance first, otherwise starts a new visible one.</summary>
    public static object GetOrCreate(string progId, bool makeVisible = true)
    {
        Type? type = Type.GetTypeFromProgID(progId, throwOnError: false)
            ?? throw new InvalidOperationException(Localizer.Instance.Format("Error_OfficeAppNotInstalled", progId));
        object app;
        try
        {
            Guid clsid = type.GUID;
            GetActiveObject(ref clsid, IntPtr.Zero, out object running);
            app = running;
        }
        catch (COMException) { app = Activator.CreateInstance(type)!; }
        if (makeVisible)
        {
            try { dynamic d = app; d.Visible = true; } catch { /* Outlook.Application has no Visible */ }
        }
        return app;
    }
}
