using System.Globalization;
using System.Text;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed class InspProc
{
    public int Pid;
    public string Name = "";
    public double RunMs;
    public override string ToString() => $"{Name} ({Pid})  {RunMs:F0} ms";
}

internal sealed partial class MainForm
{
    private readonly ComboBox cbInspProc = new();
    private readonly TextBox tbInspFilter = new();
    private readonly BufferedListView lvInspThreads = new();
    private readonly ColumnSorter sortInspThreads = new();
    private readonly BufferedListView lvInsp = new();
    private readonly ColumnSorter sortInsp = new();
    private readonly ComboBox cbInspSection = new();
    private readonly Label lblInspTitle = new();
    private readonly Label lblInspNote = new();
    private readonly TimelinePanel timeline = new();
    private List<ListViewItem> inspAll = new();
    private Inspection? insp;
    private int inspSerial, inspFillSerial;
    private uint pendingInspectTid;
    private bool inspFilling;

    private Panel BuildInspectorPage()
    {
        var page = new Panel();

        cbInspProc.DropDownStyle = ComboBoxStyle.DropDownList;
        cbInspProc.Width = 280;
        cbInspProc.SelectedIndexChanged += (_, _) => { if (!inspFilling) FillInspThreads(); };
        tbInspFilter.Width = 240;
        tbInspFilter.Margin = new Padding(2, 5, 2, 0);
        tbInspFilter.TextChanged += (_, _) => ApplyInspFilter();

        var leftBar = Toolbar();
        leftBar.Controls.Add(Lbl("Process"));
        leftBar.Controls.Add(cbInspProc);
        leftBar.Controls.Add(Lbl("Search"));
        Cue.Set(tbInspFilter, "Search: TID, name, module, symbol...");
        leftBar.Controls.Add(tbInspFilter);

        lvInspThreads.Dock = DockStyle.Fill;
        SetColumns(lvInspThreads, sortInspThreads,
            ("TID", 60, true), ("Thread", 330, false), ("Role", 120, false), ("Run ms", 74, true), ("Preempted", 84, true),
            ("p99 us", 64, true), ("Wakes in/s", 84, true), ("Wakes out/s", 90, true), ("ISR+DPC ms", 90, true));
        HookSorting(lvInspThreads, sortInspThreads);
        lvInspThreads.SelectedIndexChanged += (_, _) => OnInspThreadSelected();

        var left = new Panel { Dock = DockStyle.Left, Width = 1040 };
        left.Controls.Add(lvInspThreads);
        left.Controls.Add(leftBar);

        cbInspSection.DropDownStyle = ComboBoxStyle.DropDownList;
        cbInspSection.Width = 240;
        cbInspSection.Items.AddRange(InspectorReport.SectionNames.Cast<object>().ToArray());
        cbInspSection.SelectedIndex = 0;
        SetupSectionPicker();
        var btnCopy = new Button { Text = "Copy report", Width = 110, Height = 28 };
        btnCopy.Click += (_, _) =>
        {
            if (insp == null) { status.Text = "Select a thread first."; return; }
            try { Clipboard.SetText(InspectorReport.TextReport(insp)); status.Text = "Full thread report copied as text."; }
            catch (Exception ex) { status.Text = "Clipboard: " + ex.Message; }
        };
        lblInspTitle.AutoSize = true;
        lblInspTitle.Margin = new Padding(10, 9, 2, 0);
        lblInspNote.AutoSize = true;
        lblInspNote.Margin = new Padding(10, 9, 2, 0);
        lblInspNote.Tag = "muted";

        var secBar = Toolbar();
        secBar.Controls.Add(Lbl("Section"));
        secBar.Controls.Add(cbInspSection);
        secBar.Controls.Add(btnCopy);
        var btnCmp = new Button { Text = "Compare...", Width = 100, Height = 28 };
        btnCmp.Click += (_, _) => OpenCompare(insp?.Tid ?? 0);
        secBar.Controls.Add(btnCmp);
        var btnBig = new Button { Text = "Expand timeline", Width = 140, Height = 28 };
        btnBig.Click += (_, _) => OpenTimeline();
        secBar.Controls.Add(btnBig);
        secBar.Controls.Add(lblInspTitle);

        var noteBar = new Panel { Dock = DockStyle.Bottom, Height = 26 };
        noteBar.Controls.Add(lblInspNote);

        timeline.Dock = DockStyle.Top;
        timeline.Height = 270;
        timeline.Cursor = Cursors.Cross;
        timeline.DoubleClick += (_, _) => OpenTimeline();

        lvInsp.Dock = DockStyle.Fill;
        HookSorting(lvInsp, sortInsp);

        var right = new Panel { Dock = DockStyle.Fill };
        right.Controls.Add(lvInsp);
        right.Controls.Add(noteBar);
        right.Controls.Add(secBar);
        right.Controls.Add(timeline);

        page.Controls.Add(right);
        page.Controls.Add(left);
        return page;
    }

    private void OpenTimeline()
    {
        if (timeline.Data == null) { status.Text = "Select a thread first."; return; }
        new TimelineForm(timeline.Data).Show(this);
    }

    private int lastSection;

    private void SetupSectionPicker()
    {
        cbInspSection.DrawMode = DrawMode.OwnerDrawFixed;
        cbInspSection.ItemHeight = Font.Height + 2;
        cbInspSection.DropDownWidth = 520;
        cbInspSection.MaxDropDownItems = 20;
        cbInspSection.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            string name = (string)cbInspSection.Items[e.Index]!;
            string why = InspectorReport.Unavailable(name);
            bool hot = why.Length == 0 && (e.State & DrawItemState.Selected) != 0;
            using (var b = new System.Drawing.SolidBrush(hot ? Theme.Selection : Theme.Surface)) e.Graphics.FillRectangle(b, e.Bounds);
            TextRenderer.DrawText(e.Graphics, why.Length == 0 ? name : $"{name}  (unavailable: {why})", e.Font, e.Bounds,
                why.Length == 0 ? Theme.Text : Theme.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        };
        cbInspSection.SelectedIndexChanged += (_, _) =>
        {
            string why = InspectorReport.Unavailable(cbInspSection.SelectedItem as string ?? "");
            if (why.Length > 0) { status.Text = "This section is unavailable: " + why + "."; cbInspSection.SelectedIndex = lastSection; return; }
            lastSection = cbInspSection.SelectedIndex;
            ShowInspSection();
        };
    }

    private void InspectThread(uint tid, int pid)
    {
        if (etw == null)
        {
            status.Text = "Record ETW first: the inspector works on the last ETW recording.";
            ShowTab(2);
            return;
        }
        if (!etw.Stats.ContainsKey(tid) && !etw.Deep.ContainsKey(tid))
        {
            status.Text = $"Thread {tid} did not appear in the last recording (it may have started later or stayed asleep the whole time).";
            return;
        }
        pendingInspectTid = tid;
        int ownerPid = etw.PidOf(tid);
        if (ownerPid <= 0) ownerPid = pid;
        ShowTab(3);
        SelectInspProc(ownerPid);
    }

    private void SelectInspProc(int pid)
    {
        var hit = cbInspProc.Items.Cast<object>().OfType<InspProc>().FirstOrDefault(p => p.Pid == pid);
        if (hit == null) { RefreshInspectorProcs(); hit = cbInspProc.Items.Cast<object>().OfType<InspProc>().FirstOrDefault(p => p.Pid == pid); }
        if (hit == null) return;
        if (!ReferenceEquals(cbInspProc.SelectedItem, hit)) cbInspProc.SelectedItem = hit;
        else FillInspThreads();
    }

    private void RefreshInspectorProcs()
    {
        if (etw == null) return;
        var byPid = new Dictionary<int, double>();
        foreach (var (tid, st) in etw.Stats)
        {
            if (tid == 0) continue;
            int pid = etw.PidOf(tid);
            if (pid <= 0) continue;
            byPid[pid] = byPid.GetValueOrDefault(pid) + st.RunUs.Take(etw.CpuCount).Sum() / 1000.0;
        }
        inspFilling = true;
        try
        {
            cbInspProc.Items.Clear();
            var list = byPid.Where(k => k.Value >= 1).OrderByDescending(k => k.Value).Take(80)
                .Select(k => new InspProc { Pid = k.Key, Name = etw.ProcName(k.Key), RunMs = k.Value }).ToList();
            foreach (var p in list) cbInspProc.Items.Add(p);
            var pick = list.FirstOrDefault(p => etwTarget != null && p.Pid == etwTarget.Pid) ?? list.FirstOrDefault();
            if (pick != null) cbInspProc.SelectedItem = pick;
        }
        finally { inspFilling = false; }
        FillInspThreads();
    }

    private void FillInspThreads()
    {
        var res = etw;
        if (res == null || cbInspProc.SelectedItem is not InspProc proc) return;
        int serial = ++inspFillSerial;
        status.Text = "Loading threads...";
        var known = etwTargetRows.ToList();
        var roles = etwRoles.ToDictionary(k => k.Key, k => k.Value.Role);
        int tgtPid = etwTarget?.Pid ?? -1;
        string tgtName = etwTarget?.Name ?? "";

        Task.Run(() =>
        {
            using var lab = new ThreadLabeler();
            var list = new List<ListViewItem>();
            double secs = Math.Max(1, res.Seconds);
            foreach (var (tid, st) in res.Stats)
            {
                if (tid == 0 || res.PidOf(tid) != proc.Pid) continue;
                double runMs = st.RunUs.Take(res.CpuCount).Sum() / 1000.0;
                if (runMs <= 0 && st.WakesIn + st.WakesOut == 0) continue;
                var row = known.FirstOrDefault(r => r.Tid == tid) ?? lab.GetRow(tid, proc.Pid, proc.Name);
                if (row.Role.Length == 0 && roles.TryGetValue(tid, out var rr)) row = WithRole(row, rr);
                string role = roles.TryGetValue(tid, out var er) ? er : row.Role;
                res.Deep.TryGetValue(tid, out var dp);
                var item = new ListViewItem(new[]
                {
                    tid.ToString(), row.Name.Length == 0 && row.Start.Length == 0 && role.Length > 0 ? $"Empty<{role}>" : ThreadLabeler.FormatNoTid(row), role, runMs.ToString("F0", CultureInfo.InvariantCulture),
                    st.Preempted.ToString(), st.Lat.Percentile(0.99).ToString("F0", CultureInfo.InvariantCulture),
                    (st.WakesIn / secs).ToString("F0", CultureInfo.InvariantCulture), (st.WakesOut / secs).ToString("F0", CultureInfo.InvariantCulture),
                    dp == null ? "" : ((dp.IsrUs + dp.DpcUs) / 1000.0).ToString("F1", CultureInfo.InvariantCulture),
                }) { Tag = row };
                if (row.Name.Length > 0)
                {
                    item.UseItemStyleForSubItems = false;
                    item.SubItems[1].ForeColor = System.Drawing.Color.Orange;
                }
                list.Add(item);
            }
            BeginInvoke(new Action(() =>
            {
                if (serial != inspFillSerial || etw != res) return;
                inspAll = list;
                ApplyInspFilter();
                status.Text = $"{list.Count} threads of {proc.Name} in the last recording. Select one.";
                if (pendingInspectTid != 0)
                {
                    uint want = pendingInspectTid;
                    pendingInspectTid = 0;
                    var it = lvInspThreads.Items.Cast<ListViewItem>().FirstOrDefault(i => i.Tag is ThreadRow r && r.Tid == want);
                    if (it != null) { foreach (ListViewItem s in lvInspThreads.SelectedItems.Cast<ListViewItem>().ToList()) s.Selected = false; it.Selected = true; it.EnsureVisible(); }
                }
            }));
        });
    }

    private static ThreadRow WithRole(ThreadRow row, string role)
    {
        var c = row.Clone();
        c.Role = role;
        return c;
    }

    private void ApplyInspFilter()
    {
        string f = tbInspFilter.Text.Trim();
        lvInspThreads.BeginUpdate();
        try
        {
            lvInspThreads.Items.Clear();
            foreach (var it in inspAll)
            {
                if (f.Length > 0 && !(it.SubItems[1].Text.Contains(f, StringComparison.OrdinalIgnoreCase) || it.SubItems[2].Text.Contains(f, StringComparison.OrdinalIgnoreCase) ||
                                      it.SubItems[0].Text.Contains(f))) continue;
                lvInspThreads.Items.Add(it);
            }
            sortInspThreads.Column = 3;
            sortInspThreads.Ascending = false;
            lvInspThreads.Sort();
            ShowSortArrow(lvInspThreads, sortInspThreads);
        }
        finally { lvInspThreads.EndUpdate(); }
    }

    private void OnInspThreadSelected()
    {
        if (lvInspThreads.SelectedItems.Count != 1 || lvInspThreads.SelectedItems[0].Tag is not ThreadRow row) return;
        LoadInspection(row.Tid);
    }

    private void LoadInspection(uint tid)
    {
        var res = etw;
        if (res == null) return;
        int serial = ++inspSerial;
        var known = etwTargetRows.ToList();
        lblInspTitle.Text = "Analysing...";
        bool useSym = settings.ResolveSymbols;
        Task.Run(() =>
        {
            using var lab = new ThreadLabeler();
            ThreadRow RowOf(uint t) => known.FirstOrDefault(r => r.Tid == t) ?? lab.GetRow(t, res.PidOf(t), res.ProcName(res.PidOf(t)));
            string Who(uint t)
            {
                if (t == 0) return "interrupt / DPC context (core idle)";
                int p = res.PidOf(t);
                return $"{res.ProcName(p)} [{p}]: {ThreadLabeler.Format(RowOf(t))}";
            }
            bool HasName(uint t) => t != 0 && RowOf(t).Name.Length > 0;
            var frames = new FrameResolver(useSym ? sym : null);
            int owner = res.PidOf(tid);
            var result = InspectorReport.Build(res, tid, Who, HasName, a => frames.Format(owner, a));
            BeginInvoke(new Action(() =>
            {
                if (serial != inspSerial || etw != res) return;
                insp = result;
                timeline.SetData(result);
                lblInspTitle.Text = result.Title;
                ShowInspSection();
            }));
        });
    }

    private void ShowInspSection()
    {
        lblInspNote.Text = "";
        lvInsp.BeginUpdate();
        try
        {
            lvInsp.Items.Clear();
            int idx = cbInspSection.SelectedIndex;
            if (insp == null || idx < 0 || idx >= insp.Sections.Count) return;
            var sec = insp.Sections[idx];
            SetColumns(lvInsp, sortInsp, sec.Cols);
            ShowSortArrow(lvInsp, sortInsp);
            for (int i = 0; i < sec.Rows.Count; i++)
            {
                var item = new ListViewItem(sec.Rows[i]);
                lvInsp.Items.Add(item);
            }
            lblInspNote.Text = sec.Note;
        }
        finally { lvInsp.EndUpdate(); }
    }
}
