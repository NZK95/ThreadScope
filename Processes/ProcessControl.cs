using System.Diagnostics;
using System.Text;

namespace ThreadScope;

internal sealed class ProcInfo
{
    public int Pid;
    public string Name = "";
    public string Path = "";
    public uint ClassFlag;
    public int ClassIndex = -1;
    public bool BoostDisabled, HasBoost;
    public ulong Affinity, SystemAffinity;
    public int Threads;
    public long WorkingSet;
    public DateTime Started;
    public bool Suspended;
}

internal sealed class ProcessControl
{
    public static readonly string[] ClassNames = { "Idle", "Below Normal", "Normal", "Above Normal", "High", "Realtime" };
    public static readonly int[] ClassBases = { 4, 6, 8, 10, 13, 24 };
    private static readonly uint[] ClassFlags = { 0x40, 0x4000, 0x20, 0x8000, 0x80, 0x100 };

    private sealed class Orig
    {
        public uint Class; public bool BoostDisabled; public bool HasBoost; public ulong Affinity; public long Started;
        public bool TClass, TBoost, TAff;
    }

    private readonly Dictionary<int, Orig> originals = new();
    private readonly HashSet<int> suspended = new();

    public int ChangedCount => originals.Count + suspended.Where(p => !originals.ContainsKey(p)).Count();
    public bool IsChanged(int pid) => originals.ContainsKey(pid) || suspended.Contains(pid);

    private const uint Access = Native.PROCESS_QUERY_LIMITED_INFORMATION | Native.PROCESS_SET_INFORMATION | Native.PROCESS_SUSPEND_RESUME | Native.PROCESS_TERMINATE;

    public static int IndexOfFlag(uint f) => Array.IndexOf(ClassFlags, f);

    public static ProcInfo? Query(int pid)
    {
        var h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var i = new ProcInfo { Pid = pid };
            i.ClassFlag = Native.GetPriorityClass(h);
            i.ClassIndex = IndexOfFlag(i.ClassFlag);
            if (Native.GetProcessPriorityBoost(h, out bool dis)) { i.HasBoost = true; i.BoostDisabled = dis; }
            if (Native.GetProcessAffinityMask(h, out var pm, out var sm)) { i.Affinity = (ulong)pm; i.SystemAffinity = (ulong)sm; }
            var sb = new StringBuilder(1024); uint n = 1024;
            if (Native.QueryFullProcessImageNameW(h, 0, sb, ref n)) i.Path = sb.ToString();
            try
            {
                using var p = Process.GetProcessById(pid);
                i.Name = p.ProcessName + ".exe";
                i.Threads = p.Threads.Count;
                i.WorkingSet = p.WorkingSet64;
                try { i.Started = p.StartTime; } catch { }
            }
            catch { }
            return i;
        }
        finally { Native.CloseHandle(h); }
    }

    public string Apply(int pid, int classIndex, string boost, ulong? aff)
    {
        var h = Native.OpenProcess(Access, false, pid);
        if (h == IntPtr.Zero) return "Cannot open the process with change rights (access denied or it is protected).";
        try
        {
            if (!originals.TryGetValue(pid, out var o))
            {
                o = new Orig { Class = Native.GetPriorityClass(h) };
                if (Native.GetProcessPriorityBoost(h, out bool d)) { o.HasBoost = true; o.BoostDisabled = d; }
                if (Native.GetProcessAffinityMask(h, out var pm, out _)) o.Affinity = (ulong)pm;
                originals[pid] = o;
            }
            var errors = new List<string>();
            if (classIndex >= 0) { if (Native.SetPriorityClass(h, ClassFlags[classIndex])) o.TClass = true; else errors.Add("class"); }
            if (boost == "ON" || boost == "OFF") { if (Native.SetProcessPriorityBoost(h, boost == "OFF")) o.TBoost = true; else errors.Add("boost"); }
            if (aff != null) { if (Native.SetProcessAffinityMask(h, (UIntPtr)aff.Value)) o.TAff = true; else errors.Add("affinity"); }
            if (!o.TClass && !o.TBoost && !o.TAff) originals.Remove(pid);
            return errors.Count == 0 ? "" : "Could not set: " + string.Join(", ", errors) + ".";
        }
        finally { Native.CloseHandle(h); }
    }

    public string Suspend(int pid)
    {
        var h = Native.OpenProcess(Native.PROCESS_SUSPEND_RESUME, false, pid);
        if (h == IntPtr.Zero) return "Cannot open the process.";
        try { if (Native.NtSuspendProcess(h) != 0) return "NtSuspendProcess failed."; suspended.Add(pid); return ""; }
        finally { Native.CloseHandle(h); }
    }

    public string Resume(int pid)
    {
        var h = Native.OpenProcess(Native.PROCESS_SUSPEND_RESUME, false, pid);
        if (h == IntPtr.Zero) return "Cannot open the process.";
        try { if (Native.NtResumeProcess(h) != 0) return "NtResumeProcess failed."; suspended.Remove(pid); return ""; }
        finally { Native.CloseHandle(h); }
    }

    public string Terminate(int pid)
    {
        var h = Native.OpenProcess(Native.PROCESS_TERMINATE, false, pid);
        if (h == IntPtr.Zero) return "Cannot open the process.";
        try { if (!Native.TerminateProcess(h, 1)) return "TerminateProcess failed."; originals.Remove(pid); suspended.Remove(pid); return ""; }
        finally { Native.CloseHandle(h); }
    }

    public bool RestoreOne(int pid)
    {
        bool good = true;
        if (suspended.Contains(pid)) good &= Resume(pid).Length == 0;
        if (originals.TryGetValue(pid, out var o))
        {
            var h = Native.OpenProcess(Access, false, pid);
            if (h == IntPtr.Zero) { originals.Remove(pid); return false; }
            try
            {
                if (o.TClass) good &= Native.SetPriorityClass(h, o.Class);
                if (o.TBoost && o.HasBoost) good &= Native.SetProcessPriorityBoost(h, o.BoostDisabled);
                if (o.TAff && o.Affinity != 0) good &= Native.SetProcessAffinityMask(h, (UIntPtr)o.Affinity);
            }
            finally { Native.CloseHandle(h); }
            originals.Remove(pid);
        }
        return good;
    }

    public int RestoreAll(out int failed)
    {
        int ok = 0; failed = 0;
        foreach (var pid in originals.Keys.Concat(suspended).Distinct().ToList())
            if (RestoreOne(pid)) ok++; else failed++;
        return ok;
    }
}
