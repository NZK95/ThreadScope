using System.Windows.Forms;

namespace ThreadScope;

internal sealed partial class MainForm
{
    private readonly TextBox tbEtwLabel = new();
    private CompareForm? compareForm;

    private void AddCompareControls(FlowLayoutPanel bar)
    {
        tbEtwLabel.Width = 190;
        tbEtwLabel.Margin = new Padding(2, 5, 2, 0);
        Cue.Set(tbEtwLabel, "Label: e.g. aff 5-6");
        var btn = new Button { Text = "Compare...", Width = 100, Height = 28 };
        btn.Click += (_, _) => OpenCompare(0);
        bar.Controls.Add(Lbl("Label"));
        bar.Controls.Add(tbEtwLabel);
        bar.Controls.Add(btn);
        var graph = new Button { Text = "Graph...", Width = 90, Height = 28 };
        graph.Click += (_, _) => OpenGraph();
        bar.Controls.Add(graph);
    }

    private void OpenCompare(uint preferTid)
    {
        if (compareForm != null && !compareForm.IsDisposed) { compareForm.Close(); }
        compareForm = new CompareForm(settings.Dark, preferTid);
        compareForm.Show(this);
    }

    private void SaveSnapshot(EtwResult res, ProcItem tgt)
    {
        try
        {
            string label = tbEtwLabel.Text.Trim();
            if (label.Length == 0) label = "Rec " + DateTime.Now.ToString("HH:mm:ss");
            var snap = new RecordingSnapshot
            {
                Label = label, Time = DateTime.Now, Seconds = res.Seconds, CpuCount = res.CpuCount, Pid = tgt.Pid, Process = tgt.Name,
            };
            double secs = Math.Max(0.001, res.Seconds);
            var rowOf = etwTargetRows.ToDictionary(r => r.Tid);
            var ordinal = new Dictionary<uint, int>();
            foreach (var grp in etwTargetRows.GroupBy(r => r.Start.Length > 0 ? r.Start : r.Name))
            {
                int i = 0;
                foreach (var r in grp.OrderBy(x => x.Tid)) ordinal[r.Tid] = i++;
            }

            foreach (var (tid, st) in res.Stats)
            {
                if (tid == 0 || res.PidOf(tid) != tgt.Pid) continue;
                if (!res.Deep.TryGetValue(tid, out var dp) || dp.SwitchIns == 0) continue;
                rowOf.TryGetValue(tid, out var row);
                string id = row == null ? "" : (row.Start.Length > 0 ? row.Start : row.Name);
                string key = id.Length == 0 ? "tid:" + tid : id + "#" + (ordinal.TryGetValue(tid, out var n) ? n : 0);
                if (snap.Threads.ContainsKey(key)) key += "~" + tid;

                double runMs = st.RunUs.Take(res.CpuCount).Sum() / 1000.0;
                double readyMs = (st.Lat.SumUs + dp.PreemptWait.SumUs) / 1000.0;
                int stops = dp.OutWaiting + dp.OutPreempted + dp.OutOther;
                string role = etwRoles.TryGetValue(tid, out var er) ? er.Role : row?.Role ?? "";
                string name = row == null ? "" : tgt.Pid == target?.Pid ? DisplayName(row) : row.Name;
                if (name.Length == 0 && row != null) name = row.Start;
                var m = new ThreadMetrics
                {
                    Tid = tid, Key = key, Role = role, Seconds = res.Seconds,
                    Title = name.Length > 0 ? name : "tid " + tid,
                    Setup = row == null ? "" : $"{row.ProcClass}, offset {SysInfo.OffsetText(row.Priority)}, ideal {(row.Ideal >= 0 ? row.Ideal.ToString() : "?")}, {AffinityText(row.Affinity)}, boost {row.Boost}",
                    RunMs = runMs, RunCorePct = runMs / (secs * 10),
                    ReadyPct = readyMs / (secs * 10), AsleepPct = dp.Sleep.SumUs / 1000.0 / (secs * 10),
                    SwitchInsPerSec = dp.SwitchIns / secs,
                    SliceAvgUs = dp.Slice.AvgUs, SliceP99Us = dp.Slice.Percentile(0.99),
                    StopsPreemptedPct = stops > 0 ? dp.OutPreempted * 100.0 / stops : 0, PreemptedPerSec = dp.OutPreempted / secs,
                    LatAvgUs = st.Lat.AvgUs, LatP95Us = st.Lat.Percentile(0.95), LatP99Us = st.Lat.Percentile(0.99), LatMaxUs = st.Lat.MaxUs,
                    PwPerSec = dp.PreemptWait.Count / secs, PwAvgUs = dp.PreemptWait.AvgUs, PwP99Us = dp.PreemptWait.Percentile(0.99), PwMaxUs = dp.PreemptWait.MaxUs,
                    PwMsPerSec = dp.PreemptWait.SumUs / 1000.0 / secs,
                    SleepAvgUs = dp.Sleep.AvgUs,
                    MigrationsPct = dp.SwitchIns > 0 ? dp.Migrations * 100.0 / dp.SwitchIns : 0, MigrationsPerSec = dp.Migrations / secs,
                    FromIdlePct = dp.SwitchIns > 0 ? dp.FromIdleCore * 100.0 / dp.SwitchIns : 0, ToIdlePct = dp.SwitchIns > 0 ? dp.ToIdleCore * 100.0 / dp.SwitchIns : 0,
                    WakesInPerSec = st.WakesIn / secs, WakesOutPerSec = st.WakesOut / secs,
                    IsrMsPerSec = dp.IsrUs / 1000.0 / secs, DpcMsPerSec = dp.DpcUs / 1000.0 / secs,
                    PreemptsCausedPerSec = dp.PreemptsCaused / secs,
                    Prio = dp.Prio,
                    CoreRunMs = st.RunUs.Take(res.CpuCount).Select(u => u / 1000.0).ToArray(),
                };
                snap.Threads[key] = m;
            }
            if (snap.Threads.Count == 0) return;
            SnapshotStore.Save(snap);
            lblEtw.Text += $"  |  saved for comparison as \"{label}\"";
        }
        catch (Exception ex) { Log.Write("Snapshot failed: " + ex.Message); }
    }
}
