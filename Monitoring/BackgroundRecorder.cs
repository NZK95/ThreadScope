namespace ThreadScope;

internal static class BackgroundRecorder
{
    public static List<ThreadRow> Record(int seconds, Action<int> progress, CancellationToken ct, int top = 400)
    {
        int self = Environment.ProcessId;
        var all = ThreadUtil.Snapshot();
        var handles = new Dictionary<uint, (IntPtr H, int Pid, ulong C0)>();
        foreach (var (pid, tids) in all)
        {
            if (pid == 0 || pid == self) continue;
            foreach (var tid in tids)
            {
                var h = ThreadUtil.OpenThr(tid);
                if (h == IntPtr.Zero) continue;
                if (!Native.QueryThreadCycleTime(h, out ulong c)) { Native.CloseHandle(h); continue; }
                handles[tid] = (h, pid, c);
            }
        }

        var started = DateTime.UtcNow;
        for (int i = 1; i <= seconds && !ct.IsCancellationRequested; i++)
        {
            Thread.Sleep(1000);
            progress(i);
        }
        double dt = Math.Max(0.5, (DateTime.UtcNow - started).TotalSeconds);

        var deltas = new List<(uint Tid, int Pid, ulong Delta, ulong Total, IntPtr H)>();
        foreach (var (tid, v) in handles)
        {
            if (Native.QueryThreadCycleTime(v.H, out ulong c1) && c1 >= v.C0)
                deltas.Add((tid, v.Pid, c1 - v.C0, c1, v.H));
        }

        var rows = new List<ThreadRow>();
        var procHandles = new Dictionary<int, IntPtr>();
        var procNames = new Dictionary<int, string>();
        var modCaches = new Dictionary<int, Dictionary<long, (string Name, string Path)>>();
        try
        {
            foreach (var d in deltas.OrderByDescending(x => x.Delta).Take(top))
            {
                if (d.Delta == 0) continue;
                if (!procHandles.TryGetValue(d.Pid, out var hp)) procHandles[d.Pid] = hp = ThreadUtil.OpenProc(d.Pid);
                if (!procNames.TryGetValue(d.Pid, out var pn)) procNames[d.Pid] = pn = ThreadUtil.ProcessName(d.Pid);
                if (!modCaches.TryGetValue(d.Pid, out var mc)) modCaches[d.Pid] = mc = new Dictionary<long, (string Name, string Path)>();

                var row = new ThreadRow { Tid = d.Tid, Pid = d.Pid, ProcName = pn, Cycles = d.Total, CyclesPerSec = d.Delta / dt };
                row.SetStart(ThreadUtil.GetStartInfo(d.H, hp, mc));
                row.Name = ThreadUtil.GetName(d.H) ?? "";
                row.Priority = Native.GetThreadPriority(d.H);
                row.Boost = ThreadUtil.ReadBoost(d.H);
                if (Native.GetThreadTimes(d.H, out long cr, out _, out _, out _)) row.Created = cr;
                if (Native.GetThreadIdealProcessorEx(d.H, out var ideal)) row.Ideal = ideal.Number;
                rows.Add(row);
            }
        }
        finally
        {
            foreach (var v in handles.Values) Native.CloseHandle(v.H);
            foreach (var h in procHandles.Values) if (h != IntPtr.Zero) Native.CloseHandle(h);
        }

        foreach (var g in rows.GroupBy(r => r.Pid)) Roles.Assign(g.ToList());
        return rows;
    }
}
