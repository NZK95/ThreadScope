using System.Globalization;
using System.Text;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed partial class MainForm
{
    private readonly NumericUpDown numEtw = new();
    private readonly Button btnEtw = new();
    private readonly CheckBox chkStacks = new();
    private readonly CheckBox chkIntr = new();
    private readonly CheckBox chkExtra = new();
    private readonly ComboBox cbView = new();
    private readonly Label lblEtw = new();
    private readonly BufferedListView lvEtw = new();
    private readonly ColumnSorter sortEtw = new();
    private CancellationTokenSource? etwCts;
    private EtwResult? etw;
    private ProcItem? etwTarget;
    private List<ThreadRow> etwTargetRows = new();

    private static readonly int[] ViewOrder = { 5, 0, 1, 2, 3, 4, 6, 7 };
    private int ViewId => cbView.SelectedIndex >= 0 ? ViewOrder[cbView.SelectedIndex] : 5;

    private Panel BuildEtwPage()
    {
        var page = new Panel();
        numEtw.Minimum = 5; numEtw.Maximum = 120; numEtw.Value = settings.EtwSeconds; numEtw.Width = 60;
        btnEtw.Text = "Record";
        btnEtw.Width = 90; btnEtw.Height = 28; btnEtw.Tag = "primary";
        btnEtw.Click += (_, _) => StartEtw(false);
        chkStacks.Text = "Capture wake stacks";
        chkStacks.AutoSize = true;
        chkStacks.Checked = settings.CaptureStacks;
        chkStacks.Margin = new Padding(10, 6, 6, 0);
        chkIntr.Text = "Interrupts (ISR/DPC)";
        chkIntr.AutoSize = true;
        chkIntr.Checked = settings.CaptureIntr;
        chkIntr.Margin = new Padding(6, 6, 6, 0);
        chkExtra.Text = "Extended data";
        chkExtra.AutoSize = true;
        chkExtra.Checked = settings.CaptureExtra;
        chkExtra.Margin = new Padding(6, 6, 6, 0);
        cbView.DropDownStyle = ComboBoxStyle.DropDownList;
        cbView.Width = 300;
        cbView.Items.AddRange(new object[]
        {
            "Cores and competition",
            "Ready latency",
            "Wake chains inside the game",
            "Background threads that wake the game",
            "CPU by process and core",
            "Wake stacks (needs stack capture)",
            "Interrupts by driver (ISR/DPC)",
            "Interrupts by core (ISR/DPC)",
        });
        cbView.SelectedIndex = 0;
        cbView.SelectedIndexChanged += (_, _) => ShowEtwView();
        lblEtw.AutoSize = true;
        lblEtw.Margin = new Padding(10, 9, 2, 0);
        lblEtw.Tag = "muted";

        var bar = Toolbar();
        AddEtwProcPicker(bar);
        bar.Controls.Add(Lbl("Seconds"));
        bar.Controls.Add(numEtw);
        bar.Controls.Add(btnEtw);
        bar.Controls.Add(chkStacks);
        bar.Controls.Add(chkIntr);
        bar.Controls.Add(chkExtra);
        bar.Controls.Add(Lbl("View"));
        bar.Controls.Add(cbView);
        AddCompareControls(bar);
        bar.Controls.Add(lblEtw);

        lvEtw.Dock = DockStyle.Fill;
        HookSorting(lvEtw, sortEtw);
        var etwMenu = new ContextMenuStrip();
        var miInspect = new ToolStripMenuItem("Inspect this thread");
        miInspect.Click += (_, _) =>
        {
            if (lvEtw.SelectedItems.Count > 0 && lvEtw.SelectedItems[0].Tag is ThreadRow r && r.Tid != 0) InspectThread(r.Tid, r.Pid);
        };
        etwMenu.Items.Add(miInspect);
        lvEtw.ContextMenuStrip = etwMenu;

        page.Controls.Add(lvEtw);
        page.Controls.Add(bar);
        return page;
    }

    private string EtwTag(uint tid, int pid)
    {
        if (etw == null || etwTarget == null || etwTarget.Pid != pid || !etw.Stats.TryGetValue(tid, out var st)) return "";
        double secs = Math.Max(1, etw.Seconds);
        string tag = $"p99 {st.Lat.Percentile(0.99):F0} us, wake out {st.WakesOut / secs:F0}/s in {st.WakesIn / secs:F0}/s";
        if ((st.WakesOut + st.WakesIn) / secs >= 300) tag = "HUB  " + tag;
        return tag;
    }

    private string EtwCores(uint tid, int pid)
    {
        if (etw == null || etwTarget == null || etwTarget.Pid != pid || !etw.Stats.TryGetValue(tid, out var st)) return "";
        double total = st.RunUs.Take(etw.CpuCount).Sum();
        if (total < 1000) return "";
        return string.Join(", ", Enumerable.Range(0, etw.CpuCount)
            .Where(c => st.RunUs[c] > 0)
            .OrderByDescending(c => st.RunUs[c])
            .Take(3)
            .Select(c => $"{c}: {st.RunUs[c] * 100 / total:F0}%"));
    }

    private void StartEtw(bool afterStop)
    {
        if (etwCts != null) { etwCts.Cancel(); return; }
        var chosen = EtwProcToRecord();
        if (chosen == null)
        {
            var r = Msg.Show(this,
                "No process is selected, so the game views will be empty (CPU by process and core still works). Continue?",
                "ThreadScope", MessageBoxButtons.YesNo);
            if (r != DialogResult.Yes) return;
        }

        int secs = (int)numEtw.Value;
        int pid = chosen?.Pid ?? 0;
        bool stacks = chkStacks.Checked;
        bool intr = chkIntr.Checked;
        bool extra = chkExtra.Checked;
        etwCts = new CancellationTokenSource();
        var cts = etwCts;
        btnEtw.Text = "Stop";
        lblEtw.Text = "Starting kernel trace...";
        Task.Run(() =>
        {
            var oc = EtwSession.Record(secs, pid, stacks, intr, extra, cts.Token, s => BeginInvoke(new Action(() => lblEtw.Text = $"Recording {s}/{secs} s")));
            BeginInvoke(new Action(() => EtwFinished(oc, chosen, afterStop)));
        });
    }

    private void EtwFinished(EtwOutcome oc, ProcItem? chosen, bool afterStop)
    {
        etwCts = null;
        btnEtw.Text = "Record";

        if (oc.AlreadyExists)
        {
            lblEtw.Text = "The NT Kernel Logger session is already in use.";
            if (!afterStop)
            {
                var ans = Msg.Show(this,
                    "Another program already owns the \"NT Kernel Logger\" ETW session (System Informer, Process Monitor, WPA...).\n\n" +
                    "Stop that session and record here? The other program stops receiving its ETW data until it is restarted.",
                    "ThreadScope", MessageBoxButtons.YesNo);
                if (ans == DialogResult.Yes)
                {
                    uint rc = EtwSession.StopExisting();
                    Log.Write("StopExisting rc=" + rc);
                    StartEtw(true);
                }
            }
            return;
        }
        if (oc.Error != null || oc.Result == null)
        {
            lblEtw.Text = "ETW failed: " + (oc.Error ?? "no data") + "  (see threadscope.log)";
            return;
        }

        etw = oc.Result;
        SetEtwTarget(chosen);

        lblEtw.Text = $"{etw.Seconds:F0} s: {etw.Events:N0} events, {etw.CSwitches:N0} switches, {etw.Readies:N0} wakes, {etw.Lost} lost" +
                      (etw.StackEvents > 0 ? $", {etw.StackEvents:N0} stacks" : "") +
                      (etw.StackNote.Length > 0 ? "  |  " + etw.StackNote : "") +
                      (etw.CSwitches == 0 ? "  |  no switch events received, see threadscope.log" : "");
        if (chosen != null) SaveSnapshot(etw, chosen);
        RefreshInspectorProcs();
        FillEtwProcs();
        RefreshImpact();
        ShowEtwView();
        SampleThreads();
    }

    private ThreadRow? KnownRow(uint tid) => etwTargetRows.FirstOrDefault(r => r.Tid == tid);

    private void ShowEtwView()
    {
        int view = ViewId;
        etwViewSerial++;
        lvEtw.BeginUpdate();
        try
        {
            lvEtw.Items.Clear();
            switch (view)
            {
                case 0: SetColumns(lvEtw, sortEtw, ("TID", 64, true), ("Thread", 340, false), ("Role", 110, false), ("Samples", 76, true),
                    ("Avg us", 72, true), ("P95 us", 72, true), ("P99 us", 72, true), ("Max us", 82, true), ("Run ms", 82, true),
                    ("Wakes out/s", 96, true), ("Wakes in/s", 90, true), ("Tag", 70, false)); sortEtw.Column = 6; break;
                case 1: SetColumns(lvEtw, sortEtw, ("Waker", 340, false), ("Wakee", 340, false), ("Wakes", 76, true), ("Per s", 76, true)); sortEtw.Column = 2; break;
                case 2: SetColumns(lvEtw, sortEtw, ("Waker process", 170, false), ("Waker thread", 340, false), ("Wakee (game thread)", 340, false),
                    ("Wakes", 76, true), ("Per s", 76, true)); sortEtw.Column = 3; break;
                case 4: SetColumns(lvEtw, sortEtw, ("Wakes", 76, true), ("Per s", 70, true), ("Waker thread", 300, false),
                    ("Woken (game) thread", 300, false), ("Call stack (top user frames)", 700, false)); sortEtw.Column = 0; break;
                case 5: SetColumns(lvEtw, sortEtw, ("TID", 64, true), ("Thread", 280, false), ("Role", 110, false), ("Run ms", 80, true),
                    ("Cores (share of its run time)", 230, false), ("Preempted", 90, true), ("Preempted by", 330, false), ("Shares its cores with", 380, false));
                    sortEtw.Column = 3; break;
                case 6: SetColumns(lvEtw, sortEtw, ("Driver", 190, false), ("Class", 76, false), ("Type", 76, false), ("Runs", 76, true), ("Per s", 66, true),
                    ("Total ms", 78, true), ("% of CPU", 74, true), ("Avg us", 64, true), ("Max us", 70, true), (">100 us", 66, true), (">1 ms", 56, true),
                    ("Wakes", 62, true), ("Cores (share of its time)", 210, false), ("Hit game ms", 92, true), ("Routines", 74, true)); sortEtw.Column = 5; break;
                case 7: SetColumns(lvEtw, sortEtw, ("Core", 50, true), ("ISR runs", 70, true), ("ISR ms", 70, true), ("DPC runs", 74, true), ("DPC ms", 70, true),
                    ("Timer DPC ms", 94, true), ("Total ms", 74, true), ("% of core", 74, true), ("Max ISR us", 84, true), ("Max DPC us", 88, true),
                    ("DPC >100 us", 88, true), ("DPC >1 ms", 82, true), ("Top drivers", 560, false)); sortEtw.Column = 0; break;
                default: break;
            }
            sortEtw.Ascending = view == 7;
            ShowSortArrow(lvEtw, sortEtw);

            if (etw == null)
            {
                if (lblEtw.Text.Length == 0) lblEtw.Text = "No data yet: press Record while the game is running.";
                return;
            }
            double secs = Math.Max(1, etw.Seconds);

            if (view == 3) { FillCpuMatrix(); return; }
            if (view == 6) { _ = ShowIntrDriversAsync(etw, etwTarget); return; }
            if (view == 7) { _ = ShowIntrCoresAsync(etw); return; }
            if (etwTarget == null) { status.Text = "This recording has no target process selected."; return; }
            if (view == 4) { _ = ShowStacksAsync(etw, etwTarget); return; }
            if (view == 5) { _ = ShowCoresAsync(etw, etwTarget); return; }

            if (!etw.TidPid.ContainsValue(etwTarget.Pid))
            {
                status.Text = $"{etwTarget.Name} did not run during this recording: start it and press Record.";
                return;
            }

            using var lab = new ThreadLabeler();
            int pid = etwTarget.Pid;
            if (view == 0)
            {
                foreach (var x in EtwReport.Latency(etw, pid))
                {
                    var row = KnownRow(x.Tid) ?? lab.GetRow(x.Tid, pid, etwTarget.Name);
                    string tag = (x.WakesOut + x.WakesIn) / secs >= 300 ? "HUB" : "";
                    lvEtw.Items.Add(new ListViewItem(new[]
                    {
                        x.Tid.ToString(), ThreadLabeler.Format(row), RoleOf(row), x.Count.ToString(),
                        x.AvgUs.ToString("F0"), x.P95Us.ToString("F0"), x.P99Us.ToString("F0"), x.MaxUs.ToString("F0"),
                        x.RunMs.ToString("F0"), (x.WakesOut / secs).ToString("F0"), (x.WakesIn / secs).ToString("F0"), tag,
                    }) { Tag = row });
                }
            }
            else
            {
                bool inside = view == 1;
                foreach (var e in EtwReport.Edges(etw, pid, inside).Take(300))
                {
                    var waker = KnownRow(e.Waker) ?? lab.GetRow(e.Waker, e.WakerPid, etw.ProcName(e.WakerPid));
                    var wakee = KnownRow(e.Wakee) ?? lab.GetRow(e.Wakee, e.WakeePid, etwTarget.Name);
                    string perSec = (e.Count / secs).ToString("F1", CultureInfo.InvariantCulture);
                    if (inside)
                        lvEtw.Items.Add(new ListViewItem(new[] { ThreadLabeler.Format(waker), ThreadLabeler.Format(wakee), e.Count.ToString(), perSec }) { Tag = waker });
                    else
                        lvEtw.Items.Add(new ListViewItem(new[] { etw.ProcName(e.WakerPid), ThreadLabeler.Format(waker), ThreadLabeler.Format(wakee), e.Count.ToString(), perSec }) { Tag = waker });
                }
            }
            lvEtw.Sort();
        }
        finally { lvEtw.EndUpdate(); }
    }

    private void FillCpuMatrix()
    {
        if (etw == null) return;
        var cols = new List<(string, int, bool)> { ("Process", 190, false), ("Total ms", 86, true) };
        for (int c = 0; c < etw.CpuCount; c++) cols.Add(($"CPU{c} ms", 80, true));
        SetColumns(lvEtw, sortEtw, cols.ToArray());
        sortEtw.Column = 1;
        sortEtw.Ascending = false;
        ShowSortArrow(lvEtw, sortEtw);

        foreach (var (pid, arr) in EtwReport.CpuByProcess(etw).OrderByDescending(kv => kv.Value.Sum()).Take(40))
        {
            var cells = new List<string> { etw.ProcName(pid), arr.Sum().ToString("F0") };
            cells.AddRange(arr.Select(v => v.ToString("F0")));
            lvEtw.Items.Add(new ListViewItem(cells.ToArray()));
        }
        lvEtw.Sort();
    }

    private void FillListWhenReady(List<ListViewItem> items, int viewId, EtwResult res, int serial, string doneText)
    {
        if (ViewId != viewId || etw != res || serial != etwViewSerial) return;
        lvEtw.BeginUpdate();
        try
        {
            lvEtw.Items.Clear();
            foreach (var it in items) lvEtw.Items.Add(it);
            lvEtw.Sort();
        }
        finally { lvEtw.EndUpdate(); }
        status.Text = doneText;
    }

    private async Task ShowCoresAsync(EtwResult res, ProcItem tgt)
    {
        int serial = etwViewSerial;
        status.Text = "Building the core report...";
        var known = etwTargetRows.ToList();
        var roles = etwRoles.ToDictionary(k => k.Key, k => k.Value.Role);

        var items = await Task.Run(() =>
        {
            var data = EtwReport.Cores(res, tgt.Pid);
            using var lab = new ThreadLabeler();
            var list = new List<ListViewItem>();

            string Who(uint tid)
            {
                int p = tid == 0 ? 0 : res.PidOf(tid);
                var row = known.FirstOrDefault(r => r.Tid == tid) ?? lab.GetRow(tid, p, res.ProcName(p));
                string t = row.Name.Length > 0 ? row.Name : row.Start.Length > 0 ? row.Start : tid.ToString();
                return tid == 0 ? "interrupt/DPC" : $"{res.ProcName(p)}/{t}";
            }
            string Proc(int p) => p == tgt.Pid ? $"{tgt.Name} (other game threads)" : res.ProcName(p);

            foreach (var c in data)
            {
                var row = known.FirstOrDefault(r => r.Tid == c.Tid) ?? lab.GetRow(c.Tid, tgt.Pid, tgt.Name);
                string role = roles.TryGetValue(c.Tid, out var rr) ? rr : row.Role;
                string cores = string.Join(", ", Enumerable.Range(0, c.CoreMs.Length).Where(i => c.CoreMs[i] > 0)
                    .OrderByDescending(i => c.CoreMs[i]).Take(4).Select(i => $"{i}: {c.CoreMs[i] * 100 / c.RunMs:F0}%"));
                string by = string.Join(", ", c.Preemptors.Take(3).Select(p => $"{Who(p.Tid)} x{p.Count}"));
                string share = string.Join(", ", c.SharerProcs.Take(3).Select(p => $"{Proc(p.Pid)} {p.Ms:F0} ms"));

                var sb = new StringBuilder();
                sb.AppendLine($"Thread {ThreadLabeler.Format(row)}  ({(role.Length > 0 ? role : "no role")})");
                sb.AppendLine($"Ran {c.RunMs:F0} ms in {res.Seconds:F0} s ({c.RunMs / (res.Seconds * 10):F0}% of one core).");
                sb.AppendLine();
                sb.AppendLine("Time per core:");
                for (int i = 0; i < c.CoreMs.Length; i++)
                    if (c.CoreMs[i] > 0) sb.AppendLine($"  core {i,2}: {c.CoreMs[i],8:F0} ms  {c.CoreMs[i] * 100 / c.RunMs,3:F0}%");
                sb.AppendLine();
                sb.AppendLine($"Preempted {c.Preempted} times (kicked off a core while it still wanted to run).");
                foreach (var p in c.Preemptors) sb.AppendLine($"  {Who(p.Tid)}  x{p.Count}");
                sb.AppendLine();
                sb.AppendLine("Processes that ran on its cores (weighted by how much it used each core):");
                foreach (var p in c.SharerProcs) sb.AppendLine($"  {Proc(p.Pid)}  {p.Ms:F0} ms");
                sb.AppendLine("Threads:");
                foreach (var t in c.Sharers) sb.AppendLine($"  {Who(t.Tid)}  {t.Ms:F0} ms");

                var tagRow = row.Clone();
                tagRow.Detail = sb.ToString();
                list.Add(new ListViewItem(new[]
                {
                    c.Tid.ToString(), ThreadLabeler.Format(row), role, c.RunMs.ToString("F0"), cores, c.Preempted.ToString(), by, share,
                }) { Tag = tagRow });
            }
            return list;
        });

        FillListWhenReady(items, 5, res, serial, $"{items.Count} game threads. Select a row for the full per-core breakdown and competitors.");
    }

    private async Task ShowStacksAsync(EtwResult res, ProcItem tgt)
    {
        int serial = etwViewSerial;
        if (res.TargetPid != tgt.Pid)
        {
            status.Text = $"Wake stacks are captured only for the process chosen before recording: keep {tgt.Name} selected and press Record again.";
            return;
        }
        if (res.Stacks.Count == 0)
        {
            status.Text = res.StackNote.Length > 0
                ? "No stacks: " + res.StackNote
                : "No stacks recorded: tick \"Capture wake stacks\" and record again.";
            return;
        }
        status.Text = "Resolving stacks (with symbols enabled the first run can take a while)...";
        var known = etwTargetRows.ToList();
        bool useSym = settings.ResolveSymbols;
        double secs = Math.Max(1, res.Seconds);

        var items = await Task.Run(() =>
        {
            var fr = new FrameResolver(useSym ? sym : null);
            using var lab = new ThreadLabeler();
            var list = new List<ListViewItem>();
            foreach (var a in res.Stacks.Values.OrderByDescending(x => x.Count).Take(150))
            {
                int wakerPid = a.WakerTid == 0 ? 0 : res.PidOf(a.WakerTid);
                var wakerBase = known.FirstOrDefault(r => r.Tid == a.WakerTid) ?? lab.GetRow(a.WakerTid, wakerPid, res.ProcName(wakerPid));
                var wakee = known.FirstOrDefault(r => r.Tid == a.WakeeTid) ?? lab.GetRow(a.WakeeTid, tgt.Pid, tgt.Name);

                var frames = a.Frames.Select(f => (Addr: f, Text: fr.Format(wakerPid, f))).ToList();
                var user = frames.Where(f => !FrameResolver.IsKernel(f.Addr)).Select(f => f.Text).Take(4).ToList();
                if (user.Count == 0) user = frames.Select(f => f.Text).Take(4).ToList();

                var sb = new StringBuilder();
                sb.AppendLine($"Wake stack ({a.Count} times): {ThreadLabeler.Format(wakerBase)} wakes {ThreadLabeler.Format(wakee)}");
                sb.AppendLine("(top to bottom: kernel frames [k] first, then user code)");
                for (int i = 0; i < frames.Count; i++)
                    sb.AppendLine($"{i,2}  {(FrameResolver.IsKernel(frames[i].Addr) ? "[k] " : "    ")}{frames[i].Text}");

                var tagRow = wakerBase.Clone();
                tagRow.Detail = sb.ToString();
                list.Add(new ListViewItem(new[]
                {
                    a.Count.ToString(), (a.Count / secs).ToString("F1", CultureInfo.InvariantCulture),
                    wakerPid > 0 ? $"{res.ProcName(wakerPid)}: {ThreadLabeler.Format(wakerBase)}" : ThreadLabeler.Format(wakerBase),
                    ThreadLabeler.Format(wakee), string.Join("  <  ", user),
                }) { Tag = tagRow });
            }
            return list;
        });

        FillListWhenReady(items, 4, res, serial, $"{items.Count} stacks. Select a row for the full stack.");
    }
}
