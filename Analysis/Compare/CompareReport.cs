using System.Globalization;
using System.Text.Json;
using System.Text;

namespace ThreadScope;

internal sealed class CompareRow
{
    public string Metric = "", A = "", B = "", Change = "", Percent = "", Verdict = "";
    public int Kind;
    public bool Counted;
}

internal static class CompareReport
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private sealed record Def(string Name, Func<ThreadMetrics, double> Get, string Fmt, int Better, double Floor);

    private static readonly Def[] Defs =
    {
        new("Running, % of one core", m => m.RunCorePct, "F1", 0, 0.5),
        new("Runnable but no core, % of time", m => m.ReadyPct, "F2", -1, 0.05),
        new("Asleep, % of time", m => m.AsleepPct, "F1", 0, 0.5),
        new("Switched in, per s", m => m.SwitchInsPerSec, "F0", 0, 5),
        new("Run slice avg, us", m => m.SliceAvgUs, "F0", 0, 1),
        new("Run slice p99, us", m => m.SliceP99Us, "F0", 0, 1),
        new("Preempted, per s", m => m.PreemptedPerSec, "F1", -1, 0.5),
        new("Stops by preemption, % of stops", m => m.StopsPreemptedPct, "F1", -1, 0.3),
        new("Ready latency avg, us", m => m.LatAvgUs, "F1", -1, 1),
        new("Ready latency p95, us", m => m.LatP95Us, "F0", -1, 2),
        new("Ready latency p99, us", m => m.LatP99Us, "F0", -1, 5),
        new("Ready latency max, us", m => m.LatMaxUs, "F0", -1, 20),
        new("Wait after preemption, per s", m => m.PwPerSec, "F1", -1, 0.5),
        new("Wait after preemption avg, us", m => m.PwAvgUs, "F1", -1, 1),
        new("Wait after preemption p99, us", m => m.PwP99Us, "F0", -1, 5),
        new("Wait after preemption max, us", m => m.PwMaxUs, "F0", -1, 20),
        new("Time lost to preemption, ms per s", m => m.PwMsPerSec, "F2", -1, 0.02),
        new("Sleep between wake-ups avg, us", m => m.SleepAvgUs, "F0", 0, 1),
        new("Core changes, % of switch-ins", m => m.MigrationsPct, "F1", -1, 0.5),
        new("Core changes, per s", m => m.MigrationsPerSec, "F1", -1, 1),
        new("Switched in onto an idle core, %", m => m.FromIdlePct, "F1", 1, 1),
        new("Left the core idle, %", m => m.ToIdlePct, "F1", 0, 1),
        new("Woken, per s", m => m.WakesInPerSec, "F0", 0, 5),
        new("Wakes others, per s", m => m.WakesOutPerSec, "F0", 0, 5),
        new("Interrupt time (ISR), ms per s", m => m.IsrMsPerSec, "F3", -1, 0.005),
        new("Deferred work time (DPC), ms per s", m => m.DpcMsPerSec, "F3", -1, 0.005),
        new("Preemptions caused, per s", m => m.PreemptsCausedPerSec, "F1", 0, 0.5),
    };

    private static CompareRow MakeRow(string name, double x, double y, string fmt, int betterDir, double floor, ref int better, ref int worse, ref int noise)
    {
        var r = new CompareRow { Metric = name, A = x.ToString(fmt, Inv), B = y.ToString(fmt, Inv) };
        double diff = y - x;
        r.Change = (diff >= 0 ? "+" : "") + diff.ToString(fmt, Inv);
        double pct = Math.Abs(x) > 1e-9 ? diff / Math.Abs(x) * 100 : (Math.Abs(y) > 1e-9 ? double.PositiveInfinity : 0);
        r.Percent = double.IsInfinity(pct) ? "new" : (pct >= 0 ? "+" : "") + pct.ToString("F0", Inv) + "%";
        if (Math.Abs(x) < 1e-9 && Math.Abs(y) < 1e-9) return r;
        bool small = Math.Abs(diff) < floor || Math.Abs(pct) < 10;
        if (betterDir == 0) r.Verdict = small ? "" : (diff > 0 ? "more" : "less");
        else if (small) { r.Verdict = "noise"; r.Kind = 2; r.Counted = true; noise++; }
        else
        {
            bool good = betterDir < 0 ? diff < 0 : diff > 0;
            r.Verdict = good ? "better" : "worse";
            r.Kind = good ? 1 : -1;
            r.Counted = true;
            if (good) better++; else worse++;
        }
        return r;
    }

    private static CompareRow Header(string text) => new() { Metric = text };

    public static List<CompareRow> BuildOverview(RecordingSnapshot a, RecordingSnapshot b, out string summary)
    {
        var rows = new List<CompareRow>();
        int better = 0, worse = 0, noise = 0;
        var ta = a.Threads.Values.ToList(); var tb = b.Threads.Values.ToList();
        bool IsMain(ThreadMetrics m) => m.Role == "Main";
        double Sum(List<ThreadMetrics> l, Func<ThreadMetrics, double> f) => l.Sum(f);
        double WaitMs(ThreadMetrics m) => m.ReadyPct * 10;

        void Add(string name, double x, double y, string fmt, int dir, double floor) =>
            rows.Add(MakeRow(name, x, y, fmt, dir, floor, ref better, ref worse, ref noise));

        rows.Add(Header("-- Whole process: sum over all threads that ran --"));
        Add("Threads that ran", ta.Count, tb.Count, "F0", 0, 1);
        Add("CPU used, cores", Sum(ta, m => m.RunCorePct) / 100, Sum(tb, m => m.RunCorePct) / 100, "F2", 0, 0.02);
        Add("Waiting for a core, ms per s (all threads)", Sum(ta, WaitMs), Sum(tb, WaitMs), "F1", -1, 0.5);
        Add("Preempted, per s (all threads)", Sum(ta, m => m.PreemptedPerSec), Sum(tb, m => m.PreemptedPerSec), "F0", -1, 5);
        Add("Time lost to preemption, ms per s", Sum(ta, m => m.PwMsPerSec), Sum(tb, m => m.PwMsPerSec), "F1", -1, 0.5);
        Add("Core changes, per s", Sum(ta, m => m.MigrationsPerSec), Sum(tb, m => m.MigrationsPerSec), "F0", -1, 5);
        Add("Switched in, per s", Sum(ta, m => m.SwitchInsPerSec), Sum(tb, m => m.SwitchInsPerSec), "F0", 0, 50);
        Add("Preemptions caused, per s", Sum(ta, m => m.PreemptsCausedPerSec), Sum(tb, m => m.PreemptsCausedPerSec), "F0", 0, 5);
        double si1 = Sum(ta, m => m.SwitchInsPerSec), si2 = Sum(tb, m => m.SwitchInsPerSec);
        Add("Ready latency avg, us (weighted by switch-ins)", si1 > 0 ? Sum(ta, m => m.LatAvgUs * m.SwitchInsPerSec) / si1 : 0,
            si2 > 0 ? Sum(tb, m => m.LatAvgUs * m.SwitchInsPerSec) / si2 : 0, "F1", -1, 1);
        Add("Interrupt time (ISR+DPC), ms per s", Sum(ta, m => m.IsrMsPerSec + m.DpcMsPerSec), Sum(tb, m => m.IsrMsPerSec + m.DpcMsPerSec), "F2", -1, 0.02);

        var ma = ta.Where(IsMain).ToList(); var mb = tb.Where(IsMain).ToList();
        var oa = ta.Where(m => !IsMain(m)).ToList(); var ob = tb.Where(m => !IsMain(m)).ToList();
        rows.Add(Header("-- Main thread against everybody else (does the main thread win at the others' cost?) --"));
        Add("Main thread: waiting for a core, ms per s", Sum(ma, WaitMs), Sum(mb, WaitMs), "F1", -1, 0.5);
        Add("Main thread: preempted, per s", Sum(ma, m => m.PreemptedPerSec), Sum(mb, m => m.PreemptedPerSec), "F1", -1, 1);
        Add("Main thread: takes cores from others, per s", Sum(ma, m => m.PreemptsCausedPerSec), Sum(mb, m => m.PreemptsCausedPerSec), "F1", 0, 1);
        Add("All other threads: waiting for a core, ms per s", Sum(oa, WaitMs), Sum(ob, WaitMs), "F1", -1, 0.5);
        Add("All other threads: preempted, per s", Sum(oa, m => m.PreemptedPerSec), Sum(ob, m => m.PreemptedPerSec), "F0", -1, 5);
        Add("All other threads: time lost to preemption, ms per s", Sum(oa, m => m.PwMsPerSec), Sum(ob, m => m.PwMsPerSec), "F1", -1, 0.5);

        var both = a.Threads.Where(k => b.Threads.ContainsKey(k.Key)).Select(k => (A: k.Value, B: b.Threads[k.Key])).ToList();
        string Name(ThreadMetrics m) => (m.Role.Length > 0 ? $"[{m.Role}] " : "") + m.Title;
        var waitMovers = both.Where(p => Math.Abs(WaitMs(p.B) - WaitMs(p.A)) >= 0.5 && Math.Abs(WaitMs(p.B) - WaitMs(p.A)) >= 0.1 * Math.Max(WaitMs(p.A), 0.001))
            .OrderByDescending(p => Math.Abs(WaitMs(p.B) - WaitMs(p.A))).Take(10).ToList();
        if (waitMovers.Count > 0)
        {
            rows.Add(Header("-- Threads whose waiting for a core changed most --"));
            foreach (var p in waitMovers) Add(Name(p.A), WaitMs(p.A), WaitMs(p.B), "F1", -1, 0.5);
        }
        var causeMovers = both.Where(p => Math.Abs(p.B.PreemptsCausedPerSec - p.A.PreemptsCausedPerSec) >= 1)
            .OrderByDescending(p => Math.Abs(p.B.PreemptsCausedPerSec - p.A.PreemptsCausedPerSec)).Take(8).ToList();
        if (causeMovers.Count > 0)
        {
            rows.Add(Header("-- Threads that take cores from others more or less often (per s) --"));
            foreach (var p in causeMovers) Add(Name(p.A), p.A.PreemptsCausedPerSec, p.B.PreemptsCausedPerSec, "F1", 0, 1);
        }
        int onlyA = a.Threads.Count(k => !b.Threads.ContainsKey(k.Key)), onlyB = b.Threads.Count(k => !a.Threads.ContainsKey(k.Key));
        if (onlyA + onlyB > 0) rows.Add(new CompareRow { Metric = "Threads only in A / only in B", A = onlyA.ToString(), B = onlyB.ToString() });

        summary = $"All threads, B against A: {better} better, {worse} worse, {noise} within noise. Sums are per second of recording; changes under 10% are noise.";
        return rows;
    }

    public static List<CompareRow> Build(ThreadMetrics? a, ThreadMetrics? b, int cpus, out string summary)
    {
        var rows = new List<CompareRow>();
        summary = "";
        if (a == null || b == null) { summary = "This thread is missing in one of the recordings."; return rows; }

        rows.Add(new CompareRow { Metric = "Setup when recorded", A = a.Setup, B = b.Setup });
        rows.Add(new CompareRow { Metric = "Recording length, s", A = a.Seconds.ToString("F1", Inv), B = b.Seconds.ToString("F1", Inv) });
        rows.Add(new CompareRow { Metric = "Last scheduler priority", A = a.Prio >= 0 ? a.Prio.ToString() : "?", B = b.Prio >= 0 ? b.Prio.ToString() : "?" });

        int better = 0, worse = 0, noise = 0;
        foreach (var d in Defs)
            rows.Add(MakeRow(d.Name, d.Get(a), d.Get(b), d.Fmt, d.Better, d.Floor, ref better, ref worse, ref noise));

        double ta = a.CoreRunMs.Sum(), tb = b.CoreRunMs.Sum();
        for (int c = 0; c < Math.Max(cpus, Math.Max(a.CoreRunMs.Length, b.CoreRunMs.Length)); c++)
        {
            double ca = c < a.CoreRunMs.Length && ta > 0 ? a.CoreRunMs[c] * 100 / ta : 0;
            double cb = c < b.CoreRunMs.Length && tb > 0 ? b.CoreRunMs[c] * 100 / tb : 0;
            if (ca < 0.5 && cb < 0.5) continue;
            double diff = cb - ca;
            rows.Add(new CompareRow { Metric = $"Share of its run time on core {c}, %", A = ca.ToString("F1", Inv), B = cb.ToString("F1", Inv), Change = (diff >= 0 ? "+" : "") + diff.ToString("F1", Inv) });
        }

        summary = $"B against A: {better} better, {worse} worse, {noise} within noise (changes under 10% are treated as noise: two runs of the same setup differ by that much).";
        return rows;
    }

    public static string AsText(string titleA, string titleB, string thread, List<CompareRow> rows, string summary)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Thread: " + thread);
        sb.AppendLine("A: " + titleA);
        sb.AppendLine("B: " + titleB);
        sb.AppendLine(summary);
        sb.AppendLine();
        foreach (var r in rows)
            sb.AppendLine($"{r.Metric,-40} A {r.A,-14} B {r.B,-14} {r.Change,-10} {r.Percent,-7} {r.Verdict}");
        return sb.ToString();
    }
}
