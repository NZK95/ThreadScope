using System.Drawing;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed class CoreCards : Control
{
    public CoreSample[] Samples = Array.Empty<CoreSample>();
    public LiveCore[]? Live;
    public double LiveSeconds = 1;
    public ThreadNames Names = new();
    public string LiveNote = "";
    public int Selected;
    public event Action<int>? CoreSelected;

    private static readonly Color CUser = Color.FromArgb(86, 144, 232), CKernel = Color.FromArgb(62, 190, 170),
        CDpc = Color.FromArgb(240, 164, 52), CIsr = Color.FromArgb(232, 82, 82);
    private const int CardH = 188, Gap = 8;

    public CoreCards()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    private int Cols => Math.Max(1, Math.Min(Samples.Length, (ClientRectangle.Width - Gap) / 300));
    private int Rows => Samples.Length == 0 ? 1 : (Samples.Length + Cols - 1) / Cols;
    public int WantedHeight => Rows * (CardH + Gap) + Gap;

    private Rectangle CardRect(int i)
    {
        int cols = Cols;
        int w = (ClientRectangle.Width - Gap * (cols + 1)) / cols;
        return new Rectangle(Gap + (i % cols) * (w + Gap), Gap + (i / cols) * (CardH + Gap), w, CardH);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        for (int i = 0; i < Samples.Length; i++)
            if (CardRect(i).Contains(e.Location)) { Selected = i; Invalidate(); CoreSelected?.Invoke(i); return; }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Window);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var bold = new Font(Font, FontStyle.Bold);
        using var small = new Font(Font.FontFamily, Math.Max(7f, Font.Size - 1f));
        for (int i = 0; i < Samples.Length; i++)
        {
            var r = CardRect(i);
            var s = Samples[i];
            using (var bg = new SolidBrush(Theme.Panel)) g.FillRectangle(bg, r);
            using (var pen = new Pen(i == Selected ? Color.FromArgb(96, 156, 255) : Theme.Border, i == Selected ? 2 : 1))
                g.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);

            int x = r.X + 10, w = r.Width - 20, y = r.Y + 8;
            TextRenderer.DrawText(g, $"CPU {i}", bold, new Point(x, y), Theme.Text);
            string freq = s.MHz > 0 ? $"{s.MHz / 1000.0:F2} GHz" : "";
            TextRenderer.DrawText(g, freq, Font, new Rectangle(x, y, w, 20), Theme.Muted, TextFormatFlags.Right);
            TextRenderer.DrawText(g, $"{s.Load:F0}%", bold, new Rectangle(x, y, w, 20), Theme.Text, TextFormatFlags.HorizontalCenter);

            y += 26;
            var bar = new Rectangle(x, y, w, 12);
            using (var b0 = new SolidBrush(Theme.Surface)) g.FillRectangle(b0, bar);
            double cx = bar.X;
            foreach (var (val, col) in new[] { (s.User, CUser), (s.Kernel, CKernel), (s.Dpc, CDpc), (s.Isr, CIsr) })
            {
                double ww = bar.Width * val / 100.0;
                if (ww < 0.5) continue;
                using var b = new SolidBrush(col);
                g.FillRectangle(b, (float)cx, bar.Y, (float)ww, bar.Height);
                cx += ww;
            }

            y += 18;
            var hist = new Rectangle(x, y, w, 30);
            using (var hb = new SolidBrush(Theme.Surface)) g.FillRectangle(hb, hist);
            if (s.History.Count > 1)
            {
                var pts = new PointF[s.History.Count];
                for (int k = 0; k < pts.Length; k++)
                    pts[k] = new PointF(hist.X + hist.Width * k / 59f, hist.Bottom - (float)(hist.Height * s.History[k] / 100.0));
                using var pen = new Pen(CUser, 1.5f);
                g.DrawLines(pen, pts);
            }

            y += 36;
            TextRenderer.DrawText(g, $"ISR {s.Isr:F1}%  DPC {s.Dpc:F1}%  {FormatRate(s.IntPerSec)} int/s", small, new Rectangle(x, y, w, 16), Theme.Muted, TextFormatFlags.EndEllipsis);

            y += 18;
            if (Live != null && i < Live.Length)
            {
                var c = Live[i];
                string now = c.Cur == 0 ? "idle" : $"{Names.Label(c.Cur)} (prio {c.CurPrio})";
                TextRenderer.DrawText(g, "now: " + now, small, new Rectangle(x, y, w, 16), Theme.Text, TextFormatFlags.EndEllipsis);
                y += 17;
                int shown = 0;
                foreach (var (tid, t) in c.Threads.Where(kv => kv.Key != 0).OrderByDescending(kv => kv.Value.RunUs).Take(3).Select(kv => (kv.Key, kv.Value)))
                {
                    double pct = 100.0 * t.RunUs / (LiveSeconds * 1_000_000.0);
                    if (pct < 0.5) break;
                    TextRenderer.DrawText(g, $"{pct,3:F0}%  {Names.Label(tid)}", small, new Rectangle(x, y, w, 16), Theme.Muted, TextFormatFlags.EndEllipsis);
                    y += 16; shown++;
                }
                y = r.Bottom - 22;
                double avg = c.WaitCount > 0 ? (double)c.WaitSumUs / c.WaitCount : 0;
                TextRenderer.DrawText(g, $"{FormatRate(c.Switches / LiveSeconds)} switches/s   wait avg {avg:F0} us  max {c.WaitMaxUs} us", small,
                    new Rectangle(x, y, w, 16), Theme.Muted, TextFormatFlags.EndEllipsis);
            }
            else TextRenderer.DrawText(g, LiveNote, small, new Rectangle(x, y, w, 40), Theme.Muted, TextFormatFlags.WordBreak);
        }
    }

    internal static string FormatRate(double v) => v >= 1000 ? $"{v / 1000:F1}k" : $"{v:F0}";
}
