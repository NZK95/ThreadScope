namespace ThreadScope;

internal sealed class EtwThreadDeep
{
    public readonly Hist Slice = new();
    public readonly Hist Sleep = new();
    public readonly Hist PreemptWait = new();

    public int SwitchIns, Migrations, FromIdleCore, ToIdleCore;
    public int Prio = -1;
    public int OutWaiting, OutPreempted, OutOther;

    public readonly Dictionary<int, int> WaitCount = new();
    public readonly Dictionary<int, long> WaitSleepUs = new();

    public readonly Dictionary<uint, int> After = new();
    public readonly Dictionary<uint, int> Next = new();

    public readonly Dictionary<uint, Dictionary<PreemptSig, PreemptDetail>> PreemptedBy = new();
    public readonly Dictionary<uint, PairStat> Victims = new();
    public int PreemptsCaused;

    public readonly IncidentLog VictimLog = new();
    public readonly IncidentLog AggressorLog = new();

    public long IsrUs, DpcUs;
    public int IsrCount, DpcCount;
    public readonly Dictionary<(byte Kind, ulong Routine), IntrHit> Interrupted = new();
    public readonly Dictionary<(byte Kind, ulong Routine), int> IrqWakes = new();

    public uint[] BucketRunUs = Array.Empty<uint>();
    public ushort[] BucketMaxWaitUs = Array.Empty<ushort>();
    public ushort[] BucketPreempts = Array.Empty<ushort>();

    internal int LastCpu = -1;
    internal long OutTs;
    internal int OutKey = -1;
    internal long PreemptedAt;
    internal uint PreemptedByTid;
    internal int PreemptedFromCpu = -1;
    internal int PendVictimPrio = -1, PendAggressorPrio = -1, PendReason = -1;

    public void AllocBuckets(int n)
    {
        BucketRunUs = new uint[n];
        BucketMaxWaitUs = new ushort[n];
        BucketPreempts = new ushort[n];
    }
}
