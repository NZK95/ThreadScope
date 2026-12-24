using System.Drawing;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed class GraphForm : Form
{
    private readonly GraphCanvas canvas = new();
    private readonly ComboBox cbMin = new();
    private readonly CheckBox chkExt = new();
    private readonly Label lblInfo = new();
    private readonly Func<double, bool, WakeGraph> build;
    private readonly Action<uint, int> inspect;
    private readonly int pid;
    private bool loading = true;

    public GraphForm(bool dark, string title, int pid, Func<double, bool, WakeGraph> build, Action<uint, int> inspect)
    {
        Font = UiFont.Current;
        this.build = build; this.inspect = inspect; this.pid = pid;
        Text = "ThreadScope - Wake graph - " + title;
        Width = 1400; Height = 860;
        StartPosition = FormStartPosition.CenterParent;

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 6, 8, 6), WrapContents = true };
        cbMin.DropDownStyle = ComboBoxStyle.DropDownList;
        cbMin.Width = 90;
        cbMin.Items.AddRange(new object[] { "1", "5", "20", "100", "500" });
        cbMin.SelectedIndex = 2;
        chkExt.Text = "Other processes and interrupts";
        chkExt.AutoSize = true;
        chkExt.Checked = true;
        chkExt.Margin = new Padding(12, 6, 6, 0);
        var fit = new Button { Text = "Fit", Width = 70, Height = 28 };
        fit.Click += (_, _) => canvas.Fit();
        var reset = new Button { Text = "Reset layout", Width = 110, Height = 28 };
        reset.Click += (_, _) => { Rebuild(); };
        bar.Controls.Add(new Label { Text = "Min wakes per s", AutoSize = true, Margin = new Padding(4, 9, 2, 0) });
        bar.Controls.Add(cbMin);
        bar.Controls.Add(chkExt);
        bar.Controls.Add(fit);
        bar.Controls.Add(reset);
        bar.Controls.Add(new Label { Text = "Drag empty space to pan, wheel to zoom, drag a box to move it, double-click a thread to inspect it.", AutoSize = true, Margin = new Padding(14, 9, 0, 0), Tag = "muted" });

        lblInfo.Dock = DockStyle.Bottom; lblInfo.Height = 50; lblInfo.Padding = new Padding(10, 8, 10, 0); lblInfo.Tag = "muted";
        lblInfo.Text = "Click a thread to see its wake-ups; arrows run from the waker to the thread it wakes. Cyan = woken from an interrupt (DPC).";

        canvas.Dock = DockStyle.Fill;
        canvas.SelectionChanged += OnSelect;
        canvas.NodeOpened += n => this.inspect(n.Tid, this.pid);
        cbMin.SelectedIndexChanged += (_, _) => { if (!loading) Rebuild(); };
        chkExt.CheckedChanged += (_, _) => { if (!loading) Rebuild(); };

        Controls.Add(canvas);
        Controls.Add(lblInfo);
        Controls.Add(bar);
        Theme.Apply(this, dark);
        Shown += (_, _) => { loading = false; Rebuild(); };
    }

    private void Rebuild()
    {
        double min = double.Parse(cbMin.SelectedItem?.ToString() ?? "20", System.Globalization.CultureInfo.InvariantCulture);
        canvas.Graph = build(min, chkExt.Checked);
        canvas.Selected = null;
        canvas.Fit();
        canvas.Invalidate();
        lblInfo.Text = $"{canvas.Graph.Nodes.Count} threads/processes, {canvas.Graph.Edges.Count} links at {min:F0}+ wakes per second. Click a box to see its wake-ups.";
    }

    private void OnSelect(GNode? n)
    {
        if (n == null) { lblInfo.Text = $"{canvas.Graph.Nodes.Count} threads/processes, {canvas.Graph.Edges.Count} links."; return; }
        var inc = canvas.Graph.Edges.Where(e => e.To == n).OrderByDescending(e => e.PerSec).Take(3).Select(e => $"{e.From.Title} {e.PerSec:F0}/s");
        var outg = canvas.Graph.Edges.Where(e => e.From == n).OrderByDescending(e => e.PerSec).Take(3).Select(e => $"{e.To.Title} {e.PerSec:F0}/s");
        lblInfo.Text = (n.External ? n.Title : $"{n.Title}  [{n.Role}]  tid {n.Tid}  -  runs {n.RunPct:F0}% of a core, wakes out {n.OutPerSec:F0}/s, woken {n.InPerSec:F0}/s") +
                       $"\nWoken by: {string.Join(", ", inc.DefaultIfEmpty("-"))}   |   Wakes: {string.Join(", ", outg.DefaultIfEmpty("-"))}";
    }
}
