using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ThreadScope;

internal struct ChainLink { public uint Tid; public long SleptUs, LatUs; public int Key; }

internal sealed class ChainRec
{
    public double AtMs;
    public long StallUs;
    public List<ChainLink> Links = new();
}

internal sealed class IoAgg
{
    public int Count;
    public long Bytes, Us, MaxUs;
    public double MaxAtMs;
}

internal sealed class ThreadExtra
{
    public readonly Hist Interval = new();
    public long LastReadyTs;
    public readonly List<(long Us, double AtMs)> Gaps = new();
    public readonly List<ChainRec> Waits = new(), Sleeps = new();
    public readonly long[] PrioRunUs = new long[32], PrioLatUs = new long[32];
    public readonly int[] PrioIns = new int[32], PrioLatN = new int[32], PrioPreempted = new int[32];
    public readonly Dictionary<uint, long> Sibling = new();
    public readonly Dictionary<ulong, int> Samples = new();
}

internal sealed class ExtraData
{
    public readonly Dictionary<uint, ThreadExtra> Threads = new();
    public readonly Dictionary<(uint Tid, ulong File, byte Kind), IoAgg> Io = new();
    public readonly Dictionary<ulong, string> Files = new();
    public readonly List<(long Time, float[] Mhz, float[] Base)> Freq = new();

    public readonly long QpcZero = DateTime.UtcNow.ToFileTimeUtc() - (long)(Stopwatch.GetTimestamp() * (1e7 / Stopwatch.Frequency));
    public long FromQpc(long qpc) => QpcZero + (long)(qpc * (1e7 / Stopwatch.Frequency));

    public ThreadExtra Of(uint tid)
    {
        if (!Threads.TryGetValue(tid, out var t)) Threads[tid] = t = new ThreadExtra();
        return t;
    }
}
