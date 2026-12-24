namespace ThreadScope;

internal static partial class InspectorReport
{
    private const string NotRecorded = "Not recorded: tick \"Extended data\" on the ETW tab and record again.";

    public static string Unavailable(string section) =>
        section == "SMT sibling" && !Topology.HasSmt ? "SMT is off or not supported" :
        section == "P / E cores" && !Topology.IsHybrid ? "no P and E cores on this CPU" : "";

    private static InspSection Sec(string title, params (string, int, bool)[] cols) => new() { Title = title, Cols = cols };

    private static IEnumerable<InspSection> ExtraSections(EtwResult r, uint tid, EtwThreadStat? st, Func<uint, string> who, Func<ulong, string> frame)
    {
        ThreadExtra? t = null;
        r.Extra?.Threads.TryGetValue(tid, out t);
        yield return Rhythm(r, t);
        yield return Chains(r, t, who);
        yield return SmtSection(r, t, who);
        yield return CoreTypes(r, st);
        yield return Priorities(r, t);
        yield return HotFunctions(r, t, frame);
        yield return DiskFaults(r, tid);
        yield return Clock(r, tid, st);
    }

    private static InspSection Rhythm(EtwResult r, ThreadExtra? t)
    {
        var s = Sec("Rhythm", ("Metric", 260, false), ("Value", 200, false), ("What it means", 700, false));
        if (r.Extra == null) { s.Note = NotRecorded; return s; }
        if (t == null || t.Interval.Count == 0) { s.Note = "It was woken fewer than two times."; return s; }
        var h = t.Interval;
        void Row(string a, string b, string c = "") => s.Rows.Add(new[] { a, b, c });
        Row("Wake-up intervals", N(h.Count));
        Row("Average interval", $"{F1(h.AvgUs / 1000)} ms", $"about {F1(1e6 / Math.Max(1, h.AvgUs))} wake-ups per second");
        Row("Median (p50)", $"{(h.Percentile(0.5) / 1000).ToString("F2", Inv)} ms");
        Row("p95", $"{(h.Percentile(0.95) / 1000).ToString("F2", Inv)} ms");
        Row("p99", $"{(h.Percentile(0.99) / 1000).ToString("F2", Inv)} ms", "1% of the pauses are longer than this");
        Row("p99 / median", $"{F1(h.Percentile(0.99) / Math.Max(1, h.Percentile(0.5)))}x", "close to 1 = steady rhythm; large = uneven (threads that serve several jobs are uneven by nature)");
        foreach (var (us, at) in t.Gaps.OrderByDescending(g => g.Us))
            Row($"Long pause at {(at / 1000).ToString("F2", Inv)} s", $"{F1(us / 1000.0)} ms", "time since the previous wake-up; compare with the timeline above");
        return s;
    }

    private static InspSection Chains(EtwResult r, ThreadExtra? t, Func<uint, string> who)
    {
        var s = Sec("Wake chain", ("Stall", 310, false), ("Step", 190, false), ("Thread", 560, false),
            ("Slept us", 90, true), ("Waited for core us", 180, true), ("Why it slept", 170, false), ("", 140, false));
        if (r.Extra == null) { s.Note = NotRecorded; return s; }
        if (t == null) return s;
        void Add(List<ChainRec> list, string kind)
        {
            foreach (var c in list.OrderByDescending(c => c.StallUs))
            {
                long worst = c.Links.Max(l => l.SleptUs);
                for (int i = 0; i < c.Links.Count; i++)
                {
                    var l = c.Links[i];
                    s.Rows.Add(new[]
                    {
                        i == 0 ? $"{kind} {N(c.StallUs)} us at {(c.AtMs / 1000).ToString("F2", Inv)} s" : "",
                        i == 0 ? "this thread" : $"woken by (level {i})",
                        l.Tid == 0 ? "interrupt / DPC / idle core" : who(l.Tid),
                        l.Key == -1 && l.SleptUs == 0 ? "" : N(l.SleptUs),
                        l.Key == -1 && l.LatUs == 0 ? "" : N(l.LatUs),
                        l.Key >= 0 && l.SleptUs > 0 ? WaitInfo.Name(l.Key & 0xFF) : "",
                        worst >= 1000 && l.SleptUs == worst && c.Links.Count > 1 ? "longest sleep" : "",
                    });
                }
            }
        }
        Add(t.Waits, "waited for core");
        Add(t.Sleeps, "slept");
        s.Note = "The six longest waits for a core and the six longest sleeps. Read each block downwards: the thread, who woke it, who woke that one. " +
                 "A long sleep is normal for a thread that simply had nothing to do.";
        return s;
    }

    private static InspSection SmtSection(EtwResult r, ThreadExtra? t, Func<uint, string> who)
    {
        var s = Sec("SMT sibling", ("On the other logical processor of its core", 620, false), ("Time ms", 100, true), ("Of its run time", 120, true));
        if (Unavailable(s.Title) is { Length: > 0 } why) { s.Note = "Unavailable: " + why + "."; return s; }
        if (r.Extra == null) { s.Note = NotRecorded; return s; }
        if (t == null || t.Sibling.Count == 0) return s;
        long total = t.Sibling.Values.Sum();
        foreach (var (other, us) in t.Sibling.OrderByDescending(k => k.Value).Take(40))
            s.Rows.Add(new[] { other == 0 ? "nothing (sibling idle)" : who(other), F1(us / 1000.0), Pct(us, total) });
        s.Note = "What ran on the SMT sibling while this thread was running. A busy sibling shares the same physical core and slows both.";
        return s;
    }

    private static InspSection CoreTypes(EtwResult r, EtwThreadStat? st)
    {
        var s = Sec("P / E cores", ("Core", 160, false), ("Type", 70, false), ("Ran ms", 100, true), ("Of its run time", 120, true));
        if (Unavailable(s.Title) is { Length: > 0 } why) { s.Note = "Unavailable: " + why + "."; return s; }
        if (st == null) return s;
        var cpus = Enumerable.Range(0, r.CpuCount).ToList();
        double total = cpus.Sum(c => st.RunUs[c]);
        foreach (var g in cpus.GroupBy(Topology.TypeName).OrderByDescending(g => g.Key))
        {
            double us = g.Sum(c => st.RunUs[c]);
            s.Rows.Add(new[] { $"All {g.Key}-cores", g.Key, F1(us / 1000), Pct(us, total) });
        }
        foreach (var c in cpus.Where(c => st.RunUs[c] > 0).OrderByDescending(c => st.RunUs[c]))
            s.Rows.Add(new[] { $"core {c}", Topology.TypeName(c), F1(st.RunUs[c] / 1000.0), Pct(st.RunUs[c], total) });
        return s;
    }

    private static InspSection Priorities(EtwResult r, ThreadExtra? t)
    {
        var s = Sec("Priority history", ("Priority", 90, true), ("Ran ms", 100, true), ("Of its time", 100, true),
            ("Switched in", 100, true), ("Avg wake latency us", 190, true), ("Preempted", 90, true));
        if (r.Extra == null) { s.Note = NotRecorded; return s; }
        if (t == null) return s;
        double total = t.PrioRunUs.Sum();
        for (int p = 0; p < 32; p++)
        {
            if (t.PrioRunUs[p] == 0 && t.PrioIns[p] == 0) continue;
            s.Rows.Add(new[]
            {
                p.ToString(), F1(t.PrioRunUs[p] / 1000.0), Pct(t.PrioRunUs[p], total), t.PrioIns[p].ToString(),
                t.PrioLatN[p] > 0 ? N((double)t.PrioLatUs[p] / t.PrioLatN[p]) : "", t.PrioPreempted[p].ToString(),
            });
        }
        s.Note = "Scheduler priority at each context switch. Levels above its lowest usual one are boosts (or a priority you changed).";
        return s;
    }

    private static InspSection HotFunctions(EtwResult r, ThreadExtra? t, Func<ulong, string> frame)
    {
        var s = Sec("Hot functions", ("Kind", 90, false), ("Module / function", 620, false), ("Samples", 90, true), ("Share", 80, true));
        if (r.Extra == null) { s.Note = NotRecorded; return s; }
        if (t == null || t.Samples.Count == 0) { s.Note = "No CPU samples for this thread (it ran very little, or the system did not allow profiling)."; return s; }
        double total = t.Samples.Values.Sum();
        var named = t.Samples.OrderByDescending(k => k.Value).Take(400).Select(k => (Name: frame(k.Key), k.Value)).ToList();

        static string Module(string n)
        {
            int cut = n.IndexOf('!');
            if (cut < 0) cut = n.IndexOf("+0x", StringComparison.Ordinal);
            return cut > 0 ? n.Substring(0, cut) : n;
        }
        foreach (var g in named.GroupBy(x => Module(x.Name), StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Sum(x => x.Value)).Take(12))
            s.Rows.Add(new[] { "module", g.Key, g.Sum(x => x.Value).ToString(), Pct(g.Sum(x => x.Value), total) });
        foreach (var g in named.GroupBy(x => x.Name).OrderByDescending(g => g.Sum(x => x.Value)).Take(60))
            s.Rows.Add(new[] { "function", g.Key, g.Sum(x => x.Value).ToString(), Pct(g.Sum(x => x.Value), total) });
        s.Note = "About one sample per millisecond of running time. Without symbols a \"function\" is an address inside a module.";
        return s;
    }

    private static InspSection DiskFaults(EtwResult r, uint tid)
    {
        var s = Sec("Disk and page faults", ("Scope", 110, false), ("Operation", 110, false), ("File", 620, false),
            ("Times", 70, true), ("KB", 90, true), ("Total ms", 90, true), ("Max ms", 80, true), ("Max at s", 80, true));
        if (r.Extra == null) { s.Note = NotRecorded; return s; }
        var x = r.Extra;
        string Name(ulong key) => x.Files.TryGetValue(key, out var n) ? PathUtil.DeviceToDos(n) : "(file name not reported)";
        string Kind(byte k) => k == 0 ? "disk read" : k == 1 ? "disk write" : "hard page fault";
        int pid = r.PidOf(tid);
        void Add(string scope, IEnumerable<KeyValuePair<(uint Tid, ulong File, byte Kind), IoAgg>> items)
        {
            var groups = items.GroupBy(k => (k.Key.Kind, k.Key.File))
                .Select(g => (g.Key.Kind, g.Key.File, Count: g.Sum(v => v.Value.Count), Bytes: g.Sum(v => v.Value.Bytes), Us: g.Sum(v => v.Value.Us),
                              Worst: g.OrderByDescending(v => v.Value.MaxUs).First().Value))
                .OrderByDescending(g => g.Us).Take(30);
            foreach (var g in groups)
                s.Rows.Add(new[] { scope, Kind(g.Kind), Name(g.File), g.Count.ToString(), N(g.Bytes / 1024.0), F1(g.Us / 1000.0),
                    F1(g.Worst.MaxUs / 1000.0), (g.Worst.MaxAtMs / 1000).ToString("F2", Inv) });
        }
        Add("this thread", x.Io.Where(k => k.Key.Tid == tid));
        Add("whole process", x.Io.Where(k => r.PidOf(k.Key.Tid) == pid));
        s.Note = "A hard page fault stops the thread until the data is read from disk. Cached writes are often issued later by the System process, so they may be missing here.";
        return s;
    }

    private static InspSection Clock(EtwResult r, uint tid, EtwThreadStat? st)
    {
        var s = Sec("Core frequency", ("Item", 420, false), ("Thread ran ms", 150, true), ("Avg MHz", 90, true), ("Min MHz", 90, true), ("Max MHz", 90, true), ("Base MHz", 90, true));
        if (r.Extra == null) { s.Note = NotRecorded; return s; }
        var f = r.Extra.Freq;
        if (f.Count == 0 || st == null) { s.Note = "No frequency data (the Windows performance counters are unavailable)."; return s; }
        for (int c = 0; c < Math.Min(r.CpuCount, f[0].Mhz.Length); c++)
        {
            if (st.RunUs[c] == 0) continue;
            var v = f.Select(x => x.Mhz[c]).Where(m => m > 0).ToList();
            if (v.Count == 0) continue;
            s.Rows.Add(new[] { $"core {c}", F1(st.RunUs[c] / 1000.0), N(v.Average()), N(v.Min()), N(v.Max()), N(f[0].Base[c]) });
        }
        if (r.Deep.TryGetValue(tid, out var dp))
            foreach (var i in dp.VictimLog.Items.OrderByDescending(i => i.Us).Take(10))
            {
                long at = r.T0 + (long)(i.AtMs * 1000 * r.TicksPerUs);
                var near = f.MinBy(x => Math.Abs(x.Time - at));
                if (i.Cpu >= near.Mhz.Length) continue;
                string m = N(near.Mhz[i.Cpu]);
                s.Rows.Add(new[] { $"during stall of {N(i.Us)} us at {(i.AtMs / 1000).ToString("F2", Inv)} s (core {i.Cpu})", "", m, "", "", N(near.Base[i.Cpu]) });
            }
        s.Note = "Effective clock sampled every 100 ms over the whole recording (not only while this thread ran). An idle core can show a low value.";
        return s;
    }
}
