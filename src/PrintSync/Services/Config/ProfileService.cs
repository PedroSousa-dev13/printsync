using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrintSync.Services.Localization;

namespace PrintSync.Services.Config;

/// <summary>Summary shown before importing a profile so the user knows what will be replaced.</summary>
public sealed record ProfileImportPreview(
    int HotkeyCount,
    int RecipeCount,
    int ExternalCommandCount,
    int DestinationCount,
    bool SecretsCleared)
{
    public int ReplacementCount => HotkeyCount + RecipeCount + ExternalCommandCount + DestinationCount;
}

/// <summary>
/// M19.5 profile import/export. Exports only non-secret settings (all *Protected / token / secret
/// fields are stripped, DPAPI blobs never travel between Windows accounts), and imports only after
/// creating a timestamped backup of the current settings.json.
/// </summary>
public static class ProfileService
{
    public const string ProfileFileName = "PrintSync-profile.json";
    private const int ProfileVersion = 1;

    private static readonly string[] SecretFieldMarkers =
        ["protected", "token", "secret", "password", "accesskey", "apikey"];

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>Recursively removes any property whose name looks like a credential field.</summary>
    public static JsonObject ScrubSecrets(JsonObject source)
    {
        var result = new JsonObject();
        foreach ((string key, JsonNode? value) in source)
        {
            if (IsSecretField(key)) continue;
            result[key] = value?.DeepClone();
        }
        return result;
    }

    public static bool IsSecretField(string name)
    {
        string lower = name.ToLowerInvariant();
        foreach (string marker in SecretFieldMarkers)
        {
            if (lower.Contains(marker, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    /// <summary>Builds the JSON payload for a portable profile (never contains secrets).</summary>
    public static string BuildExportJson(AppSettings settings)
    {
        JsonObject raw = JsonNode.Parse(JsonSerializer.Serialize(settings))!.AsObject();
        JsonObject clean = ScrubSecrets(raw);
        clean["profile_version"] = ProfileVersion;
        clean["secrets_cleared"] = true;
        clean["exported_at"] = DateTime.UtcNow.ToString("o");
        return clean.ToJsonString(JsonOptions);
    }

    public static void Export(AppSettings settings, string path)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, BuildExportJson(settings));
    }

    /// <summary>Validates and parses a profile file into a sanitized AppSettings instance.</summary>
    public static AppSettings ParseImport(string path)
    {
        string json = File.ReadAllText(path);
        JsonNode? node = JsonNode.Parse(json);
        if (node is not JsonObject obj)
            throw new InvalidDataException(Localizer.Instance.Get("Error_ProfileNotJsonObject"));

        JsonObject clean = ScrubSecrets(obj);
        AppSettings? settings = JsonSerializer.Deserialize<AppSettings>(clean.ToJsonString());
        if (settings is null)
            throw new InvalidDataException(Localizer.Instance.Get("Error_ProfileInvalidSettings"));
        return settings;
    }

    /// <summary>Creates a timestamped backup of the current settings.json before an import overwrites it.</summary>
    public static string CreateBackup(string currentSettingsPath)
    {
        string dir = Path.GetDirectoryName(currentSettingsPath) ?? AppSettings.DataDirectory;
        Directory.CreateDirectory(dir);
        string timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string backup = Path.Combine(dir, $"settings.backup-{timestamp}.json");
        int suffix = 2;
        while (File.Exists(backup))
            backup = Path.Combine(dir, $"settings.backup-{timestamp}-{suffix++}.json");
        if (File.Exists(currentSettingsPath))
            File.Copy(currentSettingsPath, backup, overwrite: false);
        else
            File.WriteAllText(backup, "{}");
        return backup;
    }

    public static ProfileImportPreview Describe(AppSettings imported) => new(
        imported.Hotkeys?.ResolveAll().Count ?? 0,
        imported.Recipes?.Count ?? 0,
        imported.ExternalCommands?.Count ?? 0,
        (imported.AutoPostDestinations?.Count ?? 0) + (imported.UploadType == AppSettings.UploadHttp
            ? (string.IsNullOrWhiteSpace(imported.HttpUploadUrl) ? 0 : 1)
            : 1),
        SecretsCleared: true);
}
