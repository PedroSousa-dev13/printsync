using Microsoft.Win32;

namespace PrintSync.Services;

/// <summary>Read/write abstraction for the per-user Windows startup entry (testable without touching the registry).</summary>
public interface IStartupBackend
{
    string? Read();
    bool Write(string? command);
}

/// <summary>Persists PrintSync's "Run at Windows startup" preference in HKCU\...\Run.</summary>
public sealed class WindowsStartupBackend : IStartupBackend
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ValueName = "PrintSync";

    public string? Read()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return key?.GetValue(ValueName) as string;
    }

    public bool Write(string? command)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                                 ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
        if (key is null) return false;
        if (string.IsNullOrWhiteSpace(command))
        {
            if (key.GetValue(ValueName) is not null) key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        else
        {
            key.SetValue(ValueName, command, RegistryValueKind.String);
        }
        return true;
    }
}

/// <summary>
/// Enables or disables launching PrintSync automatically at user sign-in.
/// In a packaged install the shortcut points to the installed exe; in development it uses the current exe path.
/// </summary>
public sealed class StartupService
{
    private readonly IStartupBackend _backend;
    private readonly string _executablePath;

    public StartupService(IStartupBackend? backend = null, string? executablePath = null)
    {
        _backend = backend ?? new WindowsStartupBackend();
        _executablePath = executablePath ?? Environment.ProcessPath ?? "";
    }

    /// <summary>Command written to the HKCU Run key (quoted path, --minimized keeps the UI out of the way).</summary>
    public string BuildCommand(string? executablePath = null)
    {
        string path = string.IsNullOrWhiteSpace(executablePath) ? _executablePath : executablePath;
        if (string.IsNullOrWhiteSpace(path)) return "";
        return $"\"{path}\" --minimized";
    }

    public bool IsEnabled(string? expectedCommand = null)
    {
        string? current = _backend.Read();
        if (string.IsNullOrWhiteSpace(current)) return false;
        if (expectedCommand is not null)
            return current.Equals(expectedCommand, StringComparison.OrdinalIgnoreCase);
        return current.StartsWith("\"", StringComparison.Ordinal)
            && current.Contains("PrintSync", StringComparison.OrdinalIgnoreCase);
    }

    public bool SetEnabled(bool enabled, string? executablePath = null)
    {
        if (enabled)
        {
            string command = BuildCommand(executablePath);
            if (string.IsNullOrWhiteSpace(command)) return false;
            return _backend.Write(command);
        }
        return _backend.Write(null);
    }
}
