namespace ThreadScope;

internal sealed class PairStat
{
    public int Count;
    public long LostUs;
    public int Higher, Equal, Lower;
}

internal readonly struct PreemptSig : IEquatable<PreemptSig>
{
    public readonly int VictimPrio, AggressorPrio, Reason, OnCore, ToCore;

    public PreemptSig(int victimPrio, int aggressorPrio, int reason, int onCore, int toCore)
    {
        VictimPrio = victimPrio; AggressorPrio = aggressorPrio; Reason = reason; OnCore = onCore; ToCore = toCore;
    }

    public bool Equals(PreemptSig o) =>
        VictimPrio == o.VictimPrio && AggressorPrio == o.AggressorPrio && Reason == o.Reason && OnCore == o.OnCore && ToCore == o.ToCore;
    public override bool Equals(object? o) => o is PreemptSig p && Equals(p);
    public override int GetHashCode() => HashCode.Combine(VictimPrio, AggressorPrio, Reason, OnCore, ToCore);
}

internal sealed class PreemptDetail
{
    public int Count;
    public long LostUs;
}
