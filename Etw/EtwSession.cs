using System.Runtime.InteropServices;

namespace ThreadScope;

internal sealed unsafe partial class EtwSession
{
    public const string LoggerName = "NT Kernel Logger";
    private static readonly Guid KernelGuid = new("9e814aad-3204-11d2-9a82-006008a86939");
    internal static readonly Guid ThreadGuid = new("3d6fa8d1-fe05-11d0-9dda-00c04fd7ba7c");
    private static readonly Guid StackGuid = new("def2fe46-7bd6-4b80-bd94-f57fe20d0ce3");

    private const int PropsSize = 1024;
    private const uint FlagProcess = 0x1, FlagThread = 0x2, FlagCSwitch = 0x10, FlagDispatcher = 0x800;

    private readonly EtwResult res = new();
    private readonly uint[] curTid = new uint[256];
    private readonly long[] curStart = new long[256];
    private readonly Dictionary<uint, long> pendingReady = new();
    private readonly Dictionary<uint, uint> pendingStack = new();
    private int maxCpu;
    private long minDelta = long.MaxValue;
    private bool captureStacks;
    private bool captureIntr;
    private int targetPid;
    private int bucketCount = 400;

    private struct RingEntry { public long Ts; public uint Waker; public uint Wakee; public bool Done; public long Seq; }
    private readonly RingEntry[][] ring = new RingEntry[256][];
    private readonly int[] ringPos = new int[256];
    private const int RingSize = 8;
    internal static readonly Guid PerfGuid = new("ce1dbfb4-137e-4da6-87b0-3f59aa102cbc");
    private const uint FlagDpc = 0x20, FlagInterrupt = 0x40;

    private EtwThreadStat Stat(uint tid)
    {
        if (!res.Stats.TryGetValue(tid, out var s)) res.Stats[tid] = s = new EtwThreadStat();
        return s;
    }

    internal static readonly double Tpu = TicksPerUsValue();

    private static double TicksPerUsValue()
    {
        try { if (Native.QueryPerformanceFrequency(out long f) && f > 0) return f / 1e6; } catch { }
        return 10;
    }

    private EtwThreadDeep Dp(uint tid)
    {
        if (!res.Deep.TryGetValue(tid, out var d))
        {
            res.Deep[tid] = d = new EtwThreadDeep();
            d.AllocBuckets(bucketCount);
        }
        return d;
    }

    private int BucketOf(long ts)
    {
        if (res.T0 == 0 || ts < res.T0) return 0;
        long b = (long)((ts - res.T0) / (Tpu * 1000 * EtwResult.BucketMs));
        return b >= bucketCount ? bucketCount - 1 : (int)b;
    }

    private void AddRunBuckets(EtwThreadDeep d, long start, long end)
    {
        if (end <= start || res.T0 == 0) return;
        double bucketTicks = Tpu * 1000 * EtwResult.BucketMs;
        int b0 = BucketOf(start), b1 = BucketOf(end);
        if (b0 == b1) { d.BucketRunUs[b0] += (uint)Math.Min(uint.MaxValue, (end - start) / Tpu); return; }
        for (int b = b0; b <= b1; b++)
        {
            long lo = Math.Max(start, res.T0 + (long)(b * bucketTicks));
            long hi = Math.Min(end, res.T0 + (long)((b + 1) * bucketTicks));
            if (b == bucketCount - 1) hi = end;
            if (hi > lo) d.BucketRunUs[b] += (uint)((hi - lo) / Tpu);
        }
    }

    private void OnEvent(IntPtr p)
    {
        try
        {
            byte* r = (byte*)p;
            res.Events++;
            Guid g = *(Guid*)(r + 24);
            if (OnExtraEvent(r, g)) return;
            bool isThread = g == ThreadGuid;
            bool isPerf = captureIntr && g == PerfGuid;
            if (!isThread && !isPerf && !(captureStacks && g == StackGuid)) return;

            byte op = r[45];
            long ts = *(long*)(r + 16);
            int cpu = r[80];
            int len = *(ushort*)(r + 86);
            byte* d = *(byte**)(r + 96);
            if (d == null) return;
            if (res.T0 == 0) res.T0 = ts;

            if (isPerf)
            {
                if (op >= 66 && op <= 69 && len >= 16 && cpu < 256) OnInterrupt(op, ts, cpu, d, len);
                return;
            }
            if (!isThread)
            {
                if (op == 32 && len >= 24) OnStack(d, len);
                return;
            }

            switch (op)
            {
                case 36 when len >= 8 && cpu < 256:
                {
                    uint newTid = *(uint*)d;
                    uint oldTid = *(uint*)(d + 4);
                    res.CSwitches++;
                    sbyte oldState = len >= 16 ? *(sbyte*)(d + 14) : (sbyte)0;
                    sbyte newPrio = len >= 16 ? *(sbyte*)(d + 8) : (sbyte)-1;
                    sbyte oldPrio = len >= 16 ? *(sbyte*)(d + 9) : (sbyte)-1;
                    bool preempted = oldTid != 0 && newTid != 0 && (oldState == 1 || oldState == 7);
                    if (preempted)
                    {
                        ulong pk = ((ulong)oldTid << 32) | newTid;
                        res.Preempts.TryGetValue(pk, out int pc);
                        res.Preempts[pk] = pc + 1;
                        Stat(oldTid).Preempted++;
                    }
                    if (cpu >= maxCpu) maxCpu = cpu + 1;
                    long st = curStart[cpu];
                    bool valid = st != 0 && ts >= st;
                    if (valid) Stat(oldTid).RunUs[cpu] += (long)((ts - st) / Tpu);

                    ExtraSwitch(cpu, ts, oldTid, oldPrio, st, preempted);

                    if (oldTid != 0)
                    {
                        var od = Dp(oldTid);
                        od.Prio = oldPrio;
                        if (valid && curTid[cpu] == oldTid)
                        {
                            od.Slice.Add((long)((ts - st) / Tpu));
                            AddRunBuckets(od, st, ts);
                        }
                        if (oldState == 5 && len >= 16)
                        {
                            od.OutWaiting++;
                            int key = *(byte*)(d + 12) | (*(byte*)(d + 13) << 8);
                            od.WaitCount.TryGetValue(key, out int wc); od.WaitCount[key] = wc + 1;
                            od.OutKey = key;
                            od.OutTs = ts;
                        }
                        else if (oldState == 1 || oldState == 7)
                        {
                            od.OutPreempted++;
                            od.OutKey = -1; od.OutTs = 0;
                            if (newTid != 0)
                            {
                                od.PreemptedAt = ts;
                                od.PreemptedByTid = newTid;
                                od.PreemptedFromCpu = cpu;
                                od.PendVictimPrio = oldPrio;
                                od.PendAggressorPrio = newPrio;
                                od.PendReason = len >= 16 ? *(byte*)(d + 12) : -1;
                                od.BucketPreempts[BucketOf(ts)]++;
                                var ad = Dp(newTid);
                                ad.PreemptsCaused++;
                                ad.Victims.TryGetValue(oldTid, out var vs);
                                if (vs == null) ad.Victims[oldTid] = vs = new PairStat();
                                vs.Count++;
                            }
                        }
                        else { od.OutOther++; od.OutKey = -1; od.OutTs = 0; }
                        od.Next.TryGetValue(newTid, out int nx); od.Next[newTid] = nx + 1;
                        if (newTid == 0) od.ToIdleCore++;
                    }

                    curTid[cpu] = newTid;
                    curStart[cpu] = ts;
                    if (newTid != 0)
                    {
                        var ns = Stat(newTid);
                        ns.Switches++;
                        var nd = Dp(newTid);
                        nd.SwitchIns++;
                        nd.Prio = newPrio;
                        if (nd.LastCpu >= 0 && nd.LastCpu != cpu) nd.Migrations++;
                        nd.LastCpu = cpu;
                        nd.After.TryGetValue(oldTid, out int af); nd.After[oldTid] = af + 1;
                        if (oldTid == 0) nd.FromIdleCore++;

                        int bk = BucketOf(ts);
                        long wokeLat = -1;
                        if (pendingReady.Remove(newTid, out long rt) && ts >= rt)
                        {
                            long lat = (long)((ts - rt) / Tpu);
                            ns.Lat.Add(lat);
                            wokeLat = lat;
                            if (lat > nd.BucketMaxWaitUs[bk]) nd.BucketMaxWaitUs[bk] = (ushort)Math.Min(lat, ushort.MaxValue);
                            if (nd.VictimLog.Wants(lat))
                                nd.VictimLog.Add(new Incident { AtMs = (ts - res.T0) / Tpu / 1000, Kind = 0, Us = lat, Cpu = cpu, Other = oldTid });
                        }
                        ExtraSwitchIn(newTid, ts, newPrio, wokeLat);
                        if (nd.PreemptedAt != 0)
                        {
                            long lost = (long)((ts - nd.PreemptedAt) / Tpu);
                            if (lost >= 0)
                            {
                                nd.PreemptWait.Add(lost);
                                if (lost > nd.BucketMaxWaitUs[bk]) nd.BucketMaxWaitUs[bk] = (ushort)Math.Min(lost, ushort.MaxValue);
                                uint agg = nd.PreemptedByTid;

                                bool movedCore = nd.PreemptedFromCpu >= 0 && nd.PreemptedFromCpu != cpu;
                                var sig = new PreemptSig(nd.PendVictimPrio, nd.PendAggressorPrio, nd.PendReason, nd.PreemptedFromCpu, movedCore ? cpu : -1);
                                if (!nd.PreemptedBy.TryGetValue(agg, out var byAgg)) nd.PreemptedBy[agg] = byAgg = new Dictionary<PreemptSig, PreemptDetail>();
                                if (!byAgg.TryGetValue(sig, out var pd)) byAgg[sig] = pd = new PreemptDetail();
                                pd.Count++;
                                pd.LostUs += lost;

                                if (res.Deep.TryGetValue(agg, out var ad2))
                                {
                                    if (ad2.Victims.TryGetValue(newTid, out var vs2)) vs2.LostUs += lost;
                                    if (ad2.AggressorLog.Wants(lost))
                                        ad2.AggressorLog.Add(new Incident { AtMs = (ts - res.T0) / Tpu / 1000, Kind = 1, Us = lost, Cpu = cpu, Other = newTid });
                                }
                                if (nd.VictimLog.Wants(lost))
                                    nd.VictimLog.Add(new Incident { AtMs = (ts - res.T0) / Tpu / 1000, Kind = 1, Us = lost, Cpu = cpu, Other = agg });
                            }
                            nd.PreemptedAt = 0;
                            nd.PreemptedFromCpu = -1;
                        }
                    }
                    break;
                }
                case 50 when len >= 4:
                {
                    uint wakee = *(uint*)d;
                    uint waker = cpu < 256 ? curTid[cpu] : 0;
                    res.Readies++;
                    pendingReady.TryAdd(wakee, ts);
                    if (captureStacks)
                    {
                        if (res.TidPid.TryGetValue(wakee, out int wpid) && wpid == targetPid) pendingStack[waker] = wakee;
                        else pendingStack.Remove(waker);
                    }
                    ulong key = ((ulong)waker << 32) | wakee;
                    res.Edges.TryGetValue(key, out int c);
                    res.Edges[key] = c + 1;
                    Stat(waker).WakesOut++;
                    Stat(wakee).WakesIn++;

                    var wd = Dp(wakee);
                    bool hadSleep = wd.OutTs != 0 && wd.OutKey >= 0 && ts >= wd.OutTs;
                    long seq = ExtraReady(waker, wakee, ts, hadSleep ? (long)((ts - wd.OutTs) / Tpu) : 0, hadSleep ? wd.OutKey : -1);
                    if (wd.OutTs != 0 && wd.OutKey >= 0 && ts >= wd.OutTs)
                    {
                        long slept = (long)((ts - wd.OutTs) / Tpu);
                        wd.Sleep.Add(slept);
                        wd.WaitSleepUs.TryGetValue(wd.OutKey, out long ws); wd.WaitSleepUs[wd.OutKey] = ws + slept;
                        wd.OutTs = 0;
                    }
                    if (captureIntr && cpu < 256)
                    {
                        var rg = ring[cpu] ??= new RingEntry[RingSize];
                        rg[ringPos[cpu]++ & (RingSize - 1)] = new RingEntry { Ts = ts, Waker = waker, Wakee = wakee, Seq = seq };
                    }
                    break;
                }
                case 1 or 3 or 4 when len >= 8:
                {
                    uint pid = *(uint*)d;
                    uint tid = *(uint*)(d + 4);
                    res.ThreadRecords++;
                    res.TidPid.TryAdd(tid, (int)pid);
                    break;
                }
            }
        }
        catch { res.Errors++; }
    }

    private void OnInterrupt(byte op, long ts, int cpu, byte* d, int len)
    {
        long init = *(long*)d;
        ulong routine = *(ulong*)(d + 8);
        long delta = ts - init;
        if (delta < minDelta) minDelta = delta;
        long fix = (delta > 5_000_000L * 10 || delta < 0) ? minDelta : 0;
        long us = res.IntrPerfSeen < 20 && fix != 0 ? -1 : (long)((delta - fix) / Tpu);
        res.IntrPerfSeen++;
        if (init <= 0 || us < 0 || us > 5_000_000)
        {
            if (res.IntrBadTime++ < 6) Log.Write($"ETW intr op={op} cpu={cpu} len={len} ts={ts} init={init} delta={ts - init} routine=0x{routine:X}");
            us = 0;
        }
        byte kind = op == 67 ? (byte)0 : op == 69 ? (byte)2 : (byte)1;
        res.IntrEvents++;

        var key = (kind, routine);
        if (!res.Routines.TryGetValue(key, out var rs))
        {
            if (res.Routines.Count >= 3000) return;
            res.Routines[key] = rs = new RoutineStat { Kind = kind, Routine = routine };
        }
        rs.Count++;
        rs.Us += us;
        if (us > rs.MaxUs) rs.MaxUs = us;
        if (us > 100) rs.Over100++;
        if (us > 1000) rs.Over1000++;
        rs.CoreUs[cpu] += us;
        if (kind == 0 && len >= 20) rs.LastVector = *(ushort*)(d + 18);

        var ci = res.CoreIntrs[cpu] ??= new CoreIntr();
        if (kind == 0) { ci.IsrUs += us; ci.IsrCount++; if (us > ci.MaxIsrUs) ci.MaxIsrUs = us; }
        else if (kind == 2) { ci.TimerUs += us; ci.TimerCount++; if (us > ci.MaxDpcUs) ci.MaxDpcUs = us; if (us > 100) ci.Dpc100++; if (us > 1000) ci.Dpc1000++; }
        else { ci.DpcUs += us; ci.DpcCount++; if (us > ci.MaxDpcUs) ci.MaxDpcUs = us; if (us > 100) ci.Dpc100++; if (us > 1000) ci.Dpc1000++; }

        uint victim = curTid[cpu];
        if (victim != 0)
        {
            var vd = Dp(victim);
            if (kind == 0) { vd.IsrUs += us; vd.IsrCount++; } else { vd.DpcUs += us; vd.DpcCount++; }
            vd.Interrupted.TryGetValue(key, out var hit);
            if (hit == null) vd.Interrupted[key] = hit = new IntrHit();
            hit.Count++; hit.Us += us; if (us > hit.MaxUs) hit.MaxUs = us;
        }

        var rg = ring[cpu];
        if (rg == null) return;
        for (int i = 0; i < RingSize; i++)
        {
            ref var e = ref rg[i];
            if (e.Ts == 0 || e.Done || e.Ts < init || e.Ts > ts) continue;
            e.Done = true;
            if (e.Waker != 0)
            {
                ulong k0 = ((ulong)e.Waker << 32) | e.Wakee;
                if (res.Edges.TryGetValue(k0, out int n0) && n0 > 0) { if (n0 == 1) res.Edges.Remove(k0); else res.Edges[k0] = n0 - 1; }
                ulong k1 = e.Wakee;
                res.Edges.TryGetValue(k1, out int n1); res.Edges[k1] = n1 + 1;
                var ws = Stat(e.Waker); if (ws.WakesOut > 0) ws.WakesOut--;
                Stat(0).WakesOut++;
            }
            ExtraFromInterrupt(e.Seq);
            rs.Wakes++;
            if (rs.Wakees.Count < 64 || rs.Wakees.ContainsKey(e.Wakee))
            { rs.Wakees.TryGetValue(e.Wakee, out int wn); rs.Wakees[e.Wakee] = wn + 1; }
            var wdp = Dp(e.Wakee);
            wdp.IrqWakes.TryGetValue(key, out int iw); wdp.IrqWakes[key] = iw + 1;
        }
    }

    private void OnStack(byte* d, int len)
    {
        uint stackTid = *(uint*)(d + 12);
        if (!pendingStack.Remove(stackTid, out uint wakee)) return;
        res.StackEvents++;
        int n = Math.Min((len - 16) / 8, 40);
        if (n <= 0) return;
        ulong* fr = (ulong*)(d + 16);
        ulong h = 14695981039346656037UL;
        for (int i = 0; i < n; i++) { h ^= fr[i]; h *= 1099511628211UL; }
        h ^= wakee; h *= 1099511628211UL;
        if (!res.Stacks.TryGetValue(h, out var agg))
        {
            if (res.Stacks.Count >= 6000) return;
            agg = new StackAgg { Frames = new ulong[n], WakerTid = stackTid, WakeeTid = wakee };
            for (int i = 0; i < n; i++) agg.Frames[i] = fr[i];
            res.Stacks[h] = agg;
        }
        agg.Count++;
    }

    internal static IntPtr BuildProps(bool forStart, bool intr = false, bool extended = false)
    {
        IntPtr mem = Marshal.AllocHGlobal(PropsSize);
        byte* p = (byte*)mem;
        for (int i = 0; i < PropsSize; i++) p[i] = 0;
        *(uint*)p = PropsSize;
        *(Guid*)(p + 24) = KernelGuid;
        *(uint*)(p + 40) = 1;
        *(uint*)(p + 44) = 0x20000;
        if (forStart)
        {
            int cpus = Math.Max(4, Native.CpuCount);
            *(uint*)(p + 48) = 128;
            *(uint*)(p + 52) = (uint)(cpus * 2);
            *(uint*)(p + 56) = 128;
            *(uint*)(p + 64) = 0x100;
            *(uint*)(p + 68) = 1;
            *(uint*)(p + 72) = FlagCSwitch | FlagDispatcher | FlagThread | FlagProcess | (intr ? FlagDpc | FlagInterrupt : 0) |
                                 (extended ? FlagDiskIo | FlagDiskFileIo | FlagDiskIoInit | FlagHardFaults | FlagProfile : 0);
        }
        *(uint*)(p + 116) = 120;
        return mem;
    }

    public static uint StopExisting()
    {
        IntPtr props = BuildProps(false);
        try { return Native.ControlTraceW(0, LoggerName, props, 1); }
        finally { Marshal.FreeHGlobal(props); }
    }

    public static EtwOutcome Record(int seconds, int targetPid, bool stacks, bool intr, bool extended, CancellationToken ct, Action<int> progress)
    {
        var oc = new EtwOutcome();
        var s = new EtwSession { captureStacks = stacks, captureIntr = intr, targetPid = targetPid, bucketCount = Math.Min(1500, seconds * 1000 / EtwResult.BucketMs + 30) };
        s.res.TicksPerUs = Tpu;
        s.res.IntrCaptured = intr;
        s.res.BucketCount = s.bucketCount;
        s.res.TargetPid = targetPid;
        if (extended) s.res.Extra = new ExtraData();
        try { Run(s, oc, seconds, ct, progress); }
        catch (Exception ex)
        {
            oc.Error = ex.Message;
            Log.Write("ETW exception: " + ex);
        }
        return oc;
    }

    private static void Run(EtwSession s, EtwOutcome oc, int seconds, CancellationToken ct, Action<int> progress)
    {
        bool priv1 = Native.EnablePrivilege("SeSystemProfilePrivilege");
        Native.EnablePrivilege("SeDebugPrivilege");
        Log.Write($"ETW start, SeSystemProfilePrivilege={priv1}");

        CollectThreadOwners(s.res);

        IntPtr props = BuildProps(true, s.captureIntr, s.res.Extra != null);
        uint rc = Native.StartTraceW(out ulong session, LoggerName, props);
        if (rc == 183)
        {
            Marshal.FreeHGlobal(props);
            oc.AlreadyExists = true;
            Log.Write("ETW: NT Kernel Logger already running (183)");
            return;
        }
        if (rc != 0)
        {
            Marshal.FreeHGlobal(props);
            oc.Error = rc == 5 ? "StartTrace: access denied (run as administrator)" : $"StartTrace failed, error {rc}";
            Log.Write("ETW: " + oc.Error);
            return;
        }

        if (s.captureStacks)
        {
            IntPtr ids = Marshal.AllocHGlobal(24);
            byte* ip = (byte*)ids;
            for (int i = 0; i < 24; i++) ip[i] = 0;
            *(Guid*)ip = ThreadGuid;
            ip[16] = 50;
            bool privOk = Native.EnablePrivilege("SeSystemProfilePrivilege");
            uint src2 = Native.TraceSetInformation(session, 4, ids, 24);
            Log.Write($"ETW stack tracing: SeSystemProfilePrivilege enabled={privOk}");
            Marshal.FreeHGlobal(ids);
            Log.Write($"ETW stack tracing rc={src2}");
            if (src2 != 0)
            {
                s.captureStacks = false;
                s.res.StackNote = $"stack capture unavailable (error {src2})";
            }
        }

        IntPtr logfile = Marshal.AllocHGlobal(448);
        IntPtr namePtr = Marshal.StringToHGlobalUni(LoggerName);
        Native.EventRecordCallback cb = s.OnEvent;
        IntPtr cbPtr = Marshal.GetFunctionPointerForDelegate(cb);
        ulong trace = ulong.MaxValue;
        Thread? worker = null;
        FreqSampler? clock = null;
        try
        {
            byte* lf = (byte*)logfile;
            for (int i = 0; i < 448; i++) lf[i] = 0;
            *(IntPtr*)(lf + 8) = namePtr;
            *(uint*)(lf + 28) = 0x100 | 0x10000000;
            *(IntPtr*)(lf + 424) = cbPtr;

            trace = Native.OpenTraceW(logfile);
            if (trace == ulong.MaxValue)
            {
                oc.Error = $"OpenTrace failed, error {Marshal.GetLastWin32Error()}";
                Log.Write("ETW: " + oc.Error);
                return;
            }

            ulong tr = trace;
            worker = new Thread(() =>
            {
                uint prc = Native.ProcessTrace(new[] { tr }, 1, IntPtr.Zero, IntPtr.Zero);
                Log.Write($"ETW ProcessTrace returned {prc}");
            }) { IsBackground = true, Name = "ETW consumer" };
            var started = DateTime.UtcNow;
            worker.Start();
            if (s.res.Extra != null) clock = new FreqSampler(s.res.Extra.Freq);

            for (int i = 1; i <= seconds && !ct.IsCancellationRequested; i++)
            {
                Thread.Sleep(1000);
                progress(i);
            }
            s.res.Seconds = (DateTime.UtcNow - started).TotalSeconds;
        }
        finally
        {
            clock?.Dispose();
            IntPtr stopProps = BuildProps(false);
            uint src = Native.ControlTraceW(0, LoggerName, stopProps, 1);
            Log.Write($"ETW stop rc={src}");
            if (src == 0)
            {
                byte* sp = (byte*)stopProps;
                s.res.Lost = *(uint*)(sp + 88) + *(uint*)(sp + 100);
            }
            Marshal.FreeHGlobal(stopProps);
            worker?.Join(15000);
            if (trace != ulong.MaxValue) Native.CloseTrace(trace);
            GC.KeepAlive(cb);
            Marshal.FreeHGlobal(logfile);
            Marshal.FreeHGlobal(namePtr);
            Marshal.FreeHGlobal(props);
        }

        if (oc.Error != null) return;

        CollectThreadOwners(s.res);
        s.res.CpuCount = Math.Max(s.maxCpu, 1);
        foreach (var pid in s.res.TidPid.Values.Distinct().ToList())
            s.res.ProcNames[pid] = ThreadUtil.ProcessName(pid);
        ResolveRoutines(s.res);
        Log.Write($"ETW intr={(s.captureIntr ? "on" : "off")} isr/dpc events={s.res.IntrEvents} routines={s.res.Routines.Count} perfSeen={s.res.IntrPerfSeen} badTime={s.res.IntrBadTime} tpu={s.res.TicksPerUs:F2}");
        Log.Write($"ETW done: stacks={s.res.StackEvents}/{s.res.Stacks.Count} events={s.res.Events} cswitch={s.res.CSwitches} ready={s.res.Readies} lost={s.res.Lost} errors={s.res.Errors} threadRecords={s.res.ThreadRecords}");
        oc.Result = s.res;
    }

    private static void ResolveRoutines(EtwResult res)
    {
        if (res.Routines.Count == 0) return;
        ModuleMap map;
        try { map = ModuleMap.ForKernel(); }
        catch (Exception ex) { Log.Write("ETW: kernel module map failed: " + ex.Message); return; }
        foreach (var rs in res.Routines.Values)
        {
            var m = map.Find(rs.Routine);
            if (m != null) { rs.Module = m.Name; rs.Offset = (long)(rs.Routine - m.Base); }
            rs.Class = DriverClass.Of(rs.Module);
        }
    }

    private static void CollectThreadOwners(EtwResult res)
    {
        foreach (var (pid, tids) in ThreadUtil.Snapshot())
            foreach (var t in tids) res.TidPid.TryAdd(t, pid);
    }
}
