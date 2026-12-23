using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PrintSync.Services;

/// <summary>Snapshot of the Windows "Print screen opens Snipping Tool" setting.</summary>
public sealed record PrintScreenRegistrySnapshot(bool Exists, int Value);

/// <summary>Registry operations behind the Print Screen takeover (replaceable in tests).</summary>
public interface IPrintScreenBackend
{
    PrintScreenRegistrySnapshot Read();
    bool Write(int value);
    bool Restore(PrintScreenRegistrySnapshot snapshot);
    void NotifySystem();
}

/// <summary>
/// Reads/writes HKCU\Control Panel\Keyboard\PrintScreenKeyForSnippingEnabled.
/// Value 1 means Windows opens the Snipping Tool on Print Screen; 0 lets applications
/// register Print Screen themselves.
/// </summary>
public sealed class WindowsPrintScreenBackend : IPrintScreenBackend
{
    private const string KeyboardKeyPath = @"Control Panel\Keyboard";
    private const string ValueName = "PrintScreenKeyForSnippingEnabled";
    private const int HwndBroadcast = 0xFFFF;
    private const int WmSettingChange = 0x001A;
    private const int SmtoAbortIfHung = 0x0002;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, int msg, IntPtr wParam, string lParam, int flags, int timeout, out IntPtr result);

    public PrintScreenRegistrySnapshot Read()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(KeyboardKeyPath, writable: false);
            object? raw = key?.GetValue(ValueName);
            if (raw is int value) return new PrintScreenRegistrySnapshot(true, value);
        }
        catch
        {
            // Unreadable setting is treated as absent; writing will surface any real error.
        }
        return new PrintScreenRegistrySnapshot(false, 0);
    }

    public bool Write(int value)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(KeyboardKeyPath, writable: true)
                                     ?? Registry.CurrentUser.CreateSubKey(KeyboardKeyPath, writable: true);
            if (key is null) return false;
            key.SetValue(ValueName, value, RegistryValueKind.DWord);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool Restore(PrintScreenRegistrySnapshot snapshot)
    {
        try
        {
            if (!snapshot.Exists)
            {
                using RegistryKey? existing = Registry.CurrentUser.OpenSubKey(KeyboardKeyPath, writable: true);
                existing?.DeleteValue(ValueName, throwOnMissingValue: false);
                return true;
            }

            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(KeyboardKeyPath, writable: true)
                                     ?? Registry.CurrentUser.CreateSubKey(KeyboardKeyPath, writable: true);
            if (key is null) return false;
            key.SetValue(ValueName, snapshot.Value, RegistryValueKind.DWord);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void NotifySystem()
    {
        try
        {
            SendMessageTimeout(HwndBroadcast, WmSettingChange, IntPtr.Zero, KeyboardKeyPath,
                SmtoAbortIfHung, 1000, out _);
        }
        catch
        {
            // Best-effort broadcast; the registry value is what matters.
        }
    }
}

/// <summary>
/// Implements "use Print Screen in PrintSync": disables Windows' Snipping Tool shortcut,
/// remembers the original value in <see cref="AppSettings"/> and restores it when the
/// user turns the option off.
/// </summary>
public sealed class PrintScreenService
{
    private readonly IPrintScreenBackend _backend;

    public PrintScreenService(IPrintScreenBackend? backend = null)
    {
        _backend = backend ?? new WindowsPrintScreenBackend();
    }

    /// <summary>
    /// Disables the Windows Snipping Tool intercept. The original registry state is saved
    /// once (a pending backup from a previous run is preserved so it is never overwritten
    /// with the already-disabled value).
    /// </summary>
    public bool Enable(AppSettings settings)
    {
        if (!settings.PrintScreenBackupPending)
        {
            PrintScreenRegistrySnapshot original = _backend.Read();
            settings.PrintScreenOriginalExists = original.Exists;
            settings.PrintScreenOriginalValue = original.Value;
            settings.PrintScreenBackupPending = true;
        }

        if (!_backend.Write(0)) return false;
        _backend.NotifySystem();
        return true;
    }

    /// <summary>Restores the original Windows behaviour saved by <see cref="Enable"/>.</summary>
    public bool Disable(AppSettings settings)
    {
        if (!settings.PrintScreenBackupPending) return true;

        var original = new PrintScreenRegistrySnapshot(
            settings.PrintScreenOriginalExists,
            settings.PrintScreenOriginalValue);
        if (!_backend.Restore(original)) return false;

        _backend.NotifySystem();
        settings.PrintScreenBackupPending = false;
        settings.PrintScreenOriginalExists = false;
        settings.PrintScreenOriginalValue = 0;
        return true;
    }
}
