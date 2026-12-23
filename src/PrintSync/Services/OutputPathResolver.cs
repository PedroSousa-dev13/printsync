using System.IO;

namespace PrintSync.Services;

/// <summary>
/// Pure existing-file policy resolver for exported captures. Never touches disk directly:
/// callers inject File.Exists and a Save-As dialog picker so all policies are unit-testable.
/// </summary>
public static class OutputPathResolver
{
    public const string AutoRename = "auto_rename";
    public const string Overwrite = "overwrite";
    public const string Ask = "ask";

    /// <summary>Safe ceiling for a full file path on Windows (leaves headroom below MAX_PATH for temp moves).</summary>
    public const int MaxFullPathLength = 240;

    public static string NormalizePolicy(string? policy) => policy?.Trim().ToLowerInvariant() switch
    {
        Overwrite => Overwrite,
        Ask => Ask,
        _ => AutoRename
    };

    /// <summary>
    /// Resolves the target file path according to policy. Returns null only when policy is "ask"
    /// and an existing file triggered pickSaveAsPath which the user cancelled (null/empty return).
    /// </summary>
    public static string? Resolve(
        string directory,
        string baseName,
        string extension,
        string? policy,
        Func<string, bool> fileExists,
        Func<string, string?>? pickSaveAsPath = null)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("Output directory is required.", nameof(directory));
        string ext = string.IsNullOrWhiteSpace(extension)
            ? ".png"
            : extension.StartsWith('.') ? extension.ToLowerInvariant() : "." + extension.ToLowerInvariant();

        string dirFull = Path.GetFullPath(directory);
        string cleanBase = FilenameTemplate.SanitizeFileName(baseName, FilenameTemplate.MaxBaseNameLength);

        // Keep the full path comfortably below legacy MAX_PATH limits.
        int maxBaseForPath = Math.Max(16, MaxFullPathLength - dirFull.Length - ext.Length - 2);
        if (cleanBase.Length > maxBaseForPath)
            cleanBase = cleanBase[..maxBaseForPath].TrimEnd(' ', '.', '_');

        string candidate = Path.Combine(dirFull, cleanBase + ext);
        string resolvedPolicy = NormalizePolicy(policy);

        switch (resolvedPolicy)
        {
            case Overwrite:
                return candidate;

            case Ask:
                if (!fileExists(candidate)) return candidate;
                if (pickSaveAsPath is null) return null;
                string? chosen = pickSaveAsPath(candidate);
                return string.IsNullOrWhiteSpace(chosen) ? null : Path.GetFullPath(chosen);

            default: // auto_rename
                if (!fileExists(candidate)) return candidate;
                for (int n = 1; n < 100000; n++)
                {
                    string suffix = " (" + n.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";
                    string stem = cleanBase;
                    int maxStem = Math.Max(8, maxBaseForPath - suffix.Length);
                    if (stem.Length > maxStem) stem = stem[..maxStem].TrimEnd(' ', '.', '_');
                    string next = Path.Combine(dirFull, stem + suffix + ext);
                    if (!fileExists(next)) return next;
                }
                return candidate;
        }
    }
}
