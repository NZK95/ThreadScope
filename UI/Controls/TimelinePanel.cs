using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed class TimelinePanel : Control
{
    private Inspection? data;
    private int from, count;
    private Point mouse = new(-1, -1);
    private int dragX = -1, dragFrom;

    public bool Zoomable;

    private const int Left0 = 62, Right0 = 12, Head = 22, Title = 18, Axis = 20;
    private const double BadUs = 1000;
    private static readonly Color Bad = Color.FromArgb(235, 87, 87);
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const TextFormatFlags Flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

    public TimelinePanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
    }

    public Inspection? Data => data;
    private int Total => data?.RunPct.Length ?? 0;
    private int PlotW => Math.Max(20, Width - Left0 - Right0);

    public void SetData(Inspection? d)
    {
        data = d;
        ResetZoom();
    }

    public void ResetZoom()
    {
        from = 0;
        count = Total;
        Invalidate();
    }

    private static string Sec(int step) => (step / 10.0).ToString("F1", Inv) + " s";
    private static string Us(double us) => us >= 1000 ? (us / 1000).ToString("0.#", Inv) + " ms" : us.ToString("F0", Inv) + " us";

    private string Summary()
    {
        var bad = Enumerable.Range(0, Total).Where(i => data!.MaxWaitUs[i] >= BadUs).OrderByDescending(i => data!.MaxWaitUs[i]).ToList();
        if (bad.Count == 0)
            return $"No waits for a core of 1 ms or more. Longest: {Us(data!.MaxWaitUs.DefaultIfEmpty(0).Max())}.";
        return $"{bad.Count} moment(s) with a wait of 1 ms or more. Worst: " +
               string.Join(", ", bad.Take(3).Select(i => $"{Us(data!.MaxWaitUs[i])} at {Sec(i)}"));
    }

    private void Draw(Graphics g, string s, Rectangle r, Color c, TextFormatFlags extra = 0) =>
        TextRenderer.DrawText(g, s, Font, r, c, Flags | extra);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using (var b = new SolidBrush(Theme.Panel)) g.FillRectangle(b, ClientRectangle);
        if (data == null || Total == 0 || count <= 0)
        {
            Draw(g, "Select a thread to see its timeline (100 ms steps).", new Rectangle(8, 8, Math.Max(10, Width - 16), 20), Theme.Muted);
            return;
        }

        int plotW = PlotW;
        int free = Math.Max(60, Height - Head - 3 * Title - Axis);
        int h1 = free * 42 / 100, h2 = free * 42 / 100, h3 = free - h1 - h2;
        var cpu = new Rectangle(Left0, Head + Title, plotW, h1);
        var wait = new Rectangle(Left0, cpu.Bottom + Title, plotW, h2);
        var pre = new Rectangle(Left0, wait.Bottom + Title, plotW, h3);

        Draw(g, Summary(), new Rectangle(8, 3, Width - 16, 18), data.MaxWaitUs.Any(w => w >= BadUs) ? Bad : Theme.Text, TextFormatFlags.EndEllipsis);
        Draw(g, "CPU load (% of one core)", new Rectangle(Left0, cpu.Y - Title, plotW, Title), Theme.Muted);
        Draw(g, "Longest wait for a core (red: 1 ms or more)", new Rectangle(Left0, wait.Y - Title, plotW, Title), Theme.Muted);
        int maxPre = Math.Max(1, data.Preempts.DefaultIfEmpty(0).Max());
        Draw(g, $"Times preempted (top = {maxPre})", new Rectangle(Left0, pre.Y - Title, plotW, Title), Theme.Muted);
        using (var b = new SolidBrush(Theme.Window)) { g.FillRectangle(b, cpu); g.FillRectangle(b, wait); g.FillRectangle(b, pre); }

        static double WaitPart(double us) => Math.Min(1, Math.Log10(Math.Max(1, us)) / 5.0);

        using (var grid = new Pen(Theme.Border))
        {
            void Line(Rectangle lane, double part, string label)
            {
                int y = lane.Bottom - (int)(part * lane.Height);
                g.DrawLine(grid, lane.Left, y, lane.Right, y);
                Draw(g, label, new Rectangle(0, y - 7, Left0 - 4, 14), Theme.Muted, TextFormatFlags.Right);
            }
            Line(cpu, 1, "100%"); Line(cpu, 0.5, "50%");
            foreach (var (us, label) in new[] { (10.0, "10 us"), (100.0, "100 us"), (10000.0, "10 ms") }) Line(wait, WaitPart(us), label);
        }
        using (var limit = new Pen(Bad) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash })
        {
            int y = wait.Bottom - (int)(WaitPart(BadUs) * wait.Height);
            g.DrawLine(limit, wait.Left, y, wait.Right, y);
            Draw(g, "1 ms", new Rectangle(0, y - 7, Left0 - 4, 14), Bad, TextFormatFlags.Right);
        }

        using (var run = new SolidBrush(Theme.Accent))
        using (var ok = new SolidBrush(Theme.Muted))
        using (var bad = new SolidBrush(Bad))
        using (var orange = new SolidBrush(Color.FromArgb(240, 160, 60)))
        {
            for (int k = 0; k < count; k++)
            {
                int i = from + k;
                int x = Left0 + (int)((long)k * plotW / count);
                int x2 = Left0 + (int)((long)(k + 1) * plotW / count);
                int w = Math.Max(1, x2 - x - (x2 - x > 3 ? 1 : 0));
                void Bar(Brush b, Rectangle lane, double part)
                {
                    if (part <= 0) return;
                    int h = Math.Max(1, (int)Math.Round(part * lane.Height));
                    g.FillRectangle(b, x, lane.Bottom - h, w, h);
                }
                Bar(run, cpu, Math.Min(100, data.RunPct[i]) / 100.0);
                if (data.MaxWaitUs[i] > 0) Bar(data.MaxWaitUs[i] >= BadUs ? bad : ok, wait, WaitPart(data.MaxWaitUs[i]));
                Bar(orange, pre, data.Preempts[i] / (double)maxPre);
            }
        }

        int ticks = Math.Clamp(plotW / 110, 1, 20);
        for (int t = 0; t <= ticks; t++)
        {
            int x = Left0 + (int)((long)plotW * t / ticks);
            double sec = (from + count * (double)t / ticks) / 10.0;
            Draw(g, sec.ToString("F1", Inv) + " s", new Rectangle(Math.Min(Width - 58, x - 24), pre.Bottom + 3, 60, 16), Theme.Muted);
        }

        DrawTip(g, cpu.Top, pre.Bottom);
    }

    private int StepAt(int x)
    {
        if (count <= 0 || x < Left0 || x >= Left0 + PlotW) return -1;
        return from + (int)((long)(x - Left0) * count / PlotW);
    }

    private void DrawTip(Graphics g, int top, int bottom)
    {
        int i = StepAt(mouse.X);
        if (i < 0 || i >= Total || data == null) return;
        using var p = new Pen(Theme.Muted);
        g.DrawLine(p, mouse.X, top, mouse.X, bottom);
        string[] lines =
        {
            $"{Sec(i)} - {Sec(i + 1)}",
            $"CPU load: {data.RunPct[i].ToString("F0", Inv)}%",
            $"Longest wait: {Us(data.MaxWaitUs[i])}",
            $"Preempted: {data.Preempts[i]} times",
        };
        int lh = Font.Height + 1;
        int w = lines.Max(s => TextRenderer.MeasureText(s, Font).Width) + 12, h = lh * lines.Length + 8;
        int x = mouse.X + 14 + w > Width ? mouse.X - 14 - w : mouse.X + 14;
        int y = Math.Clamp(mouse.Y + 14, 0, Math.Max(0, Height - h - 1));
        using (var b = new SolidBrush(Theme.Surface)) g.FillRectangle(b, x, y, w, h);
        g.DrawRectangle(p, x, y, w, h);
        for (int n = 0; n < lines.Length; n++) Draw(g, lines[n], new Rectangle(x + 6, y + 4 + n * lh, w, lh), Theme.Text);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!Zoomable) return;
        Focus();
        if (e.Button == MouseButtons.Left) { dragX = e.X; dragFrom = from; }
        else if (e.Button == MouseButtons.Right) ResetZoom();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        dragX = -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        mouse = e.Location;
        if (dragX >= 0 && count < Total)
            from = Math.Clamp(dragFrom - (int)((long)(e.X - dragX) * count / PlotW), 0, Total - count);
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!Zoomable || Total == 0) return;
        int under = StepAt(e.X);
        if (under < 0) under = from + count / 2;
        double part = (under - from) / (double)Math.Max(1, count);
        count = Math.Clamp(e.Delta > 0 ? count * 3 / 4 : count * 4 / 3 + 1, Math.Min(10, Total), Total);
        from = Math.Clamp(under - (int)(part * count), 0, Total - count);
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        mouse = new Point(-1, -1);
        Invalidate();
    }
}
