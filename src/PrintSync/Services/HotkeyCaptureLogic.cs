using System.Windows.Input;

namespace PrintSync.Services;

/// <summary>Pure key-to-binding rules shared by HotkeyCaptureBox and unit tests.</summary>
public static class HotkeyCaptureLogic
{
    public static uint ModifiersFromWpf(ModifierKeys modifiers)
    {
        uint mods = 0;
        if (modifiers.HasFlag(ModifierKeys.Control)) mods |= HotkeyBinding.ModControl;
        if (modifiers.HasFlag(ModifierKeys.Shift)) mods |= HotkeyBinding.ModShift;
        if (modifiers.HasFlag(ModifierKeys.Alt)) mods |= HotkeyBinding.ModAlt;
        if (modifiers.HasFlag(ModifierKeys.Windows)) mods |= HotkeyBinding.ModWin;
        return mods;
    }

    /// <summary>Alt chords arrive as Key.System with Keyboard.Modifiers sometimes not reporting Alt; ensure ModAlt is set.</summary>
    public static uint EffectiveModifiers(bool isSystemKey, uint modifiers) =>
        isSystemKey ? modifiers | HotkeyBinding.ModAlt : modifiers;

    public static bool IsPureModifierKey(int vk) =>
        vk is 0x10 or 0x11 or 0x12                       // VK_SHIFT / VK_CONTROL / VK_MENU
        or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5   // L/R Shift, Ctrl, Alt
        or 0x5B or 0x5C;                                 // L/R Windows key

    public static bool IsEscapeCancel(int vk, uint modifiers) => vk == 0x1B && modifiers == 0;

    public static bool IsClearKey(int vk, uint modifiers) =>
        modifiers == 0 && (vk == 0x08 || vk == 0x2E); // Backspace or Delete

    public static HotkeyBinding? BuildBinding(int virtualKey, uint modifiers)
    {
        if (IsPureModifierKey(virtualKey)) return null;
        return new HotkeyBinding(modifiers, virtualKey);
    }
}
