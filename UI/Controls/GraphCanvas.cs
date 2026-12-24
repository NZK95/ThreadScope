using System.Drawing;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed class GraphCanvas : Control
{
    public WakeGraph Graph = new();
    public GNode? Selected;
    public event Action<GNode?>? SelectionChanged;
    public event Action<GNode>? NodeOpened;

    private float zoom = 1f, offX = 20, offY = 20;
    private GNode? dragNode;
    private bool panning;
    private Point last;
    private bool moved;
    private Font? scaled;
    private float scaledFor;

    public GraphCanvas()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }

    private PointF ToScreen(float x, float y) => new(x * zoom + offX, y * zoom + offY);
    private PointF ToWorld(Point p) => new((p.X - offX) / zoom, (p.Y - offY) / zoom);

    public void Fit()
    {
        if (Graph.Nodes.Count == 0 || Width < 50 || Height < 50) return;
        float minX = Graph.Nodes.Min(n => n.X), minY = Graph.Nodes.Min(n => n.Y);
        float maxX = Graph.Nodes.Max(n => n.X) + WakeGraph.NodeW, maxY = Graph.Nodes.Max(n => n.Y) + WakeGraph.NodeH;
        float w = maxX - minX, h = maxY - minY;
        zoom = Math.Clamp(Math.Min((Width - 40) / w, (Height - 40) / h), 0.25f, 1.6f);
        offX = (Width - w * zoom) / 2 - minX * zoom;
        offY = (Height - h * zoom) / 2 - minY * zoom;
        Invalidate();
    }

    private GNode? HitNode(Point p)
    {
        var w = ToWorld(p);
        for (int i = Graph.Nodes.Count - 1; i >= 0; i--)
        {
            var n = Graph.Nodes[i];
            if (w.X >= n.X && w.X <= n.X + WakeGraph.NodeW && w.Y >= n.Y && w.Y <= n.Y + WakeGraph.NodeH) return n;
        }
        return null;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        last = e.Location;
        moved = false;
        dragNode = HitNode(e.Location);
        panning = dragNode == null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (e.Button != MouseButtons.Left) return;
        int dx = e.X - last.X, dy = e.Y - last.Y;
        if (dx == 0 && dy == 0) return;
        moved = true;
        if (dragNode != null) { dragNode.X += dx / zoom; dragNode.Y += dy / zoom; }
        else if (panning) { offX += dx; offY += dy; }
        last = e.Location;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!moved)
        {
            var hit = HitNode(e.Location);
            if (!ReferenceEquals(hit, Selected)) { Selected = hit; SelectionChanged?.Invoke(hit); Invalidate(); }
        }
        dragNode = null; panning = false;
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        var hit = HitNode(e.Location);
        if (hit != null && !hit.External) NodeOpened?.Invoke(hit);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        float old = zoom;
        zoom = Math.Clamp(zoom * (e.Delta > 0 ? 1.12f : 1 / 1.12f), 0.25f, 2.5f);
        offX = e.X - (e.X - offX) * zoom / old;
        offY = e.Y - (e.Y - offY) * zoom / old;
        Invalidate();
    }

    private static Color RoleColor(GNode n)
    {
        if (n.External) return Theme.IsDark ? Color.FromArgb(44, 44, 48) : Color.FromArgb(232, 233, 238);
        string r = n.Role.ToLowerInvariant();
        if (r.Contains("main")) return Theme.MainThread;
        if (r.Contains("audio")) return Theme.IsDark ? Color.FromArgb(24, 70, 70) : Color.FromArgb(205, 240, 238);
        if (r.Contains("present") || r.Contains("gpu") || r.Contains("render")) return Theme.IsDark ? Color.FromArgb(32, 46, 92) : Color.FromArgb(214, 224, 255);
        if (r.Contains("network") || r.Contains("net") || r.Contains("io")) return Theme.IsDark ? Color.FromArgb(82, 62, 24) : Color.FromArgb(255, 238, 204);
        return Theme.IsDark ? Color.FromArgb(30, 52, 66) : Color.FromArgb(214, 236, 246);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Window);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        if (Graph.Nodes.Count == 0)
        {
            TextRenderer.DrawText(g, "No wake-ups above the chosen limit. Lower \"Min wakes per s\" or record again.", Font, new Rectangle(20, 20, Width - 40, 24), Theme.Muted);
            return;
        }
        if (scaled == null || Math.Abs(scaledFor - zoom) > 0.01f)
        {
            scaled?.Dispose();
            scaled = new Font(Font.FontFamily, Math.Max(6f, Font.Size * zoom));
            scaledFor = zoom;
        }

        double maxW = Graph.Edges.Count == 0 ? 1 : Graph.Edges.Max(x => x.PerSec);
        foreach (var edge in Graph.Edges.OrderBy(x => Selected != null && (edge_Is(x, Selected)) ? 1 : 0))
        {
            bool hot = Selected != null && edge_Is(edge, Selected);
            bool dim = Selected != null && !hot;
            float width = (float)Math.Clamp(0.8 + Math.Log10(edge.PerSec + 1) * 1.6, 0.8, 7.5) * Math.Max(0.7f, zoom);
            Color baseCol = edge.Irq ? Color.FromArgb(40, 200, 255) : hot ? Theme.Accent : (Theme.IsDark ? Color.FromArgb(150, 150, 150) : Color.FromArgb(110, 115, 125));
            using var pen = new Pen(Color.FromArgb(dim ? 40 : hot ? 235 : 150, baseCol), width);
            var (p0, p3, forward) = Anchors(edge);
            float bend = forward ? Math.Max(40f, Math.Abs(p3.X - p0.X) * 0.45f) : 90f * zoom;
            var c1 = new PointF(p0.X + (p3.X >= p0.X || !forward ? bend : -bend), p0.Y);
            var c2 = new PointF(p3.X - (p3.X >= p0.X || !forward ? bend : -bend), p3.Y);
            if (!forward) { c1 = new PointF(p0.X + bend, p0.Y); c2 = new PointF(p3.X + bend, p3.Y); }
            g.DrawBezier(pen, p0, c1, c2, p3);
            float ax = p3.X - c2.X, ay = p3.Y - c2.Y;
            float len = (float)Math.Sqrt(ax * ax + ay * ay);
            if (len > 0.1f)
            {
                ax /= len; ay /= len;
                float s = 7f * Math.Max(0.8f, zoom) + width * 0.4f;
                var tip = p3;
                var left = new PointF(tip.X - ax * s - ay * s * 0.5f, tip.Y - ay * s + ax * s * 0.5f);
                var right = new PointF(tip.X - ax * s + ay * s * 0.5f, tip.Y - ay * s - ax * s * 0.5f);
                using var br = new SolidBrush(Color.FromArgb(dim ? 60 : 230, baseCol));
                g.FillPolygon(br, new[] { tip, left, right });
            }
            if (hot)
            {
                var mid = new PointF((p0.X + p3.X) / 2, (p0.Y + p3.Y) / 2 - 8 * zoom);
                TextRenderer.DrawText(g, FormatRate(edge.PerSec), scaled, new Point((int)mid.X - 24, (int)mid.Y), Theme.Text);
            }
        }

        using var bold = new Font(scaled, FontStyle.Bold);
        using var small = new Font(scaled.FontFamily, Math.Max(5.5f, scaled.Size - 1.5f));
        foreach (var n in Graph.Nodes)
        {
            var tl = ToScreen(n.X, n.Y);
            var rect = new Rectangle((int)tl.X, (int)tl.Y, (int)(WakeGraph.NodeW * zoom), (int)(WakeGraph.NodeH * zoom));
            bool sel = ReferenceEquals(n, Selected);
            bool dimmed = Selected != null && !sel && !Graph.Edges.Any(x => edge_Is(x, Selected) && (x.From == n || x.To == n));
            using (var fill = new SolidBrush(Color.FromArgb(dimmed ? 110 : 255, RoleColor(n)))) g.FillRectangle(fill, rect);
            using (var pen = new Pen(sel ? Theme.Accent : Theme.Border, sel ? 2f : 1f)) g.DrawRectangle(pen, rect);
            Color tc = dimmed ? Theme.Muted : Theme.Text;
            var line1 = new Rectangle(rect.X + 6, rect.Y + (int)(3 * zoom), rect.Width - 10, (int)(18 * zoom));
            var line2 = new Rectangle(rect.X + 6, rect.Y + (int)(21 * zoom), rect.Width - 10, (int)(17 * zoom));
            const TextFormatFlags fl = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.Left;
            TextRenderer.DrawText(g, n.Title, bold, line1, tc, fl);
            string meta = n.External ? n.Role : $"{n.Role.ToUpperInvariant()}   tid {n.Tid}   {n.RunPct:F0}%";
            TextRenderer.DrawText(g, meta, small, line2, Theme.Muted, fl);
        }
    }

    private static bool edge_Is(GEdge e, GNode n) => ReferenceEquals(e.From, n) || ReferenceEquals(e.To, n);

    private static string FormatRate(double perSec) => perSec >= 100 ? $"{perSec:F0}/s" : $"{perSec:F1}/s";

    private (PointF From, PointF To, bool Forward) Anchors(GEdge e)
    {
        var a = e.From; var b = e.To;
        float aw = WakeGraph.NodeW, h = WakeGraph.NodeH / 2;
        if (b.X > a.X + aw * 0.5f) return (ToScreen(a.X + aw, a.Y + h), ToScreen(b.X, b.Y + h), true);
        if (b.X + aw * 0.5f < a.X) return (ToScreen(a.X, a.Y + h), ToScreen(b.X + aw, b.Y + h), true);
        return (ToScreen(a.X + aw, a.Y + h), ToScreen(b.X + aw, b.Y + h), false);
    }
}
