using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ThreadScope;

internal sealed unsafe class CoreLive : IDisposable
{
    private readonly object gate = new();
    private LiveCore[] win;
    private long windowStart;
    private long lastTs;
    private long minDelta = long.MaxValue; private int deltaCount;
    private readonly Dictionary<uint, long> pendingReady = new();
    private readonly int n = Math.Min(Native.CpuCount, 64);
    private ulong trace = ulong.MaxValue;
    private Thread? worker;
    private Native.EventRecordCallback? cb;
    private IntPtr logfile, namePtr;
    private volatile bool running;
    public string Error { get; private set; } = "";
    public bool Running => running;

    public CoreLive()
    {
        win = NewWindow();
        windowStart = Stopwatch.GetTimestamp();
    }

    private LiveCore[] NewWindow()
    {
        var w = new LiveCore[n];
        for (int i = 0; i < n; i++) w[i] = new LiveCore();
        return w;
    }

    public string Start()
    {
        Native.EnablePrivilege("SeSystemProfilePrivilege");
        Native.EnablePrivilege("SeDebugPrivilege");
        IntPtr props = EtwSession.BuildProps(true, true);
        uint rc = Native.StartTraceW(out ulong session, EtwSession.LoggerName, props);
        Marshal.FreeHGlobal(props);
        if (rc == 183) return Error = "The kernel trace is in use (an ETW recording or another tool such as System Informer is running).";
        if (rc != 0) return Error = rc == 5 ? "Access denied: run ThreadScope as administrator." : $"StartTrace failed, error {rc}.";

        logfile = Marshal.AllocHGlobal(448);
        namePtr = Marshal.StringToHGlobalUni(EtwSession.LoggerName);
        cb = OnEvent;
        byte* lf = (byte*)logfile;
        for (int i = 0; i < 448; i++) lf[i] = 0;
        *(IntPtr*)(lf + 8) = namePtr;
        *(uint*)(lf + 28) = 0x100 | 0x10000000;
        *(IntPtr*)(lf + 424) = Marshal.GetFunctionPointerForDelegate(cb);
        trace = Native.OpenTraceW(logfile);
        if (trace == ulong.MaxValue)
        {
            Error = $"OpenTrace failed, error {Marshal.GetLastWin32Error()}.";
            StopSession();
            return Error;
        }
        ulong tr = trace;
        running = true;
        worker = new Thread(() =>
        {
            Native.ProcessTrace(new[] { tr }, 1, IntPtr.Zero, IntPtr.Zero);
            running = false;
        }) { IsBackground = true, Name = "Cores live ETW" };
        worker.Start();
        return "";
    }

    private static void StopSession()
    {
        IntPtr sp = EtwSession.BuildProps(false);
        Native.ControlTraceW(0, EtwSession.LoggerName, sp, 1);
        Marshal.FreeHGlobal(sp);
    }

    public void Dispose()
    {
        if (trace != ulong.MaxValue || running)
        {
            StopSession();
            worker?.Join(5000);
            if (trace != ulong.MaxValue) Native.CloseTrace(trace);
            trace = ulong.MaxValue;
        }
        running = false;
        if (logfile != IntPtr.Zero) { Marshal.FreeHGlobal(logfile); logfile = IntPtr.Zero; }
        if (namePtr != IntPtr.Zero) { Marshal.FreeHGlobal(namePtr); namePtr = IntPtr.Zero; }
    }

    public LiveSnapshot Take()
    {
        lock (gate)
        {
            long wall = Stopwatch.GetTimestamp();
            long now = lastTs;
            var snap = new LiveSnapshot { Seconds = Math.Max(0.05, (wall - windowStart) / (double)Stopwatch.Frequency), Cores = win };
            var next = NewWindow();
            for (int i = 0; i < n; i++)
            {
                var c = win[i];
                if (c.Cur != 0 && c.CurStart != 0 && now > c.CurStart)
                {
                    long us = (long)((now - c.CurStart) / EtwSession.Tpu);
                    if (us > 0) Thread(c, c.Cur).RunUs += us;
                }
                next[i].Cur = c.Cur; next[i].CurPrio = c.CurPrio; next[i].CurStart = c.Cur != 0 ? now : 0;
            }
            win = next;
            windowStart = wall;
            return snap;
        }
    }

    private static LiveThread Thread(LiveCore c, uint tid)
    {
        if (!c.Threads.TryGetValue(tid, out var t)) c.Threads[tid] = t = new LiveThread();
        return t;
    }

    private void OnEvent(IntPtr p)
    {
        try
        {
            byte* r = (byte*)p;
            Guid g = *(Guid*)(r + 24);
            bool isThread = g == EtwSession.ThreadGuid;
            bool isPerf = g == EtwSession.PerfGuid;
            if (!isThread && !isPerf) return;
            byte op = r[45];
            long ts = *(long*)(r + 16);
            int cpu = r[80];
            int len = *(ushort*)(r + 86);
            byte* d = *(byte**)(r + 96);
            if (d == null || cpu >= n) return;

            lock (gate)
            {
                if (ts > lastTs) lastTs = ts;
                var c = win[cpu];
                if (isPerf)
                {
                    if (op >= 66 && op <= 69 && len >= 16)
                    {
                        long init = *(long*)d;
                        ulong routine = *(ulong*)(d + 8);
                        long delta = ts - init;
                        if (delta < minDelta) minDelta = delta;
                        deltaCount++;
                        long fix = (delta > 5_000_000L * 10 || delta < 0) ? minDelta : 0;
                        long us = deltaCount < 20 && fix != 0 ? 0 : (long)((delta - fix) / EtwSession.Tpu);
                        if (us < 0 || us > 5_000_000) us = 0;
                        byte kind = op == 67 ? (byte)0 : op == 69 ? (byte)2 : (byte)1;
                        var key = (kind, routine);
                        if (!c.Intr.TryGetValue(key, out var li)) { if (c.Intr.Count > 200) return; c.Intr[key] = li = new LiveIntr(); }
                        li.Count++; li.Us += us; if (us > li.MaxUs) li.MaxUs = us;
                    }
                    return;
                }

                if (op == 50 && len >= 4)
                {
                    if (pendingReady.Count > 8192) pendingReady.Clear();
                    pendingReady[*(uint*)d] = ts;
                    return;
                }
                if (op != 36 || len < 8) return;

                uint newTid = *(uint*)d, oldTid = *(uint*)(d + 4);
                sbyte oldState = len >= 16 ? *(sbyte*)(d + 14) : (sbyte)0;
                sbyte newPrio = len >= 16 ? *(sbyte*)(d + 8) : (sbyte)0;
                sbyte oldPrio = len >= 16 ? *(sbyte*)(d + 9) : (sbyte)0;
                c.Switches++;

                if (oldTid != 0)
                {
                    var ot = Thread(c, oldTid);
                    if (c.Cur == oldTid && c.CurStart != 0 && ts >= c.CurStart) ot.RunUs += (long)((ts - c.CurStart) / EtwSession.Tpu);
                    ot.Prio = oldPrio;
                    if (newTid != 0 && (oldState == 1 || oldState == 7))
                    {
                        ot.Lost++;
                        Thread(c, newTid).Won++;
                        ulong pk = ((ulong)newTid << 32) | oldTid;
                        if (!c.Pairs.TryGetValue(pk, out var pr)) c.Pairs[pk] = pr = new LivePair();
                        pr.Count++;
                        if (newPrio > oldPrio) pr.Higher++; else if (newPrio == oldPrio) pr.Equal++; else pr.Lower++;
                    }
                }
                c.Cur = newTid; c.CurStart = ts; c.CurPrio = newPrio;
                if (newTid != 0)
                {
                    var nt = Thread(c, newTid);
                    nt.SwitchIns++; nt.Prio = newPrio;
                    if (pendingReady.Remove(newTid, out long rt) && ts >= rt)
                    {
                        long lat = (long)((ts - rt) / EtwSession.Tpu);
                        c.WaitSumUs += lat; c.WaitCount++;
                        if (lat > c.WaitMaxUs) c.WaitMaxUs = lat;
                        if (lat > nt.MaxWaitUs) nt.MaxWaitUs = lat;
                    }
                }
            }
        }
        catch { }
    }
}
