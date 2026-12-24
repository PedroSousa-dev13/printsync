using Forms = System.Windows.Forms;
using PrintSync.Services.Theme;

namespace PrintSync.Services;

/// <summary>
/// Applies the active theme palette (dark or light) to WinForms context menus (tray and in-app).
/// Kept as a stable entry point for all existing callers; palette now follows ThemeService.
/// </summary>
public static class DarkMenuRenderer
{
    public static void Apply(Forms.ContextMenuStrip menu) => ThemeService.ApplyToMenu(menu);
}
