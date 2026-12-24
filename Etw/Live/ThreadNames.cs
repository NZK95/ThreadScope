using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ThreadScope;

internal sealed class ThreadNames
{
    private readonly Dictionary<uint, int> tidPid = new();
    private readonly Dictionary<uint, string> names = new();
    private readonly Dictionary<int, string> procs = new();
    private DateTime lastSnap = DateTime.MinValue;

    public void Refresh(IEnumerable<uint> unknown)
    {
        if (!unknown.Any(t => !tidPid.ContainsKey(t))) return;
        if ((DateTime.UtcNow - lastSnap).TotalSeconds < 2) return;
        lastSnap = DateTime.UtcNow;
        foreach (var (pid, tids) in ThreadUtil.Snapshot())
            foreach (var t in tids) tidPid[t] = pid;
    }

    public int Pid(uint tid) => tidPid.TryGetValue(tid, out var p) ? p : -1;

    public string Process(uint tid)
    {
        int pid = Pid(tid);
        if (pid < 0) return "(gone)";
        if (pid == 0) return "Idle";
        if (!procs.TryGetValue(pid, out var n)) procs[pid] = n = ThreadUtil.ProcessName(pid);
        return n;
    }

    public string Name(uint tid)
    {
        if (names.TryGetValue(tid, out var n)) return n;
        string result = "";
        var h = Native.OpenThread(Native.THREAD_QUERY_LIMITED_INFORMATION, false, tid);
        if (h != IntPtr.Zero)
        {
            try { result = ThreadUtil.GetName(h) ?? ""; } finally { Native.CloseHandle(h); }
        }
        if (result.Length > 0 || Pid(tid) < 0) names[tid] = result;
        return result;
    }

    public string Label(uint tid)
    {
        string nm = Name(tid);
        return nm.Length > 0 ? $"{Process(tid)} {tid} {nm}" : $"{Process(tid)} {tid}";
    }
}
