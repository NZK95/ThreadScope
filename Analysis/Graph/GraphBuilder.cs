namespace ThreadScope;

internal static class GraphBuilder
{
    public static int ColumnOf(string role)
    {
        string r = role.ToLowerInvariant();
        if (r.Contains("main") || r.Contains("input")) return 1;
        if (r.Contains("present") || r.Contains("gpu") || r.Contains("render")) return 3;
        if (r.Contains("audio") || r.Contains("network") || r.Contains("net") || r.Contains("irq") || r.Contains("io") || r.Contains("woken")) return 4;
        return 2;
    }

    public static WakeGraph Build(EtwResult r, int pid, Func<uint, (string Title, string Role)> describe, double minPerSec, bool external, int maxNodes = 40)
    {
        var g = new WakeGraph();
        double secs = Math.Max(1, r.Seconds);

        string? IdOf(uint tid, int tpid)
        {
            if (tpid == pid) return "t:" + tid;
            if (!external) return null;
            return tid == 0 ? "x:irq" : "x:" + tpid;
        }

        var agg = new Dictionary<(string, string), (double W, bool Irq)>();
        foreach (var (key, count) in r.Edges)
        {
            uint waker = (uint)(key >> 32), wakee = (uint)(key & 0xFFFFFFFF);
            int wakerPid = waker == 0 ? 0 : r.PidOf(waker), wakeePid = r.PidOf(wakee);
            if (wakerPid != pid && wakeePid != pid) continue;
            double per = count / secs;
            var from = IdOf(waker, wakerPid); var to = IdOf(wakee, wakeePid);
            if (from == null || to == null || from == to) continue;
            agg.TryGetValue((from, to), out var cur);
            agg[(from, to)] = (cur.W + per, cur.Irq || waker == 0);
        }
        agg = agg.Where(k => k.Value.W >= minPerSec).ToDictionary(k => k.Key, k => k.Value);

        var weight = new Dictionary<string, double>();
        foreach (var (k, v) in agg) { weight[k.Item1] = weight.GetValueOrDefault(k.Item1) + v.W; weight[k.Item2] = weight.GetValueOrDefault(k.Item2) + v.W; }
        var keep = new HashSet<string>(weight.Where(w => w.Key.StartsWith("t:")).OrderByDescending(w => w.Value).Take(maxNodes).Select(w => w.Key));
        foreach (var w in weight.Where(w => w.Key.StartsWith("x:")).OrderByDescending(w => w.Value).Take(10)) keep.Add(w.Key);
        agg = agg.Where(k => keep.Contains(k.Key.Item1) && keep.Contains(k.Key.Item2)).ToDictionary(k => k.Key, k => k.Value);

        var nodes = new Dictionary<string, GNode>();
        GNode Node(string id)
        {
            if (nodes.TryGetValue(id, out var n)) return n;
            n = new GNode { Id = id };
            if (id.StartsWith("t:"))
            {
                uint tid = uint.Parse(id.Substring(2));
                var (title, role) = describe(tid);
                n.Tid = tid; n.Pid = pid; n.Title = title; n.Role = role;
                if (r.Stats.TryGetValue(tid, out var st))
                {
                    n.RunPct = st.RunUs.Take(r.CpuCount).Sum() / 1000.0 / (secs * 10);
                    n.OutPerSec = st.WakesOut / secs; n.InPerSec = st.WakesIn / secs;
                }
            }
            else
            {
                n.External = true;
                if (id == "x:irq") { n.Title = "Interrupts / DPC"; n.Role = "IRQ"; }
                else { n.Pid = int.Parse(id.Substring(2)); n.Title = r.ProcName(n.Pid); n.Role = "process"; }
            }
            n.Col = n.External ? 0 : ColumnOf(n.Role);
            nodes[id] = n;
            g.Nodes.Add(n);
            return n;
        }
        foreach (var (k, v) in agg.OrderByDescending(a => a.Value.W))
            g.Edges.Add(new GEdge { From = Node(k.Item1), To = Node(k.Item2), PerSec = v.W, Irq = v.Irq });
        Layout(g);
        return g;
    }

    public static void Layout(WakeGraph g)
    {
        if (g.Nodes.Count == 0) return;
        var used = g.Nodes.Select(n => n.Col).Distinct().OrderBy(c => c).ToList();
        var cols = used.ToDictionary(c => c, c => g.Nodes.Where(n => n.Col == c)
            .OrderByDescending(n => g.Edges.Where(e => e.From == n || e.To == n).Sum(e => e.PerSec)).ToList());
        var index = new Dictionary<GNode, double>();
        void Reindex() { foreach (var list in cols.Values) for (int i = 0; i < list.Count; i++) index[list[i]] = i; }
        Reindex();
        for (int pass = 0; pass < 6; pass++)
        {
            foreach (var c in pass % 2 == 0 ? used : Enumerable.Reverse(used).ToList())
            {
                var list = cols[c];
                var bary = new Dictionary<GNode, double>();
                foreach (var n in list)
                {
                    var neigh = g.Edges.Where(e => e.From == n || e.To == n).Select(e => e.From == n ? e.To : e.From).Where(o => o.Col != c).ToList();
                    bary[n] = neigh.Count == 0 ? index[n] : neigh.Average(o => index[o]);
                }
                cols[c] = list.OrderBy(n => bary[n]).ThenBy(n => index[n]).ToList();
                Reindex();
            }
        }
        int maxRows = cols.Values.Max(l => l.Count);
        for (int ci = 0; ci < used.Count; ci++)
        {
            var list = cols[used[ci]];
            float offset = (maxRows - list.Count) * WakeGraph.RowH / 2f;
            for (int i = 0; i < list.Count; i++)
            {
                list[i].X = ci * WakeGraph.ColW;
                list[i].Y = offset + i * WakeGraph.RowH;
            }
        }
    }
}
