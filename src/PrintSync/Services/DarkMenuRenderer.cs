using System.Windows;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using PrintSync.Services.Theme;

namespace PrintSync.Services;

/// <summary>
/// Applies the active theme palette (dark or light) to WinForms menus (tray and in-app), including
/// their submenus, and opens in-app menus next to the button that owns them.
/// </summary>
public static class DarkMenuRenderer
{
    private enum Gutter { Images, Checks }

    /// <summary>Themes the menu and every submenu already added to it. Safe to call repeatedly.</summary>
    public static void Apply(Forms.ContextMenuStrip menu) =>
        ApplyTo(menu, new ThemedMenuRenderer(ThemeService.CurrentPalette));

    /// <summary>Keeps the image gutter open for menus whose thumbnails arrive after opening.</summary>
    public static void ReserveImages(Forms.ToolStripDropDown menu) => menu.Tag = Gutter.Images;

    /// <summary>Keeps the check gutter open for menus with toggles that may currently be off.</summary>
    public static void ReserveChecks(Forms.ToolStripDropDown menu) => menu.Tag = Gutter.Checks;

    /// <summary>Opens a single-use menu under a button and releases it after it closes.</summary>
    public static void ShowBelow(Forms.ContextMenuStrip menu, FrameworkElement anchor)
    {
        Point origin = anchor.PointToScreen(new Point(0, anchor.ActualHeight + 2));
        ShowAt(menu, new Drawing.Point((int)Math.Round(origin.X), (int)Math.Round(origin.Y)), anchor.Dispatcher);
    }

    /// <summary>Opens a single-use menu at the mouse pointer and releases it after it closes.</summary>
    public static void ShowAtCursor(Forms.ContextMenuStrip menu, Dispatcher dispatcher) =>
        ShowAt(menu, Forms.Cursor.Position, dispatcher);

    private static void ShowAt(Forms.ContextMenuStrip menu, Drawing.Point location, Dispatcher dispatcher)
    {
        Apply(menu);
        // Closed is raised before the clicked item runs its handler, so disposal has to wait.
        menu.Closed += (_, _) => dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(menu.Dispose));
        menu.Show(location);
    }

    private static void ApplyTo(Forms.ToolStripDropDown dropDown, ThemedMenuRenderer renderer)
    {
        dropDown.Renderer = renderer;
        dropDown.BackColor = ThemeService.CurrentPalette.GetDrawingColor("Surface");
        dropDown.ForeColor = ThemeService.CurrentPalette.GetDrawingColor("Text");

        if (dropDown is Forms.ToolStripDropDownMenu menu)
        {
            bool images = menu.Tag is Gutter.Images;
            menu.ShowImageMargin = images;
            menu.ShowCheckMargin = !images &&
                (menu.Tag is Gutter.Checks || menu.Items.OfType<Forms.ToolStripMenuItem>().Any(item => item.Checked));
        }

        foreach (Forms.ToolStripMenuItem item in dropDown.Items.OfType<Forms.ToolStripMenuItem>())
        {
            item.Padding = new Forms.Padding(0, 3, 0, 3);
            if (item.HasDropDownItems) ApplyTo(item.DropDown, renderer);
        }
    }
}
