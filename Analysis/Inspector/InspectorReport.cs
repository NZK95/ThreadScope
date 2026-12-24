using System.Globalization;
using System.Text;

namespace ThreadScope;

internal static partial class InspectorReport
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static string N(double v) => v.ToString("N0", Inv);
    private static string F1(double v) => v.ToString("F1", Inv);
    private static string Pct(double a, double b) => b <= 0 ? "" : (a * 100 / b).ToString("F1", Inv) + "%";

    public static Inspection Build(EtwResult r, uint tid, Func<uint, string> who, Func<uint, bool>? hasName = null, Func<ulong, string>? frame = null)
    {
        hasName ??= _ => false;
        var res = new Inspection { Tid = tid, Seconds = Math.Max(0.001, r.Seconds), Title = who(tid) };
        r.Stats.TryGetValue(tid, out var st);
        r.Deep.TryGetValue(tid, out var dp);
        double secs = res.Seconds;
        double runMs = st == null ? 0 : st.RunUs.Take(r.CpuCount).Sum() / 1000.0;

        if (dp != null)
        {
            int n = Math.Min(dp.BucketRunUs.Length, (int)(secs * 1000 / EtwResult.BucketMs) + 1);
            res.RunPct = new double[n]; res.MaxWaitUs = new double[n]; res.Preempts = new int[n];
            for (int i = 0; i < n; i++)
            {
                res.RunPct[i] = dp.BucketRunUs[i] / (EtwResult.BucketMs * 10.0);
                res.MaxWaitUs[i] = dp.BucketMaxWaitUs[i];
                res.Preempts[i] = dp.BucketPreempts[i];
            }
        }

        res.Sections.Add(Summary(r, tid, st, dp, runMs, secs));
        res.Sections.Add(Waits(r, dp));
        res.Sections.Add(PreemptedBy(r, dp, who, hasName));
        res.Sections.Add(Preempts(r, tid, dp, who, hasName));
        res.Sections.Add(Cores(r, tid, st, who));
        res.Sections.Add(Wakes(r, tid, dp, secs, who));
        res.Sections.Add(Interrupts(r, dp, runMs));
        res.Sections.Add(Neighbours(dp, who));
        res.Sections.Add(Stalls(dp, who));
        res.Sections.Add(Distributions(st, dp));
        res.Sections.AddRange(ExtraSections(r, tid, st, who, frame ?? (a => $"0x{a:X}")));
        return res;
    }

    public static readonly string[] SectionNames =
    {
        "Summary", "Why it waits", "Preempted by", "Preempts others", "Cores and neighbours", "Wake-ups",
        "Interrupts hitting it", "Before / after on the core", "Worst stalls", "Distributions",
        "Rhythm", "Wake chain", "SMT sibling", "P / E cores", "Priority history", "Hot functions", "Disk and page faults", "Core frequency",
    };

    private static InspSection Summary(EtwResult r, uint tid, EtwThreadStat? st, EtwThreadDeep? dp, double runMs, double secs)
    {
        var s = new InspSection
        {
            Title = "Summary",
            Cols = new[] { ("Metric", 270, false), ("Value", 230, false), ("What it means", 760, false) },
        };
        void Row(string a, string b, string c = "") => s.Rows.Add(new[] { a, b, c });

        Row("Recording", $"{secs:F1} s, {r.CpuCount} cores");
        if (st == null || dp == null)
        {
            s.Note = "This thread did not run during the recording.";
            return s;
        }

        double readyMs = (st.Lat.SumUs + dp.PreemptWait.SumUs) / 1000.0;
        double sleepMs = dp.Sleep.SumUs / 1000.0;
        Row("Running", $"{N(runMs)} ms  ({runMs / (secs * 10):F1}% of one core)", "time on a core, including the interrupts that hit it (see below)");
        Row("Runnable but no core", $"{N(readyMs)} ms  ({readyMs / (secs * 10):F2}% of the time)",
            "wanted to run and was waiting for a core: ready latency after a wake-up plus waits after being preempted");
        Row("Asleep", $"{N(sleepMs)} ms  ({sleepMs / (secs * 10):F1}% of the time)", "blocked in a wait, measured from going to sleep until it was woken");
        Row("Switched in", $"{N(dp.SwitchIns)}  ({dp.SwitchIns / secs:F0}/s)", "context switches that put it on a core");
        Row("Run slice", $"avg {dp.Slice.AvgUs:F0} us, p95 {dp.Slice.Percentile(0.95):F0}, p99 {dp.Slice.Percentile(0.99):F0}, max {dp.Slice.MaxUs}",
            "how long it runs before it stops; short slices mean lots of hand-offs");
        int stops = dp.OutWaiting + dp.OutPreempted + dp.OutOther;
        Row("It stops because", $"waits {dp.OutWaiting}, preempted {dp.OutPreempted} ({Pct(dp.OutPreempted, stops)}), other {dp.OutOther}",
            "waits are voluntary (it had nothing to do or needs something); preempted means a core was taken while it still wanted to run");
        Row("Ready latency after wake", st.Lat.Count == 0 ? "-" : $"avg {st.Lat.AvgUs:F0} us, p95 {st.Lat.Percentile(0.95):F0}, p99 {st.Lat.Percentile(0.99):F0}, max {st.Lat.MaxUs}",
            "time between being woken and getting a core; large values with an idle core before it point to deep C-states or interrupt latency");
        Row("Wait after preemption", dp.PreemptWait.Count == 0 ? "-" : $"{dp.PreemptWait.Count}x, avg {dp.PreemptWait.AvgUs:F0} us, p99 {dp.PreemptWait.Percentile(0.99):F0}, max {dp.PreemptWait.MaxUs}, total {dp.PreemptWait.SumUs / 1000.0:F1} ms",
            "time lost each time something took its core (not included in the ready latency above)");
        Row("Sleep between wake-ups", dp.Sleep.Count == 0 ? "-" : $"avg {dp.Sleep.AvgUs:F0} us, p50 {dp.Sleep.Percentile(0.5):F0}, p99 {dp.Sleep.Percentile(0.99):F0}, max {dp.Sleep.MaxUs}",
            "how long it stays blocked each time");
        Row("Core changes", $"{dp.Migrations} ({Pct(dp.Migrations, dp.SwitchIns)} of switch-ins)", "moves between cores lose cache; with affinity this goes to 0");
        Row("Switched in onto an idle core", Pct(dp.FromIdleCore, dp.SwitchIns), "the core was idle before it (nobody had to be pushed off)");
        Row("Left the core idle", Pct(dp.ToIdleCore, dp.SwitchIns), "when it stopped nothing else wanted the core");
        Row("Wake-ups", $"in {st.WakesIn / secs:F0}/s, out {st.WakesOut / secs:F0}/s", "how often it is woken and how often it wakes others");
        Row("Interrupts while running", $"ISR {dp.IsrUs / 1000.0:F2} ms ({dp.IsrCount}), DPC {dp.DpcUs / 1000.0:F2} ms ({dp.DpcCount})" +
            (runMs > 0 ? $"  =  {(dp.IsrUs + dp.DpcUs) / (runMs * 10.0):F2}% of its run time" : ""),
            r.IntrCaptured ? "time taken from this thread by driver interrupt handlers on its core" : "interrupt capture was off for this recording");
        Row("Preemptions caused", $"{dp.PreemptsCaused}", "how many times it took a core from a thread that still wanted to run");
        Row("Last scheduler priority", dp.Prio >= 0 ? dp.Prio.ToString() : "?", "0-31, from the context switch events (16+ is the real-time range)");
        return s;
    }

    private static InspSection Waits(EtwResult r, EtwThreadDeep? dp)
    {
        var s = new InspSection
        {
            Title = "Why it waits",
            Cols = new[] { ("Wait reason", 170, false), ("Mode", 60, false), ("Times", 70, true), ("Share", 66, true), ("Asleep ms", 88, true), ("Avg us", 80, true), ("What it usually means", 700, false) },
        };
        if (dp == null || dp.WaitCount.Count == 0) { s.Note = "No voluntary waits recorded."; return s; }
        int total = dp.WaitCount.Values.Sum();
        foreach (var (key, count) in dp.WaitCount.OrderByDescending(k => dp.WaitSleepUs.GetValueOrDefault(k.Key)).ThenByDescending(k => k.Value))
        {
            int reason = key & 0xFF, mode = (key >> 8) & 0xFF;
            long us = dp.WaitSleepUs.GetValueOrDefault(key);
            s.Rows.Add(new[]
            {
                WaitInfo.Name(reason), mode == 0 ? "kernel" : "user", count.ToString(), Pct(count, total),
                F1(us / 1000.0), count > 0 && us > 0 ? N((double)us / count) : "", WaitInfo.Hint(reason, mode),
            });
        }
        s.Note = "Sorted by total time asleep. Asleep time is only counted for waits that ended inside the recording.";
        return s;
    }

    private static readonly string PreemptDetailNote =
        "One row per distinct priority / reason / core combination, grouped by thread and sorted by the time it cost. " +
        "\"Priority\" is the scheduler priority of the thread that took the core vs. the one that lost it, at that moment. " +
        "\"On core\" is the core the collision itself happened on. \"Moved to\" is the core the losing thread resumed on " +
        "once it got a core back; \"same core\" means it did not move. A name shown in orange is a real thread name, not " +
        "a raw start address.";

    private static void AddPreemptRows(InspSection s, uint nameTid, Dictionary<PreemptSig, PreemptDetail> byShape, int total,
        Func<uint, string> who, Func<uint, bool> hasName, int take)
    {
        string name = who(nameTid);
        bool named = hasName(nameTid);
        foreach (var (sig, p) in byShape.OrderByDescending(k => k.Value.LostUs).ThenByDescending(k => k.Value.Count).Take(take))
            s.AddRow(new[]
            {
                name,
                $"{sig.AggressorPrio} vs {sig.VictimPrio}",
                sig.Reason >= 0 ? WaitInfo.Name(sig.Reason) : "-",
                sig.OnCore >= 0 ? sig.OnCore.ToString() : "-",
                sig.ToCore >= 0 ? $"core {sig.ToCore}" : "same core",
                p.Count.ToString(),
                Pct(p.Count, total),
                F1(p.LostUs / 1000.0),
                p.Count > 0 ? N((double)p.LostUs / p.Count) : "",
            }, named);
    }

    private static InspSection PreemptedBy(EtwResult r, EtwThreadDeep? dp, Func<uint, string> who, Func<uint, bool> hasName)
    {
        var s = new InspSection
        {
            Title = "Preempted by",
            Cols = new[]
            {
                ("Thread that took the core", 460, false), ("Priority: it vs you", 130, true), ("Reason", 190, false),
                ("On core", 70, true), ("Moved to", 90, true), ("Times", 70, true), ("Share", 70, true),
                ("Time lost ms", 100, true), ("Avg lost us", 100, true),
            },
        };
        if (dp == null || dp.PreemptedBy.Count == 0) { s.Note = "It was never preempted while it still wanted to run."; return s; }

        int total = dp.PreemptedBy.Values.SelectMany(b => b.Values).Sum(p => p.Count);
        var groups = dp.PreemptedBy
            .Select(kv => (Tid: kv.Key, TotalLostUs: kv.Value.Values.Sum(v => v.LostUs), ByShape: kv.Value))
            .OrderByDescending(g => g.TotalLostUs)
            .ToList();

        int budget = 80;
        foreach (var g in groups)
        {
            if (budget <= 0) break;
            int take = Math.Min(budget, g.ByShape.Count);
            AddPreemptRows(s, g.Tid, g.ByShape, total, who, hasName, take);
            budget -= take;
        }
        s.Note = PreemptDetailNote;
        return s;
    }

    private static InspSection Preempts(EtwResult r, uint tid, EtwThreadDeep? dp, Func<uint, string> who, Func<uint, bool> hasName)
    {
        var s = new InspSection
        {
            Title = "Preempts others",
            Cols = new[]
            {
                ("Thread it kicked off a core", 460, false), ("Priority: you vs it", 130, true), ("Reason", 190, false),
                ("On core", 70, true), ("Moved to", 90, true), ("Times", 70, true), ("Share", 70, true),
                ("Time lost ms", 100, true), ("Avg lost us", 100, true),
            },
        };
        if (dp == null || dp.Victims.Count == 0) { s.Note = "It never took a core from a thread that still wanted to run."; return s; }

        int total = dp.Victims.Values.Sum(v => v.Count);
        var groups = dp.Victims.Keys
            .Select(vtid => (Vtid: vtid, ByShape: r.Deep.TryGetValue(vtid, out var vd) && vd.PreemptedBy.TryGetValue(tid, out var back) ? back : null))
            .Where(g => g.ByShape is { Count: > 0 })
            .Select(g => (g.Vtid, TotalLostUs: g.ByShape!.Values.Sum(v => v.LostUs), ByShape: g.ByShape!))
            .OrderByDescending(g => g.TotalLostUs)
            .ToList();

        int budget = 80;
        foreach (var g in groups)
        {
            if (budget <= 0) break;
            int take = Math.Min(budget, g.ByShape.Count);
            AddPreemptRows(s, g.Vtid, g.ByShape, total, who, hasName, take);
            budget -= take;
        }
        s.Note = "How much waiting this thread caused for the others. " + PreemptDetailNote;
        return s;
    }

    private static InspSection Cores(EtwResult r, uint tid, EtwThreadStat? st, Func<uint, string> who)
    {
        var s = new InspSection
        {
            Title = "Cores and neighbours",
            Cols = new[] { ("Core", 56, true), ("It ran ms", 80, true), ("Of its time", 80, true), ("Core busy ms", 100, true), ("ISR ms", 70, true), ("DPC ms", 70, true), ("Others on this core while it was away", 760, false) },
        };
        if (st == null) return s;
        double total = st.RunUs.Take(r.CpuCount).Sum() / 1000.0;
        for (int c = 0; c < r.CpuCount; c++)
        {
            double ms = st.RunUs[c] / 1000.0;
            if (ms <= 0) continue;
            var byProc = new Dictionary<int, double>();
            var byThread = new List<(uint Tid, double Ms)>();
            double busy = 0;
            foreach (var (otid, ost) in r.Stats)
            {
                double o = ost.RunUs[c] / 1000.0;
                if (o <= 0) continue;
                if (otid != 0) busy += o;
                if (otid == tid) continue;
                int pid = otid == 0 ? 0 : r.PidOf(otid);
                byProc[pid] = byProc.GetValueOrDefault(pid) + o;
                byThread.Add((otid, o));
            }
            var ci = r.CoreIntrs[c];
            string others = string.Join(", ", byProc.OrderByDescending(k => k.Value).Take(4).Select(k => $"{(k.Key == 0 ? "core idle" : r.ProcName(k.Key))} {N(k.Value)} ms"));
            s.Rows.Add(new[]
            {
                c.ToString(), N(ms), Pct(ms, total), N(busy),
                ci == null ? "" : F1(ci.IsrUs / 1000.0), ci == null ? "" : F1((ci.DpcUs + ci.TimerUs) / 1000.0), others,
            });
        }
        s.Note = "ISR/DPC columns are the whole core's interrupt time, not only what hit this thread.";
        return s;
    }

    private static InspSection Wakes(EtwResult r, uint tid, EtwThreadDeep? dp, double secs, Func<uint, string> who)
    {
        var s = new InspSection
        {
            Title = "Wake-ups",
            Cols = new[] { ("Direction", 110, false), ("Thread / source", 620, false), ("Times", 76, true), ("Per s", 70, true), ("Detail", 520, false) },
        };
        var rows = new List<(string Dir, string Who, int Count, string Detail)>();
        foreach (var (key, count) in r.Edges)
        {
            uint waker = (uint)(key >> 32), wakee = (uint)(key & 0xFFFFFFFF);
            if (wakee == tid)
                rows.Add(("woken by", waker == 0 ? "interrupt / DPC context" : who(waker), count, waker == 0 ? "no thread was running on that core (idle) or a DPC ran" : ""));
            else if (waker == tid)
                rows.Add(("wakes", who(wakee), count, ""));
        }
        if (dp != null)
            foreach (var (k, n) in dp.IrqWakes)
                if (r.Routines.TryGetValue(k, out var rs))
                    rows.Add(("woken by", $"{RoutineStat.KindName(rs.Kind)}: {RoutineName(rs)}", n, $"{rs.Class} driver"));
        foreach (var x in rows.OrderByDescending(x => x.Count).Take(120))
            s.Rows.Add(new[] { x.Dir, x.Who, x.Count.ToString(), F1(x.Count / secs), x.Detail });
        if (rows.Count == 0) s.Note = "No wake-ups recorded.";
        else s.Note = "A wake-up is the moment a blocked thread became runnable. Interrupt-routine rows are the same wake-ups, attributed to the driver that caused them.";
        return s;
    }

    public static string RoutineName(RoutineStat rs) =>
        rs.Module.Length > 0 ? $"{rs.Module}+0x{rs.Offset:X}" : $"0x{rs.Routine:X}";

    private static InspSection Interrupts(EtwResult r, EtwThreadDeep? dp, double runMs)
    {
        var s = new InspSection
        {
            Title = "Interrupts hitting it",
            Cols = new[] { ("Routine (driver+offset)", 360, false), ("Type", 78, false), ("Class", 80, false), ("Times", 70, true), ("Stolen ms", 80, true), ("Avg us", 70, true), ("Max us", 70, true), ("Of its run time", 100, true) },
        };
        if (!r.IntrCaptured) { s.Note = "Interrupt capture was off. Tick \"Interrupts\" in the ETW tab and record again."; return s; }
        if (dp == null || dp.Interrupted.Count == 0) { s.Note = "No ISR/DPC ran on its core while it was running."; return s; }
        foreach (var (k, h) in dp.Interrupted.OrderByDescending(x => x.Value.Us).Take(80))
        {
            r.Routines.TryGetValue(k, out var rs);
            s.Rows.Add(new[]
            {
                rs != null ? RoutineName(rs) : $"0x{k.Routine:X}", RoutineStat.KindName(k.Kind), rs?.Class ?? "", h.Count.ToString(),
                F1(h.Us / 1000.0), h.Count > 0 ? N((double)h.Us / h.Count) : "", h.MaxUs.ToString(), runMs > 0 ? (h.Us / 10.0 / runMs).ToString("F2", Inv) + "%" : "",
            });
        }
        s.Note = "ISR = the hardware interrupt handler, DPC = the deferred work it queued. Both run on the core, on top of whatever thread is there.";
        return s;
    }

    private static InspSection Neighbours(EtwThreadDeep? dp, Func<uint, string> who)
    {
        var s = new InspSection
        {
            Title = "Before / after on the core",
            Cols = new[] { ("Relation", 190, false), ("Thread", 620, false), ("Times", 76, true), ("Share", 66, true) },
        };
        if (dp == null) return s;
        void Add(string rel, Dictionary<uint, int> map)
        {
            int total = map.Values.Sum();
            foreach (var (tid, n) in map.OrderByDescending(k => k.Value).Take(12))
                s.Rows.Add(new[] { rel, tid == 0 ? "nobody (the core was idle)" : who(tid), n.ToString(), Pct(n, total) });
        }
        Add("ran on the core before", dp.After);
        Add("got the core after it", dp.Next);
        s.Note = "Shows what the thread gets in the way of and what it hands the core to. Lots of \"idle\" before means it is woken onto free cores.";
        return s;
    }

    private static InspSection Stalls(EtwThreadDeep? dp, Func<uint, string> who)
    {
        var s = new InspSection
        {
            Title = "Worst stalls",
            Cols = new[] { ("At s", 64, true), ("Who", 100, false), ("Waited us", 90, true), ("Core", 52, true), ("Thread involved", 620, false), ("Meaning", 480, false) },
        };
        if (dp == null) return s;
        var all = new List<(string Who, Incident I)>();
        all.AddRange(dp.VictimLog.Items.Select(i => ("it waited", i)));
        all.AddRange(dp.AggressorLog.Items.Select(i => ("it caused", i)));
        foreach (var (w, i) in all.OrderByDescending(x => x.I.Us).Take(40))
        {
            string meaning = w == "it waited"
                ? (i.Kind == 0
                    ? (i.Other == 0 ? "woken, then waited although the core before was idle: wake-up / C-state / interrupt latency" : "woken, then waited behind the thread on its core")
                    : "preempted, then waited to get a core back")
                : "this thread took the core and the other one waited this long";
            s.Rows.Add(new[] { (i.AtMs / 1000).ToString("F2", Inv), w, N(i.Us), i.Cpu.ToString(), i.Other == 0 ? "nobody (core idle)" : who(i.Other), meaning });
        }
        if (s.Rows.Count == 0) s.Note = "No stalls recorded.";
        else s.Note = "\"At s\" is the time since the recording started. Compare it with the timeline above.";
        return s;
    }

    private static InspSection Distributions(EtwThreadStat? st, EtwThreadDeep? dp)
    {
        var s = new InspSection
        {
            Title = "Distributions",
            Cols = new[] { ("Measure", 190, false), ("Range us", 150, false), ("Count", 80, true), ("Share", 66, true), ("", 520, false) },
        };
        if (st == null || dp == null) return s;
        void Add(string name, Hist h)
        {
            var bins = h.PowerBins();
            if (bins.Count == 0) return;
            long total = bins.Sum(b => b.Count);
            long max = bins.Max(b => b.Count);
            foreach (var (lo, hi, n) in bins)
                s.Rows.Add(new[]
                {
                    name, $"{lo:F0} - {hi:F0}", n.ToString(), Pct(n, total),
                    new string('#', (int)Math.Max(1, n * 50 / max)),
                });
        }
        Add("Ready latency (after wake)", st.Lat);
        Add("Wait after preemption", dp.PreemptWait);
        Add("Run slice", dp.Slice);
        Add("Sleep between wake-ups", dp.Sleep);
        return s;
    }

    public static string TextReport(Inspection ins)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Thread " + ins.Title);
        foreach (var sec in ins.Sections)
        {
            if (sec.Rows.Count == 0 && sec.Note.Length == 0) continue;
            sb.AppendLine().AppendLine("== " + sec.Title);
            sb.AppendLine(string.Join(" | ", sec.Cols.Select(c => c.Text)));
            foreach (var row in sec.Rows) sb.AppendLine(string.Join(" | ", row));
            if (sec.Note.Length > 0) sb.AppendLine("(" + sec.Note + ")");
        }
        return sb.ToString();
    }
}
