namespace ThreadScope;

internal sealed class ThreadControl
{
    private sealed class Orig
    {
        public int Priority;
        public int Base;
        public ulong Affinity;
        public string Boost = "";
        public int Ideal = -1;
        public long Created;
        public string Label = "";
        public bool TouchedPrio, TouchedAff, TouchedBoost, TouchedIdeal, TouchedAbs;
    }

    private readonly Dictionary<uint, Orig> originals = new();

    private readonly Dictionary<uint, (int Count, long Created)> suspended = new();

    public int ChangedCount => originals.Count + suspended.Keys.Count(t => !originals.ContainsKey(t));
    public bool IsChanged(uint tid) => originals.ContainsKey(tid) || suspended.ContainsKey(tid);
    public bool IsSuspended(uint tid) => suspended.ContainsKey(tid);

    private static bool privileges;
    private static void EnsurePrivileges()
    {
        if (privileges) return;
        privileges = true;
        Native.EnablePrivilege("SeIncreaseBasePriorityPrivilege");
        Native.EnablePrivilege("SeDebugPrivilege");
    }

    private static readonly HashSet<int> AllowedPriorities = new() { 15, 2, 1, 0, -1, -2, -15 };

    public static bool TryParsePriority(string text, out int? value, out string error)
    {
        value = null; error = "";
        text = (text ?? "").Trim();
        if (text.Length == 0 || text.Equals("DEF", StringComparison.OrdinalIgnoreCase)) return true;
        if (!int.TryParse(text, out int p)) { error = "Priority must be a number or DEF."; return false; }
        if (p == -200 || p == -300) { error = "-200/-300 (suspend/terminate) exist only in ThreadTuner configs."; return false; }
        if (!AllowedPriorities.Contains(p)) { error = "Priority must be one of 15, 2, 1, 0, -1, -2, -15."; return false; }
        value = p;
        return true;
    }

    public static bool TryParseAffinity(string text, out ulong? mask, out string error)
    {
        mask = null; error = "";
        text = (text ?? "").Trim();
        if (text.Length == 0 || text.Equals("DEF", StringComparison.OrdinalIgnoreCase)) return true;
        int cpus = Math.Min(Native.CpuCount, 63);
        ulong all = (1UL << cpus) - 1;
        if (text.Equals("ALL", StringComparison.OrdinalIgnoreCase)) { mask = all; return true; }

        ulong m = 0;
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (!ulong.TryParse(text.Substring(2), System.Globalization.NumberStyles.HexNumber, null, out m)) { error = "Bad hex mask."; return false; }
        }
        else
        {
            foreach (var part in text.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var ends = part.Split('-');
                if (ends.Length == 1 && int.TryParse(ends[0], out int c) && c >= 0 && c < 64) m |= 1UL << c;
                else if (ends.Length == 2 && int.TryParse(ends[0], out int a) && int.TryParse(ends[1], out int b) && a >= 0 && b >= a && b < 64)
                    for (int i = a; i <= b; i++) m |= 1UL << i;
                else { error = $"Cannot read affinity part \"{part}\" (use 0-3, 2,4,6 or 0x81)."; return false; }
            }
        }
        m &= all;
        if (m == 0) { error = "Affinity selects no existing core."; return false; }
        mask = m;
        return true;
    }

    public string Apply(ThreadRow row, RuleOptions o)
    {
        if (!TryParsePriority(o.Priority, out var prio, out var err)) return err;
        if (!TryParseAffinity(o.Affinity, out var aff, out err)) return err;
        int? ideal = null;
        if (!string.IsNullOrWhiteSpace(o.Ideal) && !o.Ideal.Trim().Equals("DEF", StringComparison.OrdinalIgnoreCase))
        {
            if (!int.TryParse(o.Ideal.Trim(), out int i) || i < 0 || i >= Native.CpuCount) return "Ideal must be a core number.";
            ideal = i;
        }
        int? abs = null;
        if (!string.IsNullOrWhiteSpace(o.Absolute) && !o.Absolute.Trim().Equals("DEF", StringComparison.OrdinalIgnoreCase))
        {
            if (!int.TryParse(o.Absolute.Trim(), out int a) || a < 1 || a > 31) return "Absolute priority must be 1..31.";
            abs = a;
        }
        bool? disableBoost = o.Boost.Equals("OFF", StringComparison.OrdinalIgnoreCase) ? true
            : o.Boost.Equals("ON", StringComparison.OrdinalIgnoreCase) ? false : null;

        if (prio == null && aff == null && ideal == null && disableBoost == null && abs == null)
            return "Nothing to apply: every field is DEF.";

        var h = Native.OpenThread(Native.THREAD_QUERY_INFORMATION | Native.THREAD_QUERY_LIMITED_INFORMATION |
                                  Native.THREAD_SET_INFORMATION | Native.THREAD_SET_LIMITED_INFORMATION, false, row.Tid);
        if (h == IntPtr.Zero) return $"tid {row.Tid}: cannot open the thread (access denied or it is gone).";
        try
        {
            Native.GetThreadTimes(h, out long created, out _, out _, out _);
            if (originals.TryGetValue(row.Tid, out var known) && known.Created != 0 && created != 0 && known.Created != created)
                originals.Remove(row.Tid);

            if (!originals.TryGetValue(row.Tid, out var o0))
            {
                o0 = new Orig
                {
                    Priority = Native.GetThreadPriority(h),
                    Base = row.BasePriority,
                    Affinity = ThreadUtil.ReadAffinity(h),
                    Boost = ThreadUtil.ReadBoost(h),
                    Created = created,
                    Label = $"{row.ProcName} {row.Tid} {row.Name}",
                };
                if (Native.GetThreadIdealProcessorEx(h, out var pn)) o0.Ideal = pn.Number;
                originals[row.Tid] = o0;
            }

            var errors = new List<string>();
            if (prio != null)
            {
                if (Native.SetThreadPriority(h, prio.Value)) o0.TouchedPrio = true; else errors.Add("priority");
            }
            if (abs != null)
            {
                EnsurePrivileges();
                int v = abs.Value;
                int nst = Native.NtSetInformationThread(h, 2, ref v, 4);
                if (nst == 0) { o0.TouchedAbs = true; o0.TouchedPrio = true; }
                else
                {
                    Log.Write($"Absolute priority {v} on tid {row.Tid}: NTSTATUS 0x{nst:X8}");
                    errors.Add($"absolute priority (NTSTATUS 0x{nst:X8}" + (nst == unchecked((int)0xC0000061) ? ": privilege not held" : "") + ")");
                }
            }
            if (disableBoost != null)
            {
                if (Native.SetThreadPriorityBoost(h, disableBoost.Value)) o0.TouchedBoost = true; else errors.Add("boost");
            }
            if (aff != null)
            {
                if (Native.SetThreadAffinityMask(h, (UIntPtr)aff.Value) != UIntPtr.Zero) o0.TouchedAff = true; else errors.Add("affinity");
            }
            if (ideal != null)
            {
                var pn = new Native.PROCESSOR_NUMBER { Group = 0, Number = (byte)ideal.Value };
                if (Native.SetThreadIdealProcessorEx(h, ref pn, out _)) o0.TouchedIdeal = true;
                else
                {
                    int werr = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                    if (Native.SetThreadIdealProcessor(h, (uint)ideal.Value) != uint.MaxValue) o0.TouchedIdeal = true;
                    else errors.Add($"ideal (Win32 error {werr})");
                }
            }

            if (!o0.TouchedPrio && !o0.TouchedAff && !o0.TouchedBoost && !o0.TouchedIdeal) originals.Remove(row.Tid);
            return errors.Count == 0 ? "" : $"tid {row.Tid}: could not set {string.Join(", ", errors)}.";
        }
        finally { Native.CloseHandle(h); }
    }

    private static IntPtr OpenAll(uint tid) => Native.OpenThread(Native.THREAD_QUERY_INFORMATION | Native.THREAD_QUERY_LIMITED_INFORMATION |
                                      Native.THREAD_SET_INFORMATION | Native.THREAD_SET_LIMITED_INFORMATION |
                                      Native.THREAD_SUSPEND_RESUME | Native.THREAD_TERMINATE, false, tid);

    public string Suspend(ThreadRow row)
    {
        var h = OpenAll(row.Tid);
        if (h == IntPtr.Zero) return $"tid {row.Tid}: cannot open the thread.";
        try
        {
            Native.GetThreadTimes(h, out long created, out _, out _, out _);
            if (Native.SuspendThread(h) == uint.MaxValue) return $"tid {row.Tid}: SuspendThread failed.";
            suspended.TryGetValue(row.Tid, out var cur);
            suspended[row.Tid] = (cur.Count + 1, created);
            return "";
        }
        finally { Native.CloseHandle(h); }
    }

    public string Resume(ThreadRow row)
    {
        var h = OpenAll(row.Tid);
        if (h == IntPtr.Zero) return $"tid {row.Tid}: cannot open the thread.";
        try
        {
            uint prev = Native.ResumeThread(h);
            if (prev == uint.MaxValue) return $"tid {row.Tid}: ResumeThread failed.";
            if (suspended.TryGetValue(row.Tid, out var cur))
            {
                if (cur.Count <= 1) suspended.Remove(row.Tid); else suspended[row.Tid] = (cur.Count - 1, cur.Created);
            }
            return prev <= 1 ? "" : $"tid {row.Tid}: still suspended ({prev - 1} more suspend count(s), not from this window).";
        }
        finally { Native.CloseHandle(h); }
    }

    public string Terminate(ThreadRow row)
    {
        var h = OpenAll(row.Tid);
        if (h == IntPtr.Zero) return $"tid {row.Tid}: cannot open the thread.";
        try
        {
            if (!Native.TerminateThread(h, 0)) return $"tid {row.Tid}: TerminateThread failed.";
            originals.Remove(row.Tid);
            suspended.Remove(row.Tid);
            return "";
        }
        finally { Native.CloseHandle(h); }
    }

    public bool RestoreOne(uint tid)
    {
        bool good = true;
        var h = suspended.ContainsKey(tid) ? OpenAll(tid)
            : Native.OpenThread(Native.THREAD_QUERY_INFORMATION | Native.THREAD_QUERY_LIMITED_INFORMATION |
                                Native.THREAD_SET_INFORMATION | Native.THREAD_SET_LIMITED_INFORMATION, false, tid);
        if (h == IntPtr.Zero) { originals.Remove(tid); suspended.Remove(tid); return false; }
        try
        {
            Native.GetThreadTimes(h, out long created, out _, out _, out _);
            if (suspended.TryGetValue(tid, out var sp))
            {
                if (sp.Created == 0 || created == sp.Created)
                    for (int i = 0; i < sp.Count; i++) if (Native.ResumeThread(h) == uint.MaxValue) { good = false; break; }
                suspended.Remove(tid);
            }
            if (originals.TryGetValue(tid, out var o))
            {
                if (o.Created != 0 && created != o.Created) { originals.Remove(tid); return good; }
                if (o.TouchedPrio)
                {
                    if (o.TouchedAbs) Native.SetThreadPriority(h, o.Priority == 0 ? 1 : 0);
                    good &= Native.SetThreadPriority(h, o.Priority);
                    if (o.TouchedAbs && o.Base is >= 1 and <= 31)
                    {
                        EnsurePrivileges();
                        int back = o.Base;
                        int nst = Native.NtSetInformationThread(h, 2, ref back, 4);
                        if (nst != 0) { good = false; Log.Write($"Restore priority {back} on tid {tid}: NTSTATUS 0x{nst:X8}"); }
                    }
                }
                if (o.TouchedBoost && o.Boost.Length > 0) good &= Native.SetThreadPriorityBoost(h, o.Boost == "OFF");
                if (o.TouchedAff && o.Affinity != 0) good &= Native.SetThreadAffinityMask(h, (UIntPtr)o.Affinity) != UIntPtr.Zero;
                if (o.TouchedIdeal && o.Ideal >= 0)
                {
                    var pn = new Native.PROCESSOR_NUMBER { Group = 0, Number = (byte)o.Ideal };
                    good &= Native.SetThreadIdealProcessorEx(h, ref pn, out _);
                }
                originals.Remove(tid);
            }
        }
        finally { Native.CloseHandle(h); }
        return good;
    }

    public int RestoreAll(out int failed)
    {
        int ok = 0;
        failed = 0;
        foreach (var tid in originals.Keys.Concat(suspended.Keys).Distinct().ToList())
            if (RestoreOne(tid)) ok++; else failed++;
        originals.Clear();
        suspended.Clear();
        return ok;
    }
}
