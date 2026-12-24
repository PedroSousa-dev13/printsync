using System.IO;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace PrintSync.Services.Integrations;

public static class ExecutableResolver
{
    public static string? Resolve(string? pathOrName, string? appPathsName = null)
    {
        if (string.IsNullOrWhiteSpace(pathOrName)) return null;
        string candidate = pathOrName.Trim();

        if (candidate.Contains(Path.DirectorySeparatorChar) || candidate.Contains(Path.AltDirectorySeparatorChar) || Path.IsPathRooted(candidate))
            return File.Exists(candidate) ? candidate : (string.IsNullOrWhiteSpace(appPathsName) ? null : FromAppPaths(appPathsName));

        if (File.Exists(candidate)) return Path.GetFullPath(candidate);

        string? fromPath = SearchPath(candidate);
        if (fromPath is not null) return fromPath;

        if (string.IsNullOrWhiteSpace(appPathsName) && !candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return FromAppPaths(candidate + ".exe");
        return FromAppPaths(appPathsName ?? candidate);
    }

    public static string? ResolveMsPaint()
    {
        string? appPaths = FromAppPaths("mspaint.exe");
        if (appPaths is not null) return appPaths;
        return SearchPath("mspaint.exe") ?? SearchPath("pbrush.exe")
            ?? (File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "pbrush.exe"))
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "pbrush.exe")
                : null);
    }

    [SupportedOSPlatform("windows")]
    private static string? FromAppPaths(string exeName)
    {
        string[] views =
        [
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\"
        ];
        foreach (string prefix in views)
        {
            foreach (RegistryHive hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            {
                try
                {
                    using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
                    using RegistryKey? key = baseKey.OpenSubKey(prefix + exeName);
                    string? value = key?.GetValue(null) as string;
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        value = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
                        if (File.Exists(value)) return value;
                    }
                }
                catch { }
            }
        }
        return null;
    }

    private static string? SearchPath(string fileName)
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathEnv)) return null;
        foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string full = Path.Combine(dir.Trim(), fileName);
                if (File.Exists(full)) return full;
                if (!fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(full + ".exe"))
                    return full + ".exe";
            }
            catch { }
        }
        return null;
    }
}
