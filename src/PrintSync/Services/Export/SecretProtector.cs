using System.Security.Cryptography;
using System.Text;

namespace PrintSync.Services.Export;

/// <summary>
/// Encrypts upload secrets (bearer tokens, S3 secret keys) for the current Windows user with DPAPI.
/// Protected values are stored base64-encoded in settings.json; plaintext is never persisted.
/// </summary>
public static class SecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PrintSync.Upload.v1");

    public static string Protect(string? plainText)
    {
        if (string.IsNullOrEmpty(plainText)) return "";
        byte[] bytes = Encoding.UTF8.GetBytes(plainText);
        byte[] protectedBytes = ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(protectedBytes);
    }

    /// <summary>Returns the plaintext secret, or an empty string if missing or undecryptable.</summary>
    public static string TryUnprotect(string? protectedBase64)
    {
        if (string.IsNullOrWhiteSpace(protectedBase64)) return "";
        try
        {
            byte[] protectedBytes = Convert.FromBase64String(protectedBase64);
            byte[] bytes = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            // Settings copied from another user/machine cannot be decrypted; treat as missing.
            return "";
        }
    }
}
