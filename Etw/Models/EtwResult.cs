using System.Runtime.InteropServices;

namespace ThreadScope;

internal sealed class EtwThreadStat
{
    public Hist Lat = new();
    public long[] RunUs = new long[256];
    public int WakesOut, WakesIn, Switches, Preempted;
}

internal sealed class StackAgg
{
    public ulong[] Frames = Array.Empty<ulong>();
    public long Count;
    public uint WakerTid;
    public uint WakeeTid;
}

internal sealed class EtwResult
{
    public Dictionary<ulong, StackAgg> Stacks = new();
    public Dictionary<ulong, int> Preempts = new();
    public long StackEvents;
    public string StackNote = "";
    public int TargetPid;
    public Dictionary<uint, EtwThreadStat> Stats = new();
    public Dictionary<ulong, int> Edges = new();
    public Dictionary<uint, int> TidPid = new();
    public Dictionary<int, string> ProcNames = new();
    public int CpuCount;
    public long Events, CSwitches, Readies, Lost, Errors;
    public double Seconds;
    public int ThreadRecords;

    public Dictionary<uint, EtwThreadDeep> Deep = new();
    public ExtraData? Extra;
    public Dictionary<(byte Kind, ulong Routine), RoutineStat> Routines = new();
    public CoreIntr[] CoreIntrs = new CoreIntr[256];
    public bool IntrCaptured;
    public long IntrEvents;
    public long IntrPerfSeen, IntrBadTime;
    public double TicksPerUs = 10;
    public long T0;
    public int BucketCount;
    public const int BucketMs = 100;

    public int PidOf(uint tid) => TidPid.TryGetValue(tid, out var p) ? p : -1;

    public string ProcName(int pid) => pid == 0 ? "Idle" : pid < 0 ? "(unknown)" : ProcNames.TryGetValue(pid, out var n) ? n : $"pid {pid}";
}

internal sealed class EtwOutcome
{
    public EtwResult? Result;
    public string? Error;
    public bool AlreadyExists;
}
