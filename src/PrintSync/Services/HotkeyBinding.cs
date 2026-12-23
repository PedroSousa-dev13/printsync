using System.Globalization;
using System.Text;

namespace PrintSync.Services;

/// <summary>
/// A global hotkey: a combination of modifiers (Ctrl/Shift/Alt/Win) and a virtual-key code,
/// compatible with Win32 RegisterHotKey. Pure value type so it can be round-tripped and
/// validated in unit tests without any window handle.
/// </summary>
public readonly record struct HotkeyBinding(uint Modifiers, int VirtualKey)
{
    public const uint ModAlt = 0x0001;
    public const uint ModControl = 0x0002;
    public const uint ModShift = 0x0004;
    public const uint ModWin = 0x0008;
    public const uint ModNoRepeat = 0x4000;

    /// <summary>
    /// True when the binding has a usable virtual key and either at least one modifier or a safe
    /// modifier-less special key (PrintScreen or F1–F12). Bare letters/digits require modifiers.
    /// </summary>
    public bool IsValid =>
        VirtualKey is >= 0x08 and <= 0xFE &&
        VirtualKey is not (0x10 or 0x11 or 0x12 or >= 0xA0 and <= 0xA5 or 0x5B or 0x5C) &&
        (Modifiers != 0 || VirtualKey == 0x2C || VirtualKey is >= 0x70 and <= 0x7B);

    /// <summary>Modifiers passed to RegisterHotKey (adds MOD_NOREPEAT).</summary>
    public uint NativeModifiers => Modifiers | ModNoRepeat;

    /// <summary>Parses a display form such as "Ctrl+Shift+S", "Alt+PrintScreen" or "Win+Alt+F".</summary>
    public static bool TryParse(string? text, out HotkeyBinding binding)
    {
        binding = default;
        if (string.IsNullOrWhiteSpace(text)) return false;

        uint mods = 0;
        string[] parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        string? keyPart = null;
        foreach (string part in parts)
        {
            string p = part.ToLowerInvariant();
            if (p is "ctrl" or "control") mods |= ModControl;
            else if (p is "shift") mods |= ModShift;
            else if (p is "alt") mods |= ModAlt;
            else if (p is "win" or "super" or "meta") mods |= ModWin;
            else if (keyPart is null) keyPart = part;
            else return false;
        }

        if (keyPart is null) return false;
        int? vk = VirtualKeyFromName(keyPart);
        if (vk is null) return false;

        binding = new HotkeyBinding(mods, vk.Value);
        return binding.IsValid;
    }

    public override string ToString()
    {
        var sb = new StringBuilder();
        if ((Modifiers & ModControl) != 0) sb.Append("Ctrl+");
        if ((Modifiers & ModShift) != 0) sb.Append("Shift+");
        if ((Modifiers & ModAlt) != 0) sb.Append("Alt+");
        if ((Modifiers & ModWin) != 0) sb.Append("Win+");
        sb.Append(VirtualKeyName(VirtualKey));
        return sb.ToString();
    }

    /// <summary>Maps a Win32 virtual-key code to a short display label.</summary>
    public static string VirtualKeyName(int vk)
    {
        if (vk is >= 'A' and <= 'Z') return ((char)vk).ToString();
        if (vk is >= '0' and <= '9') return ((char)vk).ToString();
        return vk switch
        {
            0x2C => "PrintScreen",
            0x70 => "F1", 0x71 => "F2", 0x72 => "F3", 0x73 => "F4",
            0x74 => "F5", 0x75 => "F6", 0x76 => "F7", 0x77 => "F8",
            0x78 => "F9", 0x79 => "F10", 0x7A => "F11", 0x7B => "F12",
            0x20 => "Space",
            0x09 => "Tab",
            0x1B => "Esc",
            0x0D => "Enter",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x24 => "Home",
            0x23 => "End",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x2D => "Insert",
            0x2E => "Delete",
            0xBD => "Minus",
            0xBB => "Equals",
            _ => "VK" + vk.ToString(CultureInfo.InvariantCulture)
        };
    }

    /// <summary>Maps a key name (or single letter/digit) to its Win32 virtual-key code.</summary>
    public static int? VirtualKeyFromName(string name)
    {
        string n = name.Trim();
        if (n.Length == 1)
        {
            char c = char.ToUpperInvariant(n[0]);
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9') return c;
        }
        return n.ToLowerInvariant() switch
        {
            "printscreen" or "prtsc" or "snapshot" => 0x2C,
            "enter" or "return" => 0x0D,
            "left" or "arrowleft" => 0x25,
            "up" or "arrowup" => 0x26,
            "right" or "arrowright" => 0x27,
            "down" or "arrowdown" => 0x28,
            "home" => 0x24,
            "end" => 0x23,
            "pageup" or "pgup" => 0x21,
            "pagedown" or "pgdn" => 0x22,
            "insert" or "ins" => 0x2D,
            "delete" or "del" => 0x2E,
            "minus" or "oemminus" => 0xBD,
            "equals" or "equal" or "oemplus" => 0xBB,
            "space" => 0x20,
            "tab" => 0x09,
            "esc" or "escape" => 0x1B,
            "f1" => 0x70, "f2" => 0x71, "f3" => 0x72, "f4" => 0x73,
            "f5" => 0x74, "f6" => 0x75, "f7" => 0x76, "f8" => 0x77,
            "f9" => 0x78, "f10" => 0x79, "f11" => 0x7A, "f12" => 0x7B,
            _ => null
        };
    }

    /// <summary>True when two bindings map to the exact same Win32 registration.</summary>
    public bool ConflictsWith(HotkeyBinding other) => Modifiers == other.Modifiers && VirtualKey == other.VirtualKey;
}

/// <summary>Persisted, user-configurable global hotkeys for the three capture actions.</summary>
public sealed class HotkeySettings
{
    public const string DefaultRegion = "Ctrl+Shift+S";
    public const string DefaultFullscreen = "Ctrl+Shift+F";
    public const string DefaultWindow = "Ctrl+Shift+W";

    public const string ActionLastRegion = "last_region";
    public const string ActionActiveWindow = "active_window";
    public const string ActionClipboardImage = "clipboard_image";

    /// <summary>Extra global hotkeys beyond region/fullscreen/window. Empty value or missing key = disabled.</summary>
    public static readonly string[] SupportedAdditionalActions =
        [ActionLastRegion, ActionActiveWindow, ActionClipboardImage];

    public string Region { get; set; } = DefaultRegion;
    public string Fullscreen { get; set; } = DefaultFullscreen;
    public string Window { get; set; } = DefaultWindow;
    public Dictionary<string, string> Additional { get; set; } = new();

    public static HotkeySettings Default => new();

    /// <summary>Returns valid, mutually non-conflicting bindings, falling back to defaults where needed.</summary>
    public (HotkeyBinding Region, HotkeyBinding Fullscreen, HotkeyBinding Window) Resolve()
    {
        var taken = new List<HotkeyBinding>();
        return (ResolveOne(Region, DefaultRegion, taken),
                ResolveOne(Fullscreen, DefaultFullscreen, taken),
                ResolveOne(Window, DefaultWindow, taken));
    }

    private static HotkeyBinding ResolveOne(string text, string fallback, List<HotkeyBinding> taken)
    {
        if (HotkeyBinding.TryParse(text, out var b) && !taken.Any(b.ConflictsWith))
        {
            taken.Add(b);
            return b;
        }
        HotkeyBinding def = HotkeyBinding.TryParse(fallback, out var d) ? d : default;
        if (!taken.Any(def.ConflictsWith))
        {
            taken.Add(def);
            return def;
        }
        return default;
    }

    /// <summary>Normalizes stored strings to canonical display form, defaults for invalid/duplicate entries.</summary>
    public HotkeySettings Normalize()
    {
        var normalized = new HotkeySettings();
        var taken = new List<HotkeyBinding>();
        normalized.Region = NormalizeOne(Region, DefaultRegion, taken);
        normalized.Fullscreen = NormalizeOne(Fullscreen, DefaultFullscreen, taken);
        normalized.Window = NormalizeOne(Window, DefaultWindow, taken);

        foreach (string action in SupportedAdditionalActions)
        {
            string raw = Additional is not null && Additional.TryGetValue(action, out string? value)
                ? value ?? ""
                : "";
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (HotkeyBinding.TryParse(raw, out var b) && !taken.Any(b.ConflictsWith))
            {
                normalized.Additional[action] = b.ToString();
                taken.Add(b);
            }
            // Invalid or conflicting extra hotkeys are simply left disabled (never steal others' keys).
        }
        return normalized;
    }

    /// <summary>Resolves all enabled bindings (legacy three plus valid Additional entries) without conflicts.</summary>
    public Dictionary<string, HotkeyBinding> ResolveAll()
    {
        var normalized = Normalize();
        var (region, full, window) = normalized.Resolve();
        var result = new Dictionary<string, HotkeyBinding>
        {
            ["region"] = region,
            ["fullscreen"] = full,
            ["window_pick"] = window
        };
        foreach ((string action, string text) in normalized.Additional)
        {
            if (HotkeyBinding.TryParse(text, out var b) && b.IsValid)
                result[action] = b;
        }
        return result;
    }

    private static string NormalizeOne(string text, string fallback, List<HotkeyBinding> taken)
    {
        if (HotkeyBinding.TryParse(text, out var b) && !taken.Any(b.ConflictsWith))
        {
            taken.Add(b);
            return b.ToString();
        }
        string def = HotkeyBinding.TryParse(fallback, out var d) ? d.ToString() : fallback;
        if (HotkeyBinding.TryParse(def, out var db) && !taken.Any(db.ConflictsWith))
        {
            taken.Add(db);
            return def;
        }
        return fallback;
    }
}
