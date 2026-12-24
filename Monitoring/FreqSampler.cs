using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ThreadScope;

internal sealed class FreqSampler : IDisposable
{
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] private static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out Value value);
    [DllImport("pdh.dll")] private static extern int PdhCloseQuery(IntPtr query);

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct Value { [FieldOffset(0)] public uint Status; [FieldOffset(8)] public double D; }

    private readonly ManualResetEventSlim stop = new();
    private readonly Thread thread;

    public FreqSampler(List<(long, float[], float[])> into)
    {
        thread = new Thread(() => Run(into)) { IsBackground = true, Name = "CPU clock sampler" };
        thread.Start();
    }

    private void Run(List<(long, float[], float[])> into)
    {
        IntPtr q = IntPtr.Zero;
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out q) != 0) return;
            int n = Math.Min(Native.CpuCount, 64);
            var perf = new IntPtr[n];
            var nominal = new IntPtr[n];
            for (int i = 0; i < n; i++)
            {
                PdhAddEnglishCounterW(q, $@"\Processor Information(0,{i})\% Processor Performance", IntPtr.Zero, out perf[i]);
                PdhAddEnglishCounterW(q, $@"\Processor Information(0,{i})\Processor Frequency", IntPtr.Zero, out nominal[i]);
            }
            PdhCollectQueryData(q);
            while (!stop.Wait(100))
            {
                if (PdhCollectQueryData(q) != 0) continue;
                var mhz = new float[n];
                var basis = new float[n];
                for (int i = 0; i < n; i++)
                {
                    if (PdhGetFormattedCounterValue(nominal[i], 0x200, IntPtr.Zero, out var b) != 0) continue;
                    if (PdhGetFormattedCounterValue(perf[i], 0x8200, IntPtr.Zero, out var p) != 0) continue;
                    basis[i] = (float)b.D;
                    mhz[i] = (float)(b.D * p.D / 100);
                }
                into.Add((DateTime.UtcNow.ToFileTimeUtc(), mhz, basis));
            }
        }
        catch (Exception ex) { Log.Write("Clock sampler: " + ex.Message); }
        finally { if (q != IntPtr.Zero) PdhCloseQuery(q); }
    }

    public void Dispose()
    {
        stop.Set();
        thread.Join(3000);
    }
}
