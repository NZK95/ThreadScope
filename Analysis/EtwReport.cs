using System.Runtime.InteropServices;

namespace ThreadScope;

internal static class EtwReport
{
    public sealed record LatRow(uint Tid, long Count, double AvgUs, double P95Us, double P99Us, double MaxUs, double RunMs, int WakesOut, int WakesIn);
    public sealed record EdgeRow(uint Waker, int WakerPid, uint Wakee, int WakeePid, int Count);

    public static List<LatRow> Latency(EtwResult r, int pid)
    {
        var list = new List<LatRow>();
        foreach (var (tid, st) in r.Stats)
        {
            if (tid == 0 || r.PidOf(tid) != pid) continue;
            list.Add(new LatRow(tid, st.Lat.Count, st.Lat.AvgUs, st.Lat.Percentile(0.95), st.Lat.Percentile(0.99),
                st.Lat.MaxUs, st.RunUs.Sum() / 1000.0, st.WakesOut, st.WakesIn));
        }
        return list.OrderByDescending(x => x.P99Us).ToList();
    }

    public static List<EdgeRow> Edges(EtwResult r, int pid, bool inside)
    {
        var list = new List<EdgeRow>();
        foreach (var (key, count) in r.Edges)
        {
            uint waker = (uint)(key >> 32);
            uint wakee = (uint)(key & 0xFFFFFFFF);
            int wakerPid = waker == 0 ? 0 : r.PidOf(waker);
            int wakeePid = r.PidOf(wakee);
            if (wakeePid != pid) continue;
            bool same = wakerPid == pid;
            if (inside != same) continue;
            list.Add(new EdgeRow(waker, wakerPid, wakee, wakeePid, count));
        }
        return list.OrderByDescending(x => x.Count).ToList();
    }

    public static Dictionary<int, double[]> CpuByProcess(EtwResult r)
    {
        var map = new Dictionary<int, double[]>();
        foreach (var (tid, st) in r.Stats)
        {
            int pid = tid == 0 ? 0 : r.PidOf(tid);
            if (!map.TryGetValue(pid, out var arr)) map[pid] = arr = new double[r.CpuCount];
            for (int c = 0; c < r.CpuCount; c++) arr[c] += st.RunUs[c] / 1000.0;
        }
        return map;
    }

    public sealed class CoreRow
    {
        public uint Tid;
        public double RunMs;
        public double[] CoreMs = Array.Empty<double>();
        public int Preempted;
        public List<(uint Tid, int Count)> Preemptors = new();
        public List<(uint Tid, double Ms)> Sharers = new();
        public List<(int Pid, double Ms)> SharerProcs = new();
    }

    public static List<CoreRow> Cores(EtwResult r, int pid, int top = 8)
    {
        var byOld = new Dictionary<uint, Dictionary<uint, int>>();
        foreach (var (key, count) in r.Preempts)
        {
            uint o = (uint)(key >> 32), n = (uint)(key & 0xFFFFFFFF);
            if (!byOld.TryGetValue(o, out var d)) byOld[o] = d = new Dictionary<uint, int>();
            d[n] = count;
        }

        var others = r.Stats.Where(kv => kv.Key != 0).ToList();
        var rows = new List<CoreRow>();
        foreach (var (tid, st) in r.Stats)
        {
            if (tid == 0 || r.PidOf(tid) != pid) continue;
            double total = st.RunUs.Sum() / 1000.0;
            if (total < 1) continue;

            var row = new CoreRow { Tid = tid, RunMs = total, Preempted = st.Preempted, CoreMs = new double[r.CpuCount] };
            for (int c = 0; c < r.CpuCount; c++) row.CoreMs[c] = st.RunUs[c] / 1000.0;

            var wt = new Dictionary<uint, double>();
            var wp = new Dictionary<int, double>();
            foreach (var (otid, ost) in others)
            {
                if (otid == tid) continue;
                double w = 0;
                for (int c = 0; c < r.CpuCount; c++)
                    if (row.CoreMs[c] > 0) w += ost.RunUs[c] / 1000.0 * (row.CoreMs[c] / total);
                if (w < 0.5) continue;
                wt[otid] = w;
                int op = r.PidOf(otid);
                wp[op] = wp.GetValueOrDefault(op) + w;
            }
            row.Sharers = wt.OrderByDescending(x => x.Value).Take(top).Select(x => (x.Key, x.Value)).ToList();
            row.SharerProcs = wp.OrderByDescending(x => x.Value).Take(top).Select(x => (x.Key, x.Value)).ToList();
            if (byOld.TryGetValue(tid, out var pre))
                row.Preemptors = pre.OrderByDescending(x => x.Value).Take(top).Select(x => (x.Key, x.Value)).ToList();
            rows.Add(row);
        }
        return rows.OrderByDescending(x => x.RunMs).ToList();
    }
}
