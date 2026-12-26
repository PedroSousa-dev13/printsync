using System.Drawing.Drawing2D;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace PrintSync.Services.Theme;

/// <summary>
/// Paints WinForms menus with the active palette. The stock professional renderer uses Windows
/// system colors for arrows, check marks, shortcuts and disabled text, which are unreadable on
/// dark surfaces, so every one of those parts is drawn here.
/// </summary>
internal sealed class ThemedMenuRenderer : Forms.ToolStripProfessionalRenderer
{
    private readonly Drawing.Color _text;
    private readonly Drawing.Color _muted;
    private readonly Drawing.Color _disabled;
    private readonly Drawing.Color _accent;
    private readonly Drawing.Color _line;
    private readonly Drawing.Color _border;
    private readonly Drawing.Color _highlight;
    private readonly Drawing.Color _highlightText;

    public ThemedMenuRenderer(ThemePalette palette) : base(new MenuColorTable(palette))
    {
        RoundedEdges = false;
        _text = palette.GetDrawingColor("Text");
        _muted = palette.GetDrawingColor("Muted");
        _disabled = palette.GetDrawingColor("Dim");
        _accent = palette.GetDrawingColor("Accent");
        _line = palette.GetDrawingColor("Line");
        _border = palette.GetDrawingColor("LineStrong");
        _highlight = palette.GetDrawingColor("MenuHighlight");
        _highlightText = palette.GetDrawingColor("MenuHighlightText");
    }

    private static bool IsHighlighted(Forms.ToolStripItem item) =>
        item.Enabled && (item.Selected || item is Forms.ToolStripDropDownItem { HasDropDownItems: true, DropDown.Visible: true });

    internal Drawing.Color ResolveTextColor(bool enabled, bool highlighted, bool isShortcut) =>
        !enabled ? _disabled
        : highlighted ? _highlightText
        : isShortcut ? _muted
        : _text;

    protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
    {
        if (!IsHighlighted(e.Item)) return;
        using var brush = new Drawing.SolidBrush(_highlight);
        e.Graphics.FillRectangle(brush, new Drawing.Rectangle(3, 0, Math.Max(1, e.Item.Width - 5), e.Item.Height));
    }

    protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
    {
        // ToolStripMenuItem paints its label and its shortcut in two calls; only the shortcut is right-aligned.
        bool isShortcut = e.Item is Forms.ToolStripMenuItem && e.TextFormat.HasFlag(Forms.TextFormatFlags.Right);
        Drawing.Color color = ResolveTextColor(e.Item.Enabled, IsHighlighted(e.Item), isShortcut);
        Forms.TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, color, e.TextFormat);
    }

    protected override void OnRenderArrow(Forms.ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = e.Item is null
            ? _muted
            : ResolveTextColor(e.Item.Enabled, IsHighlighted(e.Item), isShortcut: true);
        base.OnRenderArrow(e);
    }

    protected override void OnRenderItemCheck(Forms.ToolStripItemImageRenderEventArgs e)
    {
        Drawing.Rectangle box = e.ImageRectangle;
        if (box.Width <= 0 || box.Height <= 0) return;

        float size = Math.Min(box.Width, box.Height) * 0.62f;
        float x = box.X + (box.Width - size) / 2f;
        float y = box.Y + (box.Height - size) / 2f;
        Drawing.Color color = !e.Item.Enabled ? _disabled : IsHighlighted(e.Item) ? _highlightText : _accent;

        SmoothingMode previous = e.Graphics.SmoothingMode;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var pen = new Drawing.Pen(color, Math.Max(1.6f, size / 6f)))
        {
            pen.StartCap = LineCap.Round;
            pen.EndCap = LineCap.Round;
            pen.LineJoin = LineJoin.Round;
            e.Graphics.DrawLines(pen, new[]
            {
                new Drawing.PointF(x, y + size * 0.55f),
                new Drawing.PointF(x + size * 0.36f, y + size * 0.88f),
                new Drawing.PointF(x + size, y + size * 0.14f)
            });
        }
        e.Graphics.SmoothingMode = previous;
    }

    protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
    {
        if (e.Vertical)
        {
            base.OnRenderSeparator(e);
            return;
        }

        int y = e.Item.Height / 2;
        using var pen = new Drawing.Pen(_line);
        e.Graphics.DrawLine(pen, 8, y, Math.Max(8, e.Item.Width - 8), y);
    }

    protected override void OnRenderImageMargin(Forms.ToolStripRenderEventArgs e)
    {
        // The menu background already covers the gutter; another shade would split the menu in two.
    }

    protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e)
    {
        using var pen = new Drawing.Pen(_border);
        e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
    }

    private sealed class MenuColorTable(ThemePalette palette) : Forms.ProfessionalColorTable
    {
        public override Drawing.Color ToolStripDropDownBackground => palette.GetDrawingColor("Surface");
        public override Drawing.Color MenuItemSelected => palette.GetDrawingColor("MenuHighlight");
        public override Drawing.Color MenuItemBorder => palette.GetDrawingColor("MenuHighlight");
        public override Drawing.Color MenuBorder => palette.GetDrawingColor("LineStrong");
    }
}
