using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ThreadScope;

internal sealed class CoreSample
{
    public double Load, User, Kernel, Dpc, Isr;
    public double IntPerSec;
    public double MHz;
    public readonly List<double> History = new();
}

internal sealed class CoreSampler : IDisposable
{
    private const int HistoryLen = 60;
    private readonly int n = Math.Min(Native.CpuCount, 64);
    private long[]? prev;
    private long prevTick;
    public CoreSample[] Cores { get; }
    public string FreqSource { get; private set; } = "";

    private IntPtr pdhQuery;
    private IntPtr[] perfCounters = Array.Empty<IntPtr>();
    private IntPtr[] baseCounters = Array.Empty<IntPtr>();
    private IntPtr loadQuery;
    private IntPtr[][] loadCounters = Array.Empty<IntPtr[]>();
    private bool usePdhLoad;
    private int emptySamples;
    private bool loggedLoad;

    [StructLayout(LayoutKind.Sequential)] private struct PdhValue { public uint Status; public double Value; }
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQueryW(string? src, IntPtr user, out IntPtr q);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounterW(IntPtr q, string path, IntPtr user, out IntPtr c);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr q);
    [DllImport("pdh.dll")] private static extern uint PdhGetFormattedCounterValue(IntPtr c, uint fmt, out uint type, out PdhValue v);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr q);

    [DllImport("powrprof.dll")] private static extern int CallNtPowerInformation(int level, IntPtr input, uint inLen, IntPtr output, uint outLen);

    public CoreSampler()
    {
        Cores = new CoreSample[n];
        for (int i = 0; i < n; i++) Cores[i] = new CoreSample();
        InitFrequency();
    }

    private void InitFrequency()
    {
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out pdhQuery) == 0)
            {
                perfCounters = new IntPtr[n];
                baseCounters = new IntPtr[n];
                bool ok = true;
                for (int i = 0; i < n && ok; i++)
                {
                    ok &= PdhAddEnglishCounterW(pdhQuery, $"\\Processor Information(0,{i})\\% Processor Performance", IntPtr.Zero, out perfCounters[i]) == 0;
                    ok &= PdhAddEnglishCounterW(pdhQuery, $"\\Processor Information(0,{i})\\Processor Frequency", IntPtr.Zero, out baseCounters[i]) == 0;
                }
                if (ok && PdhCollectQueryData(pdhQuery) == 0) { FreqSource = "effective frequency (performance counters)"; return; }
                PdhCloseQuery(pdhQuery);
                pdhQuery = IntPtr.Zero;
            }
        }
        catch (Exception ex) { Log.Write("PDH frequency counters unavailable: " + ex.Message); pdhQuery = IntPtr.Zero; }
        FreqSource = "frequency reported by Windows power API (may show the nominal value)";
    }

    public void Sample()
    {
        if (usePdhLoad) SampleLoadPdh(); else SampleLoad();
        SampleFrequency();
    }

    private static readonly string[] LoadNames = { "% Processor Time", "% User Time", "% DPC Time", "% Interrupt Time", "Interrupts/sec" };

    private void SwitchToPdhLoad(string why)
    {
        Log.Write("Cores: " + why + " - using performance counters for load");
        usePdhLoad = true;
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out loadQuery) != 0) return;
            loadCounters = new IntPtr[n][];
            for (int i = 0; i < n; i++)
            {
                loadCounters[i] = new IntPtr[LoadNames.Length];
                for (int k = 0; k < LoadNames.Length; k++)
                    PdhAddEnglishCounterW(loadQuery, $"\\Processor Information(0,{i})\\{LoadNames[k]}", IntPtr.Zero, out loadCounters[i][k]);
            }
            PdhCollectQueryData(loadQuery);
        }
        catch (Exception ex) { Log.Write("PDH load counters failed: " + ex.Message); loadQuery = IntPtr.Zero; }
    }

    private void SampleLoadPdh()
    {
        if (loadQuery == IntPtr.Zero || PdhCollectQueryData(loadQuery) != 0) return;
        for (int i = 0; i < n; i++)
        {
            double V(int k) => PdhGetFormattedCounterValue(loadCounters[i][k], 0x200, out _, out var v) == 0 ? v.Value : 0;
            var c = Cores[i];
            c.Load = Math.Clamp(V(0), 0, 100);
            c.User = Math.Clamp(V(1), 0, 100);
            c.Dpc = Math.Clamp(V(2), 0, 100);
            c.Isr = Math.Clamp(V(3), 0, 100);
            c.Kernel = Math.Clamp(c.Load - c.User - c.Dpc - c.Isr, 0, 100);
            c.IntPerSec = V(4);
            c.History.Add(c.Load);
            if (c.History.Count > HistoryLen) c.History.RemoveAt(0);
        }
    }

    private void SampleLoad()
    {
        int size = 48 * Math.Max(Native.CpuCount, 1);
        IntPtr buf = Marshal.AllocHGlobal(size);
        try
        {
            int st = Native.NtQuerySystemInformation(8, buf, size, out int ret);
            if (!loggedLoad) { loggedLoad = true; Log.Write($"Cores: NtQuerySystemInformation(8) status=0x{st:X} returned={ret} cpus={n} bytesPerCpu={(n > 0 ? ret / Math.Max(1, Native.CpuCount) : 0)}"); }
            if (st != 0) { SwitchToPdhLoad($"NtQuerySystemInformation failed 0x{st:X}"); return; }
            int per = 48;
            var cur = new long[n * 6];
            for (int i = 0; i < n; i++)
            {
                IntPtr p = buf + i * per;
                cur[i * 6 + 0] = Marshal.ReadInt64(p, 0);
                cur[i * 6 + 1] = Marshal.ReadInt64(p, 8);
                cur[i * 6 + 2] = Marshal.ReadInt64(p, 16);
                cur[i * 6 + 3] = Marshal.ReadInt64(p, 24);
                cur[i * 6 + 4] = Marshal.ReadInt64(p, 32);
                cur[i * 6 + 5] = Marshal.ReadInt32(p, 40) & 0xFFFFFFFFL;
            }
            long now = Stopwatch.GetTimestamp();
            if (prev != null)
            {
                bool any = false;
                for (int i = 0; i < n; i++) if (cur[i * 6 + 1] + cur[i * 6 + 2] != prev[i * 6 + 1] + prev[i * 6 + 2]) { any = true; break; }
                if (!any && ++emptySamples >= 3) { SwitchToPdhLoad("kernel/user times do not change"); return; }
                if (any) emptySamples = 0;
                double secs = (now - prevTick) / (double)Stopwatch.Frequency;
                for (int i = 0; i < n; i++)
                {
                    double dIdle = cur[i * 6] - prev[i * 6], dK = cur[i * 6 + 1] - prev[i * 6 + 1], dU = cur[i * 6 + 2] - prev[i * 6 + 2];
                    double dDpc = cur[i * 6 + 3] - prev[i * 6 + 3], dInt = cur[i * 6 + 4] - prev[i * 6 + 4];
                    double total = dK + dU;
                    if (total <= 0) continue;
                    var c = Cores[i];
                    c.Load = Math.Clamp(100.0 * (total - dIdle) / total, 0, 100);
                    c.User = Math.Clamp(100.0 * dU / total, 0, 100);
                    c.Dpc = Math.Clamp(100.0 * dDpc / total, 0, 100);
                    c.Isr = Math.Clamp(100.0 * dInt / total, 0, 100);
                    c.Kernel = Math.Clamp(c.Load - c.User - c.Dpc - c.Isr, 0, 100);
                    c.IntPerSec = secs > 0 ? (cur[i * 6 + 5] - prev[i * 6 + 5]) / secs : 0;
                    c.History.Add(c.Load);
                    if (c.History.Count > HistoryLen) c.History.RemoveAt(0);
                }
            }
            prev = cur;
            prevTick = now;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private void SampleFrequency()
    {
        try
        {
            if (pdhQuery != IntPtr.Zero)
            {
                if (PdhCollectQueryData(pdhQuery) != 0) return;
                for (int i = 0; i < n; i++)
                {
                    if (PdhGetFormattedCounterValue(perfCounters[i], 0x200, out _, out var perf) == 0 &&
                        PdhGetFormattedCounterValue(baseCounters[i], 0x200, out _, out var bas) == 0)
                        Cores[i].MHz = bas.Value * perf.Value / 100.0;
                }
                return;
            }
            IntPtr buf = Marshal.AllocHGlobal(24 * Math.Max(Native.CpuCount, 1));
            try
            {
                if (CallNtPowerInformation(11, IntPtr.Zero, 0, buf, (uint)(24 * Math.Max(Native.CpuCount, 1))) != 0) return;
                for (int i = 0; i < n; i++) Cores[i].MHz = Marshal.ReadInt32(buf, i * 24 + 8);
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { }
    }

    public void Dispose()
    {
        if (pdhQuery != IntPtr.Zero) { try { PdhCloseQuery(pdhQuery); } catch { } pdhQuery = IntPtr.Zero; }
        if (loadQuery != IntPtr.Zero) { try { PdhCloseQuery(loadQuery); } catch { } loadQuery = IntPtr.Zero; }
    }
}
