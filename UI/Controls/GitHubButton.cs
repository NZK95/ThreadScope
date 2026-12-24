using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed class GitHubButton : Control
{
    public const string Url = "https://github.com/NZK95";

    private static readonly float[] Start = { 8.000f, 0.000f };
    private static readonly float[] Seg =
    {
        3.580f, 0.000f, 0.000f, 3.580f, 0.000f, 8.000f,
        0.000f, 11.540f, 2.290f, 14.530f, 5.470f, 15.590f,
        5.870f, 15.660f, 6.020f, 15.420f, 6.020f, 15.210f,
        6.020f, 15.020f, 6.010f, 14.390f, 6.010f, 13.720f,
        4.000f, 14.090f, 3.480f, 13.230f, 3.320f, 12.780f,
        3.230f, 12.550f, 2.840f, 11.840f, 2.500f, 11.650f,
        2.220f, 11.500f, 1.820f, 11.130f, 2.490f, 11.120f,
        3.120f, 11.110f, 3.570f, 11.700f, 3.720f, 11.940f,
        4.440f, 13.150f, 5.590f, 12.810f, 6.050f, 12.600f,
        6.120f, 12.080f, 6.330f, 11.730f, 6.560f, 11.530f,
        4.780f, 11.330f, 2.920f, 10.640f, 2.920f, 7.580f,
        2.920f, 6.710f, 3.230f, 5.990f, 3.740f, 5.430f,
        3.660f, 5.230f, 3.380f, 4.410f, 3.820f, 3.310f,
        3.820f, 3.310f, 4.490f, 3.100f, 6.020f, 4.130f,
        6.660f, 3.950f, 7.340f, 3.860f, 8.020f, 3.860f,
        8.700f, 3.860f, 9.380f, 3.950f, 10.020f, 4.130f,
        11.550f, 3.090f, 12.220f, 3.310f, 12.220f, 3.310f,
        12.660f, 4.410f, 12.380f, 5.230f, 12.300f, 5.430f,
        12.810f, 5.990f, 13.120f, 6.700f, 13.120f, 7.580f,
        13.120f, 10.650f, 11.250f, 11.330f, 9.470f, 11.530f,
        9.760f, 11.780f, 10.010f, 12.260f, 10.010f, 13.010f,
        10.010f, 14.080f, 10.000f, 14.940f, 10.000f, 15.210f,
        10.000f, 15.420f, 10.150f, 15.670f, 10.550f, 15.590f,
        13.806f, 14.491f, 15.999f, 11.437f, 16.000f, 8.000f,
        16.000f, 3.580f, 12.420f, 0.000f, 8.000f, 0.000f,
    };

    private bool hover;
    private static PointF[]? polygon;

    public GitHubButton()
    {
        Width = 34;
        Height = 32;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        MouseEnter += (_, _) => { hover = true; Invalidate(); };
        MouseLeave += (_, _) => { hover = false; Invalidate(); };
        Click += (_, _) => Open();
    }

    public static void Open()
    {
        try { Process.Start(new ProcessStartInfo(Url) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Write("GitHub link: " + ex.Message); }
    }

    private static PointF[] Polygon()
    {
        if (polygon != null) return polygon;
        var pts = new List<PointF> { new(Start[0], Start[1]) };
        float x0 = Start[0], y0 = Start[1];
        for (int i = 0; i + 5 < Seg.Length; i += 6)
        {
            float x1 = Seg[i], y1 = Seg[i + 1], x2 = Seg[i + 2], y2 = Seg[i + 3], x3 = Seg[i + 4], y3 = Seg[i + 5];
            for (int k = 1; k <= 12; k++)
            {
                float t = k / 12f, u = 1 - t;
                pts.Add(new PointF(u * u * u * x0 + 3 * u * u * t * x1 + 3 * u * t * t * x2 + t * t * t * x3,
                                   u * u * u * y0 + 3 * u * u * t * y1 + 3 * u * t * t * y2 + t * t * t * y3));
            }
            x0 = x3; y0 = y3;
        }
        return polygon = pts.ToArray();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Panel);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float size = Math.Min(Width, Height) - 8;
        float scale = size / 16f;
        float ox = (Width - size) / 2f, oy = (Height - size) / 2f;
        var src = Polygon();
        var pts = new PointF[src.Length];
        for (int i = 0; i < src.Length; i++) pts[i] = new PointF(ox + src[i].X * scale, oy + src[i].Y * scale);
        using var brush = new SolidBrush(hover ? Theme.Text : Theme.Muted);
        g.FillPolygon(brush, pts);
    }
}
