using System.Runtime.InteropServices;
using System.Text;

namespace ThreadScope;

internal sealed class ThreadReader : IDisposable
{
    private sealed class Slot
    {
        public IntPtr H;
        public ulong Last;
        public bool HasLast;
        public long Created;
        public StartInfo? Start;
        public bool StartDone;
        public uint LastCtx;
        public bool HasCtx;
        public long LastKernel, LastUser;
    }

    private readonly int pid;
    private readonly string procName;
    private readonly Dictionary<uint, Slot> slots = new();
    private readonly Dictionary<long, (string Name, string Path)> modCache = new();
    private IntPtr hProc;
    private ModuleMap? procMap;
    private DateTime procMapTime;

    public ThreadReader(int pid, string procName)
    {
        this.pid = pid;
        this.procName = procName;
        hProc = ThreadUtil.OpenProc(pid);
    }

    public bool ProcessOpen => hProc != IntPtr.Zero;

    public List<ThreadRow> Sample(double dtSeconds)
    {
        var rows = new List<ThreadRow>();
        var snap = ThreadUtil.Snapshot(pid);
        var alive = new HashSet<uint>();
        var sys = SysInfo.ThreadsOf(pid);
        if (snap.TryGetValue(pid, out var tids))
        {
            foreach (var tid in tids)
            {
                alive.Add(tid);
                var row = ReadOne(tid, dtSeconds);
                if (row == null) continue;
                if (sys != null && sys.TryGetValue(tid, out var st)) ApplySys(row, st, dtSeconds);
                rows.Add(row);
            }
        }
        foreach (var dead in slots.Keys.Where(k => !alive.Contains(k)).ToList())
        {
            Native.CloseHandle(slots[dead].H);
            slots.Remove(dead);
        }
        Roles.Assign(rows);
        return rows;
    }

    private void ApplySys(ThreadRow row, SysThread st, double dt)
    {
        var s = slots[row.Tid];
        row.HasSys = true;
        row.State = SysInfo.StateName(st.State);
        row.WaitReason = st.State == 5 ? WaitInfo.Name((int)st.WaitReason) : "";
        row.CtxTotal = st.Ctx;
        row.DynPriority = st.Priority;
        row.BasePriority = st.BasePriority;
        row.Win32Start = st.Win32Start;
        row.ProcClassBase = SysInfo.LastProcessBase;
        row.ProcClass = SysInfo.ClassName(SysInfo.LastProcessBase) + " (" + SysInfo.LastProcessBase + ")";
        if (s.HasCtx && dt > 0 && st.Ctx >= s.LastCtx) row.CtxPerSec = (st.Ctx - s.LastCtx) / dt;
        if (s.HasCtx)
        {
            long dk = st.KernelTime - s.LastKernel, du = st.UserTime - s.LastUser;
            if (dk >= 0 && du >= 0 && dk + du > 0) row.KernelPct = dk * 100.0 / (dk + du);
        }
        s.LastCtx = st.Ctx; s.HasCtx = true; s.LastKernel = st.KernelTime; s.LastUser = st.UserTime;

        if (row.Start.Length == 0 && st.Win32Start != 0) FillStartFromSys(row, st.Win32Start);
    }

    private void FillStartFromSys(ThreadRow row, ulong addr)
    {
        if (procMap == null || (procMap.Count == 0 && (DateTime.UtcNow - procMapTime).TotalSeconds > 20))
        {
            procMap = ModuleMap.ForProcess(pid);
            procMapTime = DateTime.UtcNow;
        }
        var m = procMap.Find(addr);
        row.StartAddress = addr;
        if (m != null)
        {
            row.Start = $"{m.Name}+0x{addr - m.Base:X}";
            row.Module = m.Name;
            row.ModuleBase = m.Base;
            row.ModulePath = m.Path;
        }
        else row.Start = $"0x{addr:X}";
    }

    private ThreadRow? ReadOne(uint tid, double dt)
    {
        if (!slots.TryGetValue(tid, out var s))
        {
            var h = ThreadUtil.OpenThr(tid);
            if (h == IntPtr.Zero) return null;
            s = new Slot { H = h };
            if (Native.GetThreadTimes(h, out long cr, out _, out _, out _)) s.Created = cr;
            slots[tid] = s;
        }

        var row = new ThreadRow { Tid = tid, Pid = pid, ProcName = procName, Created = s.Created };
        if (Native.QueryThreadCycleTime(s.H, out ulong cycles))
        {
            row.Cycles = cycles;
            if (s.HasLast && dt > 0 && cycles >= s.Last) row.CyclesPerSec = (cycles - s.Last) / dt;
            s.Last = cycles; s.HasLast = true;
        }

        if (!s.StartDone)
        {
            s.Start = ThreadUtil.GetStartInfo(s.H, hProc, modCache);
            s.StartDone = true;
        }
        row.SetStart(s.Start);
        row.Name = ThreadUtil.GetName(s.H) ?? "";
        row.Priority = Native.GetThreadPriority(s.H);
        if (Native.GetThreadIdealProcessorEx(s.H, out var pn)) row.Ideal = pn.Number;
        row.Affinity = ThreadUtil.ReadAffinity(s.H);
        row.Boost = ThreadUtil.ReadBoost(s.H);
        row.MemPriority = ThreadUtil.ReadUInt(s.H, 24);
        row.IoPriority = ThreadUtil.ReadUInt(s.H, 22);
        return row;
    }

    public void Dispose()
    {
        foreach (var s in slots.Values) Native.CloseHandle(s.H);
        slots.Clear();
        if (hProc != IntPtr.Zero) { Native.CloseHandle(hProc); hProc = IntPtr.Zero; }
    }
}
