using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ThreadScope;

internal sealed unsafe partial class EtwSession
{
    private static readonly Guid PageFaultGuid = new("3d6fa8d3-fe05-11d0-9dda-00c04fd7ba7c");
    private static readonly Guid DiskGuid = new("3d6fa8d4-fe05-11d0-9dda-00c04fd7ba7c");
    private static readonly Guid FileGuid = new("90cbdc39-4a3e-11d1-84f4-0000f80464e3");
    private const uint FlagDiskIo = 0x100, FlagDiskFileIo = 0x200, FlagDiskIoInit = 0x400, FlagHardFaults = 0x2000, FlagProfile = 0x01000000;

    private struct Wake { public long Seq, PrevSeq, SleptUs, LatUs; public uint Tid, Waker; public int Key; }
    private const int WakeRing = 1 << 19;
    private Wake[] wakes = Array.Empty<Wake>();
    private long wakeSeq;
    private readonly Dictionary<uint, long> lastWake = new();
    private readonly long[] smtLast = new long[256];

    private double AtMs(long ts) => res.T0 == 0 ? 0 : (ts - res.T0) / Tpu / 1000;

    private bool OnExtraEvent(byte* r, in Guid g)
    {
        var x = res.Extra;
        if (x == null) return false;
        byte op = r[45];
        bool sample = g == PerfGuid && op == 46;
        bool fault = g == PageFaultGuid, disk = g == DiskGuid, file = g == FileGuid;
        if (!sample && !fault && !disk && !file) return false;

        long ts = *(long*)(r + 16);
        int len = *(ushort*)(r + 86);
        byte* d = *(byte**)(r + 96);
        if (d == null) return true;

        if (sample && len >= 12)
        {
            uint tid = *(uint*)(d + 8);
            if (tid == 0) return true;
            var s = x.Of(tid).Samples;
            ulong ip = *(ulong*)d;
            if (s.TryGetValue(ip, out int n)) s[ip] = n + 1;
            else if (s.Count < 4000) s[ip] = 1;
        }
        else if (file && (op == 0 || op == 32 || op == 36) && len > 10)
        {
            if (x.Files.Count < 300000) x.Files[*(ulong*)d] = new string((char*)(d + 8), 0, (len - 8) / 2).TrimEnd('\0');
        }
        else if (fault && op == 32 && len >= 40)
        {
            long us = (ts - x.FromQpc(*(long*)d)) / 10;
            AddIo(x, *(uint*)(d + 32), *(ulong*)(d + 24), 2, *(uint*)(d + 36), us, ts);
        }
        else if (disk && (op == 10 || op == 11) && len >= 52)
        {
            long us = (long)(*(ulong*)(d + 40) / Tpu);
            AddIo(x, *(uint*)(d + 48), *(ulong*)(d + 24), (byte)(op - 10), *(uint*)(d + 8), us, ts);
        }
        return true;
    }

    private void AddIo(ExtraData x, uint tid, ulong fileKey, byte kind, long bytes, long us, long ts)
    {
        if (us < 0 || us > 60_000_000) us = 0;
        var key = (tid, fileKey, kind);
        if (!x.Io.TryGetValue(key, out var a))
        {
            if (x.Io.Count >= 100000) return;
            x.Io[key] = a = new IoAgg();
        }
        a.Count++; a.Bytes += bytes; a.Us += us;
        if (us >= a.MaxUs) { a.MaxUs = us; a.MaxAtMs = AtMs(ts); }
    }

    private void ExtraSwitch(int cpu, long ts, uint oldTid, int oldPrio, long start, bool preempted)
    {
        var x = res.Extra;
        if (x == null) return;
        if (oldTid != 0 && oldPrio is >= 0 and < 32)
        {
            var o = x.Of(oldTid);
            if (start != 0 && ts >= start && curTid[cpu] == oldTid) o.PrioRunUs[oldPrio] += (long)((ts - start) / Tpu);
            if (preempted) o.PrioPreempted[oldPrio]++;
        }
        int sib = Topology.Sibling[cpu];
        if (sib < 0) return;
        if (smtLast[cpu] != 0 && ts > smtLast[cpu])
        {
            long us = (long)((ts - smtLast[cpu]) / Tpu);
            uint a = curTid[cpu], b = curTid[sib];
            if (a != 0) { var m = x.Of(a).Sibling; m[b] = m.GetValueOrDefault(b) + us; }
            if (b != 0) { var m = x.Of(b).Sibling; m[a] = m.GetValueOrDefault(a) + us; }
        }
        smtLast[cpu] = smtLast[sib] = ts;
    }

    private void ExtraSwitchIn(uint tid, long ts, int prio, long latUs)
    {
        var x = res.Extra;
        if (x == null) return;
        var t = x.Of(tid);
        if (prio is >= 0 and < 32)
        {
            t.PrioIns[prio]++;
            if (latUs >= 0) { t.PrioLatUs[prio] += latUs; t.PrioLatN[prio]++; }
        }
        if (latUs < 0 || !lastWake.TryGetValue(tid, out long seq)) return;
        ref var w = ref wakes[seq % WakeRing];
        if (w.Seq != seq) return;
        w.LatUs = latUs;
        Keep(t.Waits, latUs, seq, ts);
        Keep(t.Sleeps, w.SleptUs, seq, ts);
    }

    private void Keep(List<ChainRec> list, long stall, long seq, long ts)
    {
        if (stall <= 0) return;
        int at = -1;
        if (list.Count >= 6)
        {
            at = 0;
            for (int i = 1; i < list.Count; i++) if (list[i].StallUs < list[at].StallUs) at = i;
            if (stall <= list[at].StallUs) return;
        }
        var rec = new ChainRec { AtMs = AtMs(ts), StallUs = stall };
        while (seq > 0 && rec.Links.Count < 6)
        {
            var w = wakes[seq % WakeRing];
            if (w.Seq != seq) break;
            rec.Links.Add(new ChainLink { Tid = w.Tid, SleptUs = w.SleptUs, LatUs = w.LatUs, Key = w.Key });
            if (w.Waker == 0) { rec.Links.Add(new ChainLink { Tid = 0, Key = -1 }); break; }
            if (w.PrevSeq == 0) { rec.Links.Add(new ChainLink { Tid = w.Waker, Key = -1 }); break; }
            seq = w.PrevSeq;
        }
        if (at < 0) list.Add(rec); else list[at] = rec;
    }

    private long ExtraReady(uint waker, uint wakee, long ts, long sleptUs, int key)
    {
        var x = res.Extra;
        if (x == null) return 0;
        var t = x.Of(wakee);
        if (t.LastReadyTs != 0 && ts > t.LastReadyTs)
        {
            long gap = (long)((ts - t.LastReadyTs) / Tpu);
            t.Interval.Add(gap);
            if (t.Gaps.Count < 10) t.Gaps.Add((gap, AtMs(ts)));
            else
            {
                int min = 0;
                for (int i = 1; i < t.Gaps.Count; i++) if (t.Gaps[i].Us < t.Gaps[min].Us) min = i;
                if (gap > t.Gaps[min].Us) t.Gaps[min] = (gap, AtMs(ts));
            }
        }
        t.LastReadyTs = ts;

        if (wakes.Length == 0) wakes = new Wake[WakeRing];
        long seq = ++wakeSeq;
        lastWake.TryGetValue(waker, out long prev);
        wakes[seq % WakeRing] = new Wake { Seq = seq, PrevSeq = waker == 0 ? 0 : prev, Tid = wakee, Waker = waker, SleptUs = sleptUs, Key = key };
        lastWake[wakee] = seq;
        return seq;
    }

    private void ExtraFromInterrupt(long seq)
    {
        if (seq <= 0 || wakes.Length == 0) return;
        ref var w = ref wakes[seq % WakeRing];
        if (w.Seq == seq) { w.Waker = 0; w.PrevSeq = 0; }
    }
}
