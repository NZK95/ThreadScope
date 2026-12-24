using System.Windows.Forms;

namespace ThreadScope;

internal sealed partial class MainForm
{
    private GraphForm? graphForm;

    private void OpenGraph()
    {
        if (etw == null || etwTarget == null)
        {
            status.Text = "Record ETW for a chosen process first: the graph shows who wakes whom in that recording.";
            return;
        }
        var res = etw;
        var tgt = etwTarget;
        var rows = etwTargetRows.ToList();
        var roles = etwRoles.ToDictionary(k => k.Key, k => k.Value.Role);
        var rowOf = new Dictionary<uint, ThreadRow>();
        foreach (var r in rows) rowOf[r.Tid] = r;
        using var lab = new ThreadLabeler();

        (string, string) Describe(uint tid)
        {
            if (!rowOf.TryGetValue(tid, out var row)) rowOf[tid] = row = lab.GetRow(tid, tgt.Pid, tgt.Name);
            string title = DisplayName(row);
            if (title.Length == 0) title = row.Function.Length > 0 ? row.Function : row.Start.Length > 0 ? row.Start : "tid " + tid;
            string role = roles.TryGetValue(tid, out var er) && er.Length > 0 ? er : row.Role;
            return (title, role);
        }

        var cache = new Dictionary<uint, (string, string)>();
        (string, string) Cached(uint tid) { if (!cache.TryGetValue(tid, out var v)) cache[tid] = v = Describe(tid); return v; }
        foreach (var tid in res.Stats.Where(k => res.PidOf(k.Key) == tgt.Pid).OrderByDescending(k => k.Value.WakesIn + k.Value.WakesOut).Take(60).Select(k => k.Key)) Cached(tid);

        if (graphForm != null && !graphForm.IsDisposed) graphForm.Close();
        graphForm = new GraphForm(settings.Dark, tgt.Name, tgt.Pid,
            (min, ext) => GraphBuilder.Build(res, tgt.Pid, tid => cache.TryGetValue(tid, out var v) ? v : ("tid " + tid, ""), min, ext),
            (tid, pid) => InspectThread(tid, pid));
        graphForm.Show(this);
    }
}
