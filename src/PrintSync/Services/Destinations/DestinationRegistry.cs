namespace PrintSync.Services.Destinations;

/// <summary>Describes a built-in destination module (no external DLL loading).</summary>
public sealed record DestinationModuleInfo(
    string PluginId,
    string DisplayNameKey,
    string Version,
    bool IsPlugin,
    IReadOnlyList<string> DestinationIds,
    string ConfigTabKey);

/// <summary>
/// M16.1 internal destination-module catalog: enable/disable whole modules or individual
/// destinations via AppSettings, equivalent to Greenshot's ExcludePlugins/ExcludeDestinations
/// without loading untrusted third-party DLLs.
/// </summary>
public static class DestinationRegistry
{
    public const string Core = "core";
    public const string Print = "print";
    public const string ExternalCommands = "externalcommand";
    public const string Imgur = "imgur";
    public const string Office = "office";
    public const string Win10Extras = "win10extras";
    public const string Email = "email";

    public static readonly IReadOnlyList<DestinationModuleInfo> Modules =
    [
        new(Core, "Plugin_Core", "1.0", false,
            ["open_editor", "save_direct", "save_as", "copy_image", "copy_ocr", "copy_path", "upload"], ""),
        new(Print, "Plugin_Print", "1.0", false, ["print"], ""),
        new(Win10Extras, "Plugin_Win10Extras", "1.0", true, ["win_share"], "Settings_TabPlugins"),
        new(Email, "Plugin_Email", "1.0", true, ["email"], "Settings_TabPlugins"),
        new(ExternalCommands, "Plugin_ExternalCommands", "1.0", true, [], "Settings_TabCommands"),
        new(Imgur, "Plugin_Imgur", "1.0", true, ["imgur"], "Settings_TabPlugins"),
        new(Office, "Plugin_Office", "1.0", true,
            ["office_word", "office_excel", "office_powerpoint", "office_outlook", "office_onenote"], "Settings_TabPlugins")
    ];

    public static bool IsModuleEnabled(AppSettings? settings, string pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId)) return true;
        return !(settings?.DisabledDestinationModules ?? []).Contains(pluginId.Trim(), StringComparer.OrdinalIgnoreCase);
    }

    public static bool IsDestinationEnabled(AppSettings? settings, string destinationId)
    {
        if (string.IsNullOrWhiteSpace(destinationId)) return false;
        string id = destinationId.Trim().ToLowerInvariant();
        if ((settings?.ExcludedDestinations ?? []).Contains(id, StringComparer.OrdinalIgnoreCase)) return false;
        DestinationModuleInfo? owner = Modules.FirstOrDefault(m => m.DestinationIds.Contains(id, StringComparer.OrdinalIgnoreCase));
        return owner is null || IsModuleEnabled(settings, owner.PluginId);
    }

    /// <summary>Filters an ordered destination list through module/destination switches.</summary>
    public static List<string> FilterAvailableIds(AppSettings? settings, IEnumerable<string> ids) =>
        ids.Where(id => IsDestinationEnabled(settings, id)).ToList();
}
