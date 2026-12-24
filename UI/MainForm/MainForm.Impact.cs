using System.Windows.Forms;

namespace ThreadScope;

internal sealed partial class MainForm
{
    private sealed class GameThread
    {
        public uint Tid; public string Label = "";
        public override string ToString() => Label;
    }

    private readonly BufferedListView lvImpact = new() { Visible = false };
    private readonly ColumnSorter sortImpact = new();
    private readonly ComboBox cbBgView = new(), cbGameThread = new();
    private readonly List<Control> usageOnly = new(), impactOnly = new();

    private void AddImpactView(Panel page, FlowLayoutPanel bar)
    {
        cbBgView.DropDownStyle = ComboBoxStyle.DropDownList;
        cbBgView.Width = 300;
        cbBgView.Items.AddRange(new object[] { "CPU usage (record here)", "Impact on game (last ETW recording)" });
        cbBgView.SelectedIndex = 0;
        usageOnly.AddRange(bar.Controls.Cast<Control>().Where(c => c != lblBg));

        var lbl = Lbl("Game thread");
        cbGameThread.DropDownStyle = ComboBoxStyle.DropDownList;
        cbGameThread.Width = 380;
        impactOnly.Add(lbl);
        impactOnly.Add(cbGameThread);
        foreach (var c in impactOnly) c.Visible = false;

        bar.Controls.Add(cbBgView);
        bar.Controls.SetChildIndex(cbBgView, 0);
        bar.Controls.Add(lbl);
        bar.Controls.Add(cbGameThread);
        bar.Controls.SetChildIndex(lblBg, bar.Controls.Count - 1);

        lvImpact.Dock = DockStyle.Fill;
        HookSorting(lvImpact, sortImpact);
        SetColumns(lvImpact, sortImpact,
            ("Process", 200, false), ("PID", 60, true),
            ("Preempted game", 130, true), ("Game lost ms", 120, true),
            ("Preempted thread", 140, true), ("Thread lost ms", 130, true),
            ("CPU ms", 90, true), ("ms on thread's cores", 180, true),
            ("Shared cores", 130, false), ("Cores used", 130, false), ("Wake-ups/s", 110, true));
        sortImpact.Column = 3;
        sortImpact.Ascending = false;
        page.Controls.Add(lvImpact);

        string usageText = "";
        cbBgView.SelectedIndexChanged += (_, _) =>
        {
            bool impact = cbBgView.SelectedIndex == 1;
            if (impact) usageText = lblBg.Text;
            foreach (var c in usageOnly) c.Visible = !impact;
            foreach (var c in impactOnly) c.Visible = impact;
            lvBg.Visible = !impact;
            lvImpact.Visible = impact;
            if (impact) RefreshImpact(); else lblBg.Text = usageText;
        };
        cbGameThread.SelectionChangeCommitted += (_, _) => FillImpact();
    }

    private void RefreshImpact()
    {
        if (cbBgView.SelectedIndex != 1) return;
        uint keep = (cbGameThread.SelectedItem as GameThread)?.Tid ?? 0;
        cbGameThread.Items.Clear();
        if (etw != null && etwTarget != null)
        {
            int pid = etwTarget.Pid;
            var rows = etwTargetRows.ToDictionary(r => r.Tid);
            double Ms(uint t) => etw.Stats.TryGetValue(t, out var s) ? s.RunUs.Sum() / 1000.0 : 0;
            foreach (var tid in etw.Stats.Keys.Where(t => t != 0 && etw.PidOf(t) == pid && Ms(t) >= 1).OrderByDescending(Ms))
            {
                rows.TryGetValue(tid, out var r);
                string role = r == null ? "" : RoleOf(r);
                cbGameThread.Items.Add(new GameThread { Tid = tid, Label = $"{tid} {r?.Name} {(role.Length > 0 ? "(" + role + ")" : "")}  {Ms(tid):F0} ms" });
            }
            var items = cbGameThread.Items.Cast<GameThread>().ToList();
            var pick = items.FirstOrDefault(i => i.Tid == keep)
                       ?? items.FirstOrDefault(i => rows.TryGetValue(i.Tid, out var r) && RoleOf(r).StartsWith("Main", StringComparison.OrdinalIgnoreCase))
                       ?? items.FirstOrDefault();
            if (pick != null) cbGameThread.SelectedItem = pick;
        }
        FillImpact();
    }

    private sealed class Impact
    {
        public int Game, Thread; public long GameUs, ThreadUs, Wakes;
        public readonly long[] Run = new long[256];
    }

    private void FillImpact()
    {
        lvImpact.Items.Clear();
        if (etw == null || etwTarget == null)
        {
            lblBg.Text = "Record on the ETW tab first, with the game selected there.";
            return;
        }
        var res = etw;
        int game = etwTarget.Pid;
        uint sel = (cbGameThread.SelectedItem as GameThread)?.Tid ?? 0;
        var procs = new Dictionary<int, Impact>();
        Impact Of(int pid)
        {
            if (!procs.TryGetValue(pid, out var p)) procs[pid] = p = new Impact();
            return p;
        }

        foreach (var (tid, st) in res.Stats)
        {
            int pid = tid == 0 ? 0 : res.PidOf(tid);
            if (pid <= 0 || pid == game) continue;
            var p = Of(pid);
            p.Wakes += st.WakesIn;
            for (int c = 0; c < res.CpuCount; c++) p.Run[c] += st.RunUs[c];
        }
        foreach (var (victim, dp) in res.Deep)
        {
            if (victim == 0 || res.PidOf(victim) != game) continue;
            foreach (var (other, shapes) in dp.PreemptedBy)
            {
                int pid = other == 0 ? 0 : res.PidOf(other);
                if (pid <= 0 || pid == game) continue;
                var p = Of(pid);
                int n = shapes.Values.Sum(v => v.Count);
                long us = shapes.Values.Sum(v => v.LostUs);
                p.Game += n; p.GameUs += us;
                if (victim == sel) { p.Thread += n; p.ThreadUs += us; }
            }
        }

        var its = new List<int>();
        if (res.Stats.TryGetValue(sel, out var ts))
        {
            double total = ts.RunUs.Sum();
            its = Enumerable.Range(0, res.CpuCount).Where(c => total > 0 && ts.RunUs[c] >= total * 0.05).ToList();
        }

        double secs = Math.Max(1, res.Seconds);
        lvImpact.BeginUpdate();
        foreach (var (pid, p) in procs)
        {
            double cpu = p.Run.Sum() / 1000.0, wakes = p.Wakes / secs;
            if (cpu < 1 && p.Game == 0 && wakes < 1) continue;
            var used = Enumerable.Range(0, res.CpuCount).Where(c => p.Run[c] >= 1000).ToList();
            var cols = new[]
            {
                res.ProcName(pid), pid.ToString(), p.Game.ToString(), (p.GameUs / 1000.0).ToString("F2"),
                p.Thread.ToString(), (p.ThreadUs / 1000.0).ToString("F2"), cpu.ToString("F1"),
                (its.Sum(c => p.Run[c]) / 1000.0).ToString("F1"),
                CoreList(its.Where(used.Contains)), CoreList(used), wakes.ToString("F0"),
            };
            for (int i = 0; i < cols.Length; i++) lvImpact.Note(i, cols[i]);
            lvImpact.Items.Add(new ListViewItem(cols));
        }
        lvImpact.Sort();
        lvImpact.ApplyContentWidths();
        lvImpact.EndUpdate();
        lblBg.Text = $"{etwTarget.Name}: {res.Seconds:F0} s recording. The chosen thread uses cores {CoreList(its)}.";
    }

    private static string CoreList(IEnumerable<int> cores)
    {
        var l = cores.ToList();
        var parts = new List<string>();
        for (int i = 0; i < l.Count; i++)
        {
            int j = i;
            while (j + 1 < l.Count && l[j + 1] == l[j] + 1) j++;
            parts.Add(j > i + 1 ? $"{l[i]}-{l[j]}" : j > i ? $"{l[i]},{l[j]}" : l[i].ToString());
            i = j;
        }
        return string.Join(",", parts);
    }
}
