using System.Runtime.InteropServices;
using System.Text;

namespace ThreadScope;

internal sealed class ThreadLabeler : IDisposable
{
    private readonly Dictionary<uint, ThreadRow> cache = new();
    private readonly Dictionary<int, IntPtr> procs = new();
    private readonly Dictionary<long, (string Name, string Path)> modCache = new();

    public ThreadRow GetRow(uint tid, int pid, string procName)
    {
        if (cache.TryGetValue(tid, out var c)) return c;
        var row = new ThreadRow { Tid = tid, Pid = pid, ProcName = procName };
        var h = tid == 0 ? IntPtr.Zero : ThreadUtil.OpenThr(tid);
        if (h != IntPtr.Zero)
        {
            try
            {
                IntPtr hp = IntPtr.Zero;
                if (pid > 0)
                {
                    if (!procs.TryGetValue(pid, out hp)) procs[pid] = hp = ThreadUtil.OpenProc(pid);
                }
                row.Name = ThreadUtil.GetName(h) ?? "";
                row.SetStart(ThreadUtil.GetStartInfo(h, hp, modCache));
            }
            finally { Native.CloseHandle(h); }
        }
        cache[tid] = row;
        return row;
    }

    public static string Format(ThreadRow r)
    {
        if (r.Tid == 0) return "interrupt/DPC (tid 0)";
        string t = r.Tid.ToString();
        if (r.Name.Length > 0) t += $" [{r.Name}]";
        if (r.Start.Length > 0) t += " " + r.Start;
        else if (r.Name.Length == 0) t += " (no name, start address unreadable)";
        return t;
    }

    public static string FormatNoTid(ThreadRow r)
    {
        if (r.Tid == 0) return "interrupt/DPC";
        string t = "";
        if (r.Name.Length > 0) t = $"[{r.Name}]";
        if (r.Start.Length > 0) t += (t.Length > 0 ? " " : "") + r.Start;
        return t.Length > 0 ? t : "<Empty>";
    }

    public void Dispose()
    {
        foreach (var h in procs.Values) if (h != IntPtr.Zero) Native.CloseHandle(h);
        procs.Clear();
    }
}
