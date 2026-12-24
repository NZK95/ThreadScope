using System.Drawing;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed class ThemedMenuRenderer : ToolStripProfessionalRenderer
{
    public ThemedMenuRenderer() { RoundedEdges = false; }

    private static void Fill(Graphics g, Color c, Rectangle r)
    {
        using var b = new SolidBrush(c);
        g.FillRectangle(b, r);
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) => Fill(e.Graphics, Theme.Panel, e.AffectedBounds);

    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) => Fill(e.Graphics, Theme.Panel, e.AffectedBounds);

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var p = new Pen(Theme.Border);
        e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e) =>
        Fill(e.Graphics, e.Item.Selected && e.Item.Enabled ? Theme.Hover : Theme.Panel, new Rectangle(2, 0, e.Item.Width - 4, e.Item.Height));

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Muted;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var r = e.ImageRectangle;
        Fill(e.Graphics, Theme.Selection, r);
        using var p = new Pen(e.Item.Enabled ? Theme.Accent : Theme.Muted, Math.Max(2f, r.Width / 8f));
        e.Graphics.DrawLines(p, new[]
        {
            new Point(r.Left + r.Width / 5, r.Top + r.Height / 2),
            new Point(r.Left + r.Width * 2 / 5, r.Top + r.Height * 7 / 10),
            new Point(r.Left + r.Width * 4 / 5, r.Top + r.Height * 3 / 10),
        });
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = Theme.Text;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var p = new Pen(Theme.Border);
        int y = e.Item.Height / 2;
        e.Graphics.DrawLine(p, 6, y, e.Item.Width - 6, y);
    }
}
