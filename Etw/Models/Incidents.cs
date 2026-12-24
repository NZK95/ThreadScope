namespace ThreadScope;

internal sealed class Incident
{
    public double AtMs;
    public byte Kind;
    public long Us;
    public int Cpu;
    public uint Other;
}

internal sealed class IncidentLog
{
    public const int Cap = 24;
    public readonly List<Incident> Items = new();
    private long minUs;

    public bool Wants(long us) => Items.Count < Cap || us > minUs;

    public void Add(Incident i)
    {
        if (Items.Count < Cap) Items.Add(i);
        else
        {
            int min = 0;
            for (int k = 1; k < Items.Count; k++) if (Items[k].Us < Items[min].Us) min = k;
            if (i.Us <= Items[min].Us) return;
            Items[min] = i;
        }
        minUs = Items.Count < Cap ? 0 : Items.Min(x => x.Us);
    }
}
