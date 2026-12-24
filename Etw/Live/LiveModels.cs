using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ThreadScope;

internal sealed class LiveThread
{
    public long RunUs;
    public int SwitchIns, Won, Lost;
    public sbyte Prio;
    public long MaxWaitUs;
}

internal sealed class LivePair { public int Count, Higher, Equal, Lower; }

internal sealed class LiveIntr { public int Count; public long Us; public long MaxUs; }

internal sealed class LiveCore
{
    public uint Cur;
    public long CurStart;
    public sbyte CurPrio;
    public int Switches;
    public long WaitSumUs, WaitMaxUs; public int WaitCount;
    public readonly Dictionary<uint, LiveThread> Threads = new();
    public readonly Dictionary<ulong, LivePair> Pairs = new();
    public readonly Dictionary<(byte Kind, ulong Routine), LiveIntr> Intr = new();
}

internal sealed class LiveSnapshot
{
    public double Seconds;
    public LiveCore[] Cores = Array.Empty<LiveCore>();
}
