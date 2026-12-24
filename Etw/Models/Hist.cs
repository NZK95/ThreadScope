using System.Runtime.InteropServices;

namespace ThreadScope;

internal sealed class Hist
{
    private readonly long[] buckets = new long[200];
    public long Count;
    public long SumUs;
    public long MaxUs;

    public void Add(long us)
    {
        if (us < 0) us = 0;
        int idx = us == 0 ? 0 : (int)(Math.Log2(us + 1) * 4);
        if (idx >= buckets.Length) idx = buckets.Length - 1;
        buckets[idx]++;
        Count++;
        SumUs += us;
        if (us > MaxUs) MaxUs = us;
    }

    public double AvgUs => Count == 0 ? 0 : (double)SumUs / Count;

    public List<(double LoUs, double HiUs, long Count)> PowerBins()
    {
        var list = new List<(double, double, long)>();
        for (int k = 0; k * 4 < buckets.Length; k++)
        {
            long n = 0;
            for (int i = k * 4; i < k * 4 + 4 && i < buckets.Length; i++) n += buckets[i];
            if (n > 0) list.Add((Math.Pow(2, k) - 1, Math.Pow(2, k + 1) - 1, n));
        }
        return list;
    }

    public double Percentile(double p)
    {
        if (Count == 0) return 0;
        long target = (long)Math.Ceiling(p * Count);
        long acc = 0;
        for (int i = 0; i < buckets.Length; i++)
        {
            acc += buckets[i];
            if (acc >= target)
                return Math.Min(MaxUs, Math.Pow(2, (i + 1) / 4.0) - 1);
        }
        return MaxUs;
    }
}
