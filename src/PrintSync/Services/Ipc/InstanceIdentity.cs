using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace PrintSync.Services.Ipc;

/// <summary>
/// Derives mutex and pipe names from the effective DataDirectory so instances started with
/// --data-dir are fully isolated from the user's normal running instance.
/// </summary>
public static class InstanceIdentity
{
    public static string ComputeScopeHash(string dataDirectory)
    {
        string normalized = Path.GetFullPath(dataDirectory).TrimEnd(Path.DirectorySeparatorChar).ToLowerInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }

    public static string MutexName => $@"Local\PrintSync.SingleInstance.{ComputeScopeHash(AppSettings.DataDirectory)}";
    public static string PipeName => $"PrintSync.Ipc.{ComputeScopeHash(AppSettings.DataDirectory)}";
}
