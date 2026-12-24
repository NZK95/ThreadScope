using System.Drawing;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed class CompareForm : Form
{
    private readonly bool dark;
    private List<RecordingSnapshot> snaps;
    private readonly ComboBox cbA = new(), cbB = new(), cbThread = new();
    private readonly BufferedListView lv = new();
    private readonly Label lblSummary = new();
    private bool filling;
    private List<(string Key, string Title)> threadItems = new();

    public CompareForm(bool dark, uint preferTid)
    {
        Font = UiFont.Current;
        this.dark = dark;
        Text = "ThreadScope - Compare recordings";
        Width = 1180;
        Height = 820;
        StartPosition = FormStartPosition.CenterParent;
        snaps = SnapshotStore.LoadAll();

        cbA.DropDownStyle = ComboBoxStyle.DropDownList; cbA.Width = 380;
        cbB.DropDownStyle = ComboBoxStyle.DropDownList; cbB.Width = 380;
        cbThread.DropDownStyle = ComboBoxStyle.DropDownList; cbThread.Width = 520;

        var bar1 = Bar();
        bar1.Controls.Add(Lbl("A (baseline)"));
        bar1.Controls.Add(cbA);
        bar1.Controls.Add(Lbl("B"));
        bar1.Controls.Add(cbB);
        var swap = new Button { Text = "Swap", Width = 70, Height = 28 };
        swap.Click += (_, _) => { int a = cbA.SelectedIndex; filling = true; cbA.SelectedIndex = cbB.SelectedIndex; cbB.SelectedIndex = a; filling = false; FillThreads(null); };
        bar1.Controls.Add(swap);

        var bar2 = Bar();
        bar2.Controls.Add(Lbl("Thread"));
        bar2.Controls.Add(cbThread);
        var copy = new Button { Text = "Copy", Width = 80, Height = 28 };
        copy.Click += (_, _) => CopyText();
        var rename = new Button { Text = "Rename A/B...", Width = 120, Height = 28 };
        rename.Click += (_, _) => RenameSnap();
        var del = new Button { Text = "Delete...", Width = 90, Height = 28 };
        del.Click += (_, _) => DeleteSnap();
        bar2.Controls.Add(copy);
        bar2.Controls.Add(rename);
        bar2.Controls.Add(del);

        lblSummary.Dock = DockStyle.Top; lblSummary.Height = 30; lblSummary.Padding = new Padding(10, 7, 0, 0); lblSummary.Tag = "muted";

        lv.Dock = DockStyle.Fill;
        lv.FullRowSelect = true;
        lv.Columns.Add("Metric", 320);
        lv.Columns.Add("A", 190);
        lv.Columns.Add("B", 190);
        lv.Columns.Add("Change (B - A)", 110);
        lv.Columns.Add("%", 70);
        lv.Columns.Add("Verdict", 90);

        Controls.Add(lv);
        Controls.Add(lblSummary);
        Controls.Add(bar2);
        Controls.Add(bar1);
        Theme.Apply(this, dark);

        FillSnapCombos(preferTid);
        cbA.SelectedIndexChanged += (_, _) => { if (!filling) FillThreads(null); };
        cbB.SelectedIndexChanged += (_, _) => { if (!filling) FillThreads(null); };
        cbThread.SelectedIndexChanged += (_, _) => { if (!filling) Render(); };
    }

    private static FlowLayoutPanel Bar() => new() { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 6, 8, 6), WrapContents = true };
    private static Label Lbl(string t) => new() { Text = t, AutoSize = true, Margin = new Padding(8, 9, 2, 0) };

    private void FillSnapCombos(uint preferTid)
    {
        filling = true;
        cbA.Items.Clear(); cbB.Items.Clear();
        foreach (var s in snaps) { cbA.Items.Add(s.Display); cbB.Items.Add(s.Display); }
        if (snaps.Count >= 2) { cbB.SelectedIndex = 0; cbA.SelectedIndex = 1; }
        else if (snaps.Count == 1) { cbA.SelectedIndex = 0; cbB.SelectedIndex = 0; }
        filling = false;
        string? prefer = null;
        if (preferTid != 0 && snaps.Count > 0)
            prefer = snaps[0].Threads.Values.FirstOrDefault(t => t.Tid == preferTid)?.Key;
        FillThreads(prefer);
        if (snaps.Count < 2) lblSummary.Text = "Record twice (ETW tab, label each recording) to compare. Recordings are kept in the \"recordings\" folder next to the program.";
    }

    private bool IsOverview => cbThread.SelectedIndex >= 0 && cbThread.SelectedIndex < threadItems.Count && threadItems[cbThread.SelectedIndex].Key.Length == 0;

    private RecordingSnapshot? Sel(ComboBox cb) => cb.SelectedIndex >= 0 && cb.SelectedIndex < snaps.Count ? snaps[cb.SelectedIndex] : null;

    private void FillThreads(string? preferKey)
    {
        var a = Sel(cbA); var b = Sel(cbB);
        string? keep = preferKey ?? (cbThread.SelectedIndex >= 0 && cbThread.SelectedIndex < threadItems.Count ? threadItems[cbThread.SelectedIndex].Key : null);
        filling = true;
        cbThread.Items.Clear();
        threadItems = new();
        if (a != null && b != null)
        {
            threadItems.Add(("", "All threads (overview)"));
            cbThread.Items.Add("All threads (overview)");
            foreach (var m in a.Threads.Values.Where(t => b.Threads.ContainsKey(t.Key)).OrderByDescending(t => t.RunMs))
            {
                string title = (m.Role.Length > 0 ? $"[{m.Role}] " : "") + m.Title + $"   ({m.RunMs:F0} ms)";
                threadItems.Add((m.Key, title));
                cbThread.Items.Add(title);
            }
        }
        int idx = keep == null ? -1 : threadItems.FindIndex(t => t.Key == keep);
        if (idx < 0 && threadItems.Count > 0) idx = 0;
        if (idx >= 0) cbThread.SelectedIndex = idx;
        filling = false;
        Render();
    }

    private (RecordingSnapshot? A, RecordingSnapshot? B, ThreadMetrics? MA, ThreadMetrics? MB) Current()
    {
        var a = Sel(cbA); var b = Sel(cbB);
        if (a == null || b == null || cbThread.SelectedIndex < 0 || cbThread.SelectedIndex >= threadItems.Count) return (a, b, null, null);
        string key = threadItems[cbThread.SelectedIndex].Key;
        if (key.Length == 0) return (a, b, null, null);
        a.Threads.TryGetValue(key, out var ma);
        b.Threads.TryGetValue(key, out var mb);
        return (a, b, ma, mb);
    }

    private void Render()
    {
        lv.BeginUpdate();
        try
        {
            lv.Items.Clear();
            var (a, b, ma, mb) = Current();
            if (a == null || b == null) return;
            if (ReferenceEquals(a, b)) { lblSummary.Text = "A and B are the same recording: pick two different ones."; return; }
            string summary;
            var rows = IsOverview ? CompareReport.BuildOverview(a, b, out summary) : CompareReport.Build(ma, mb, Math.Max(a.CpuCount, b.CpuCount), out summary);
            lblSummary.Text = summary;
            foreach (var r in rows)
            {
                var it = new ListViewItem(new[] { r.Metric, r.A, r.B, r.Change, r.Percent, r.Verdict });
                bool header = r.Metric.StartsWith("--") && r.A.Length == 0 && r.B.Length == 0;
                it.ForeColor = header ? Theme.Muted : r.Kind switch { 1 => Color.FromArgb(110, 205, 120), -1 => Color.FromArgb(240, 110, 100), 2 => Theme.Muted, _ => Theme.Text };
                lv.Items.Add(it);
            }
        }
        finally { lv.EndUpdate(); }
    }

    private void CopyText()
    {
        var (a, b, ma, mb) = Current();
        if (a == null || b == null) return;
        string summary;
        List<CompareRow> rows;
        string who;
        if (IsOverview) { rows = CompareReport.BuildOverview(a, b, out summary); who = "all threads"; }
        else
        {
            if (ma == null || mb == null) return;
            rows = CompareReport.Build(ma, mb, Math.Max(a.CpuCount, b.CpuCount), out summary);
            who = ma.Title;
        }
        try { Clipboard.SetText(CompareReport.AsText(a.Display, b.Display, who, rows, summary)); lblSummary.Text = "Copied. " + summary; }
        catch (Exception ex) { lblSummary.Text = "Clipboard: " + ex.Message; }
    }

    private void RenameSnap()
    {
        var pick = Msg.Show(this, "Rename A (Yes) or B (No)?", "Rename recording", MessageBoxButtons.YesNoCancel);
        if (pick == DialogResult.Cancel) return;
        var s = pick == DialogResult.Yes ? Sel(cbA) : Sel(cbB);
        if (s == null) return;
        using var dlg = new PromptForm("Recording label", "Label of this recording (for example: aff 5-6, ideal 5):", s.Label, dark);
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Value.Length == 0) return;
        s.Label = dlg.Value;
        SnapshotStore.Save(s);
        int a = cbA.SelectedIndex, b = cbB.SelectedIndex;
        FillSnapCombos(0);
        filling = true; cbA.SelectedIndex = a; cbB.SelectedIndex = b; filling = false;
        FillThreads(null);
    }

    private void DeleteSnap()
    {
        var pick = Msg.Show(this, "Delete recording A (Yes) or B (No)?", "Delete recording", MessageBoxButtons.YesNoCancel);
        if (pick == DialogResult.Cancel) return;
        var s = pick == DialogResult.Yes ? Sel(cbA) : Sel(cbB);
        if (s == null) return;
        SnapshotStore.Delete(s);
        snaps = SnapshotStore.LoadAll();
        FillSnapCombos(0);
    }
}
