using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace PrintSync.Services;

/// <summary>Gives WinForms context menus (tray and in-app) a dark theme matching the WPF surfaces.</summary>
public static class DarkMenuRenderer
{
    public static void Apply(Forms.ContextMenuStrip menu)
    {
        menu.Renderer = new Forms.ToolStripProfessionalRenderer(new DarkColors()) { RoundedEdges = false };
        menu.BackColor = Drawing.Color.FromArgb(20, 24, 33);
        menu.ForeColor = Drawing.Color.FromArgb(242, 241, 236);
    }

    private sealed class DarkColors : Forms.ProfessionalColorTable
    {
        private static readonly Drawing.Color Surface = Drawing.Color.FromArgb(20, 24, 33);
        private static readonly Drawing.Color Hover = Drawing.Color.FromArgb(42, 37, 24);
        private static readonly Drawing.Color Border = Drawing.Color.FromArgb(35, 42, 55);

        public override Drawing.Color ToolStripDropDownBackground => Surface;
        public override Drawing.Color ImageMarginGradientBegin => Surface;
        public override Drawing.Color ImageMarginGradientMiddle => Surface;
        public override Drawing.Color ImageMarginGradientEnd => Surface;
        public override Drawing.Color MenuItemSelected => Hover;
        public override Drawing.Color MenuItemSelectedGradientBegin => Hover;
        public override Drawing.Color MenuItemSelectedGradientEnd => Hover;
        public override Drawing.Color MenuItemBorder => Drawing.Color.FromArgb(232, 216, 166);
        public override Drawing.Color MenuBorder => Border;
        public override Drawing.Color ToolStripBorder => Border;
    }
}
