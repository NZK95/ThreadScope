using System.Globalization;
using System.Text;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed partial class MainForm
{
    private static string Ms(double us) => (us / 1000.0).ToString("F1", CultureInfo.InvariantCulture);

    private bool IntrAvailable(EtwResult res)
    {
        if (res.IntrCaptured && res.IntrEvents > 0) return true;
        status.Text = !res.IntrCaptured
            ? "Interrupt capture was off in this recording. Tick \"Interrupts (ISR/DPC)\" and record again."
            : "No ISR/DPC events were received (see threadscope.log).";
        return false;
    }

    private async Task ShowIntrDriversAsync(EtwResult res, ProcItem? tgt)
    {
        int serial = etwViewSerial;
        if (!IntrAvailable(res)) return;
        status.Text = "Building the interrupt report...";
        int tgtPid = tgt?.Pid ?? -1;
        var known = etwTargetRows.ToList();

        var items = await Task.Run(() =>
        {
            double secs = Math.Max(1, res.Seconds);
            int cpus = Math.Max(1, res.CpuCount);

            var stolen = new Dictionary<(byte, ulong), long>();
            if (tgtPid > 0)
                foreach (var (tid, dp) in res.Deep)
                {
                    if (res.PidOf(tid) != tgtPid) continue;
                    foreach (var (k, h) in dp.Interrupted) stolen[k] = stolen.GetValueOrDefault(k) + h.Us;
                }

            using var lab = new ThreadLabeler();
            var list = new List<ListViewItem>();
            foreach (var g in res.Routines.Values.GroupBy(x => (Module: x.Module.Length > 0 ? x.Module : "(unknown)", x.Kind)))
            {
                long count = g.Sum(x => x.Count), us = g.Sum(x => x.Us), max = g.Max(x => x.MaxUs);
                int o100 = g.Sum(x => x.Over100), o1000 = g.Sum(x => x.Over1000), wakes = g.Sum(x => x.Wakes);
                var coreUs = new long[cpus];
                foreach (var x in g) for (int c = 0; c < cpus; c++) coreUs[c] += x.CoreUs[c];
                string cores = string.Join(", ", Enumerable.Range(0, cpus).Where(c => coreUs[c] > 0).OrderByDescending(c => coreUs[c]).Take(3)
                    .Select(c => $"{c}: {coreUs[c] * 100 / Math.Max(1, us)}%"));
                long hit = g.Sum(x => stolen.GetValueOrDefault((x.Kind, x.Routine)));

                var sb = new StringBuilder();
                sb.AppendLine($"{g.Key.Module}  ({RoutineStat.KindName(g.Key.Kind)}, {g.First().Class})");
                sb.AppendLine($"{count:N0} runs, {us / 1000.0:F1} ms in total, longest {max} us");
                sb.AppendLine();
                foreach (var x in g.OrderByDescending(x => x.Us).Take(12))
                {
                    sb.AppendLine($"{InspectorReport.RoutineName(x)}   {x.Count:N0}x  avg {(x.Count > 0 ? x.Us / x.Count : 0)} us  max {x.MaxUs} us" +
                                  (g.Key.Kind == 0 && x.LastVector != 0 ? $"  vector 0x{x.LastVector:X}" : ""));
                    string cs = string.Join(", ", Enumerable.Range(0, cpus).Where(c => x.CoreUs[c] > 0).OrderByDescending(c => x.CoreUs[c]).Take(4)
                        .Select(c => $"{c}: {x.CoreUs[c] * 100 / Math.Max(1, x.Us)}%"));
                    if (cs.Length > 0) sb.AppendLine($"    cores {cs}");
                    foreach (var w in x.Wakees.OrderByDescending(k => k.Value).Take(4))
                    {
                        int p = res.PidOf(w.Key);
                        var row = known.FirstOrDefault(r => r.Tid == w.Key) ?? lab.GetRow(w.Key, p, res.ProcName(p));
                        sb.AppendLine($"    woke {res.ProcName(p)}: {ThreadLabeler.Format(row)}  x{w.Value}");
                    }
                }
                list.Add(new ListViewItem(new[]
                {
                    g.Key.Module, g.First().Class, RoutineStat.KindName(g.Key.Kind), count.ToString(), (count / secs).ToString("F0", CultureInfo.InvariantCulture),
                    Ms(us), (us / (secs * 1e6 * cpus) * 100).ToString("F3", CultureInfo.InvariantCulture),
                    count > 0 ? (us / count).ToString() : "", max.ToString(), o100.ToString(), o1000.ToString(), wakes.ToString(), cores,
                    tgtPid > 0 ? Ms(hit) : "", g.Count().ToString(),
                }) { Tag = new DetailTag(sb.ToString()) });
            }
            return list;
        });

        FillListWhenReady(items, 6, res, serial, $"{items.Count} driver / interrupt-type rows. Select a row for the routines, cores and the threads it woke.");
    }

    private async Task ShowIntrCoresAsync(EtwResult res)
    {
        int serial = etwViewSerial;
        if (!IntrAvailable(res)) return;
        status.Text = "Building the per-core interrupt report...";
        var items = await Task.Run(() =>
        {
            double secs = Math.Max(1, res.Seconds);
            var list = new List<ListViewItem>();
            for (int c = 0; c < Math.Max(1, res.CpuCount); c++)
            {
                var ci = res.CoreIntrs[c] ?? new CoreIntr();
                long total = ci.IsrUs + ci.DpcUs + ci.TimerUs;
                var byMod = new Dictionary<string, long>();
                foreach (var rs in res.Routines.Values)
                {
                    if (rs.CoreUs[c] <= 0) continue;
                    string key = (rs.Module.Length > 0 ? rs.Module : "(unknown)") + (rs.Kind == 0 ? " ISR" : rs.Kind == 2 ? " timer" : " DPC");
                    byMod[key] = byMod.GetValueOrDefault(key) + rs.CoreUs[c];
                }
                string top = string.Join(", ", byMod.OrderByDescending(k => k.Value).Take(4).Select(k => $"{k.Key} {Ms(k.Value)} ms"));
                list.Add(new ListViewItem(new[]
                {
                    c.ToString(), ci.IsrCount.ToString(), Ms(ci.IsrUs), (ci.DpcCount + ci.TimerCount).ToString(), Ms(ci.DpcUs), Ms(ci.TimerUs), Ms(total),
                    (total / (secs * 1e6) * 100).ToString("F2", CultureInfo.InvariantCulture), ci.MaxIsrUs.ToString(), ci.MaxDpcUs.ToString(),
                    ci.Dpc100.ToString(), ci.Dpc1000.ToString(), top,
                }));
            }
            return list;
        });
        FillListWhenReady(items, 7, res, serial, "Per core: how much time interrupt handlers (ISR) and deferred work (DPC) took, and from which drivers.");
    }
}
