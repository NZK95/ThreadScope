using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace ThreadScope;

internal sealed class ProcRow
{
    public int Pid, Parent, Threads, Handles, Session, BasePriority;
    public string Name = "";
    public long Created, CpuTime, KernelTime, Private, WorkingSet, ReadBytes, WriteBytes;
    public ulong Cycles, Ctx;
    public uint Faults;
    public double Cpu, KernelPct, Mcycles, CtxRate, ReadRate, WriteRate, FaultRate;
    public ulong Affinity;
    public string Boost = "";
    public int MemPriority = -1, IoPriority = -1, GpuPriority = -1, Depth;
    public bool HasChildren, GpuAssumed;
    public StaticInfo Info = new();
}

internal sealed class StaticInfo
{
    public string Path = "", User = "", Elevated = "", CommandLine = "", Description = "";
}

internal sealed class ProcessTable : IDisposable
{
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(IntPtr h, int cls, IntPtr buf, int len, out int ret);
    [DllImport("ntdll.dll")] private static extern int NtSetInformationProcess(IntPtr h, int cls, ref int value, int len);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(IntPtr token, int cls, out int value, int len, out int ret);

    private const int ProcHeader = 256, ThreadSize = 136;
    public const int IoPriorityClass = 33, PagePriorityClass = 39;
    private const uint SetInformation = 0x0200, QueryInformation = 0x0400;
    public const int GpuPriorityClass = -1;
    [DllImport("gdi32.dll")] private static extern int D3DKMTGetProcessSchedulingPriorityClass(IntPtr process, out int cls);
    [DllImport("gdi32.dll")] private static extern int D3DKMTSetProcessSchedulingPriorityClass(IntPtr process, int cls);

    private IntPtr buf;
    private int cap = 2 << 20;
    private Dictionary<(int, long), ProcRow> last = new();
    private readonly Dictionary<(int, long), StaticInfo> known = new();
    private readonly Stopwatch watch = new();
    private readonly Dictionary<(int Pid, int Class), int> originals = new();
    private readonly Dictionary<int, int> gpuSetHere = new();
    public int LastGpuStatus { get; private set; }
    private bool gpuLogged;

    public List<ProcRow> Sample()
    {
        var rows = new List<ProcRow>();
        if (buf == IntPtr.Zero) buf = Marshal.AllocHGlobal(cap);
        int status = -1;
        for (int attempt = 0; attempt < 4 && status != 0; attempt++)
        {
            status = Native.NtQuerySystemInformation(57, buf, cap, out int need);
            if (status == 0) break;
            Marshal.FreeHGlobal(buf);
            cap = Math.Max(cap * 2, need + (256 << 10));
            buf = Marshal.AllocHGlobal(cap);
        }
        if (status != 0) return rows;

        double dt = watch.IsRunning ? Math.Max(0.05, watch.Elapsed.TotalSeconds) : 0;
        watch.Restart();
        var now = new Dictionary<(int, long), ProcRow>();
        for (int off = 0; off + ProcHeader <= cap;)
        {
            IntPtr p = buf + off;
            int next = Marshal.ReadInt32(p, 0), count = Marshal.ReadInt32(p, 4);
            int nameLen = (ushort)Marshal.ReadInt16(p, 56);
            IntPtr namePtr = Marshal.ReadIntPtr(p, 64);
            var r = new ProcRow
            {
                Pid = (int)Marshal.ReadInt64(p, 80), Parent = (int)Marshal.ReadInt64(p, 88), Threads = count,
                Name = namePtr == IntPtr.Zero ? "Idle" : Marshal.PtrToStringUni(namePtr, nameLen / 2),
                Cycles = (ulong)Marshal.ReadInt64(p, 24), Created = Marshal.ReadInt64(p, 32),
                KernelTime = Marshal.ReadInt64(p, 48), BasePriority = Marshal.ReadInt32(p, 72),
                Handles = Marshal.ReadInt32(p, 96), Session = Marshal.ReadInt32(p, 100),
                Faults = (uint)Marshal.ReadInt32(p, 128), WorkingSet = Marshal.ReadInt64(p, 144),
                Private = Marshal.ReadInt64(p, 200), ReadBytes = Marshal.ReadInt64(p, 232), WriteBytes = Marshal.ReadInt64(p, 240),
            };
            r.CpuTime = Marshal.ReadInt64(p, 40) + r.KernelTime;
            if (count >= 0 && off + ProcHeader + (long)count * ThreadSize <= cap)
                for (int i = 0; i < count; i++) r.Ctx += (uint)Marshal.ReadInt32(p, ProcHeader + i * ThreadSize + 64);

            var key = (r.Pid, r.Created);
            if (dt > 0 && last.TryGetValue(key, out var o))
            {
                long cpu = Math.Max(0, r.CpuTime - o.CpuTime);
                r.Cpu = cpu / 1e7 / dt / Math.Max(1, Native.CpuCount) * 100;
                r.KernelPct = cpu > 0 ? Math.Clamp((r.KernelTime - o.KernelTime) * 100.0 / cpu, 0, 100) : 0;
                r.Mcycles = r.Cycles >= o.Cycles ? (r.Cycles - o.Cycles) / 1e6 / dt : 0;
                r.CtxRate = r.Ctx >= o.Ctx ? (r.Ctx - o.Ctx) / dt : 0;
                r.ReadRate = Math.Max(0, r.ReadBytes - o.ReadBytes) / 1024.0 / dt;
                r.WriteRate = Math.Max(0, r.WriteBytes - o.WriteBytes) / 1024.0 / dt;
                r.FaultRate = r.Faults >= o.Faults ? (r.Faults - o.Faults) / dt : 0;
            }
            if (r.Pid != 0) Query(r, key);
            now[key] = r;
            rows.Add(r);
            if (next == 0) break;
            off += next;
        }
        foreach (var dead in known.Keys.Where(k => !now.ContainsKey(k)).ToList()) known.Remove(dead);
        last = now;
        return rows;
    }

    private void Query(ProcRow r, (int, long) key)
    {
        var h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, r.Pid);
        if (h == IntPtr.Zero) { if (known.TryGetValue(key, out var k0)) r.Info = k0; return; }
        try
        {
            if (Native.GetProcessAffinityMask(h, out var pm, out _)) r.Affinity = (ulong)pm;
            if (Native.GetProcessPriorityBoost(h, out bool off)) r.Boost = off ? "OFF" : "ON";
            r.MemPriority = Read(h, PagePriorityClass);
            r.IoPriority = Read(h, IoPriorityClass);
            r.GpuPriority = Read(h, GpuPriorityClass);
            if (r.GpuPriority < 0) r.GpuPriority = Get(r.Pid, GpuPriorityClass);
            if (r.GpuPriority < 0 && gpuSetHere.TryGetValue(r.Pid, out int set)) { r.GpuPriority = set; r.GpuAssumed = true; }
            if (!known.TryGetValue(key, out var info)) known[key] = info = ReadStatic(h);
            r.Info = info;
        }
        finally { Native.CloseHandle(h); }
    }

    public int Get(int pid, int cls)
    {
        var rights = cls == GpuPriorityClass
            ? new uint[] { QueryInformation, QueryInformation | SetInformation, 0x1FFFFF }
            : new uint[] { QueryInformation, Native.PROCESS_QUERY_LIMITED_INFORMATION };
        foreach (var access in rights)
        {
            var h = Native.OpenProcess(access, false, pid);
            if (h == IntPtr.Zero) continue;
            try
            {
                if (cls != GpuPriorityClass) { int v = Read(h, cls); if (v >= 0) return v; continue; }
                LastGpuStatus = D3DKMTGetProcessSchedulingPriorityClass(h, out int gpu);
                if (LastGpuStatus == 0) return gpu;
                if (!gpuLogged) { gpuLogged = true; Log.Write($"GPU priority read, pid {pid}, access 0x{access:X}: NTSTATUS 0x{LastGpuStatus:X8}"); }
            }
            finally { Native.CloseHandle(h); }
        }
        return -1;
    }

    private static int Write(IntPtr h, int cls, int value) =>
        cls == GpuPriorityClass ? D3DKMTSetProcessSchedulingPriorityClass(h, value) : NtSetInformationProcess(h, cls, ref value, 4);

    private static int Read(IntPtr h, int cls)
    {
        if (cls == GpuPriorityClass) return D3DKMTGetProcessSchedulingPriorityClass(h, out int gpu) == 0 ? gpu : -1;
        IntPtr b = Marshal.AllocHGlobal(4);
        try { return NtQueryInformationProcess(h, cls, b, 4, out _) == 0 ? Marshal.ReadInt32(b) : -1; }
        finally { Marshal.FreeHGlobal(b); }
    }

    private static StaticInfo ReadStatic(IntPtr h)
    {
        var s = new StaticInfo();
        try
        {
            var sb = new StringBuilder(1024); uint n = 1024;
            if (Native.QueryFullProcessImageNameW(h, 0, sb, ref n)) s.Path = sb.ToString();
            if (s.Path.Length > 0 && File.Exists(s.Path)) s.Description = FileVersionInfo.GetVersionInfo(s.Path).FileDescription ?? "";

            const int size = 0x10000;
            IntPtr b = Marshal.AllocHGlobal(size);
            try
            {
                if (NtQueryInformationProcess(h, 60, b, size, out _) == 0)
                    s.CommandLine = Marshal.PtrToStringUni(Marshal.ReadIntPtr(b, 8), (ushort)Marshal.ReadInt16(b) / 2);
            }
            finally { Marshal.FreeHGlobal(b); }

            if (OpenProcessToken(h, 0x0008, out var token))
            {
                try
                {
                    if (GetTokenInformation(token, 20, out int elevated, 4, out _)) s.Elevated = elevated != 0 ? "Yes" : "No";
                    using var id = new WindowsIdentity(token);
                    s.User = id.Name;
                }
                finally { Native.CloseHandle(token); }
            }
        }
        catch (Exception ex) { Log.Write("Process details: " + ex.Message); }
        return s;
    }

    public string SetPriority(int pid, int cls, int value)
    {
        var h = Native.OpenProcess(SetInformation | Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return "Cannot open the process.";
        try
        {
            int old = Read(h, cls);
            if (cls == GpuPriorityClass) Native.EnablePrivilege("SeIncreaseBasePriorityPrivilege");
            int status = Write(h, cls, value);
            if (status != 0) return $"Windows refused (NTSTATUS 0x{status:X8}).";
            if (cls == GpuPriorityClass)
            {
                if (old < 0) old = Get(pid, cls);
                if (old < 0) { old = gpuSetHere.TryGetValue(pid, out int prev) ? prev : 2; }
                gpuSetHere[pid] = value;
            }
            if (old >= 0) originals.TryAdd((pid, cls), old);
            return "";
        }
        finally { Native.CloseHandle(h); }
    }

    public void RestoreAll(int only = 0)
    {
        foreach (var (key, old) in originals.Where(k => only == 0 || k.Key.Pid == only).ToList())
        {
            var h = Native.OpenProcess(SetInformation | Native.PROCESS_QUERY_LIMITED_INFORMATION, false, key.Pid);
            if (h != IntPtr.Zero) { Write(h, key.Class, old); Native.CloseHandle(h); }
            originals.Remove(key);
            if (key.Class == GpuPriorityClass) gpuSetHere.Remove(key.Pid);
        }
    }

    public void Dispose()
    {
        if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
        buf = IntPtr.Zero;
    }
}
