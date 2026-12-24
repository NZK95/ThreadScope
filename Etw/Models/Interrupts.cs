namespace ThreadScope;

internal sealed class IntrHit
{
    public int Count;
    public long Us;
    public long MaxUs;
}

internal sealed class RoutineStat
{
    public byte Kind;
    public ulong Routine;
    public int Count;
    public long Us, MaxUs;
    public int Over100, Over1000;
    public long[] CoreUs = new long[256];
    public int Wakes;
    public readonly Dictionary<uint, int> Wakees = new();
    public ushort LastVector;
    public string Module = "";
    public string Class = "";
    public long Offset;

    public static string KindName(int k) => k == 0 ? "ISR" : k == 1 ? "DPC" : "Timer DPC";
}

internal sealed class CoreIntr
{
    public long IsrUs, DpcUs, TimerUs;
    public int IsrCount, DpcCount, TimerCount;
    public long MaxDpcUs, MaxIsrUs;
    public int Dpc100, Dpc1000;
}
