using System.Runtime.InteropServices;

namespace ThreadScope;

internal struct SysThread
{
    public uint Tid;
    public long KernelTime, UserTime, CreateTime;
    public ulong StartAddress, Win32Start;
    public int Priority, BasePriority;
    public uint Ctx, State, WaitReason;
}

internal static class SysInfo
{
    private const int ClassExtendedProcess = 57;
    private const int ProcHeader = 256;
    private const int ThreadSize = 136;
    private const int InfoLengthMismatch = unchecked((int)0xC0000004);

    private static IntPtr buf;
    private static int cap;
    private static bool broken;
    private static bool logged;

    public static bool Available => !broken;

    public static int LastProcessBase { get; private set; }

    public static string OffsetText(int p)
    {
        string n = p switch { 15 => "Time Critical", 2 => "Highest", 1 => "Above Normal", 0 => "Normal", -1 => "Below Normal", -2 => "Lowest", -15 => "Idle", _ => "" };
        string num = p > 0 ? "+" + p : p.ToString();
        return n.Length > 0 ? $"{n} ({num})" : num;
    }

    public static string ClassName(int b) => b switch
    {
        4 => "Idle", 5 or 6 => "Below Normal", 7 or 8 or 9 => "Normal", 10 or 11 or 12 => "Above Normal",
        13 or 14 or 15 => "High", >= 16 => "Realtime", _ => b > 0 ? "Base " + b : "",
    };

    public static string StateName(uint s) => s switch
    {
        0 => "Init", 1 => "Ready", 2 => "Running", 3 => "Standby", 4 => "Terminated", 5 => "Waiting",
        6 => "Transition", 7 => "DeferredReady", _ => s.ToString(),
    };

    public static Dictionary<uint, SysThread>? ThreadsOf(int pid)
    {
        if (broken) return null;
        try
        {
            if (!Query(out int used)) return null;
            long off = 0;
            while (off + ProcHeader <= used)
            {
                IntPtr p = buf + (int)off;
                uint next = (uint)Marshal.ReadInt32(p, 0);
                int count = Marshal.ReadInt32(p, 4);
                long id = Marshal.ReadInt64(p, 80);
                if (id == pid)
                {
                    LastProcessBase = Marshal.ReadInt32(p, 72);
                    return ParseThreads(p, count, pid, used - off);
                }
                if (next == 0) break;
                off += next;
            }
        }
        catch (Exception ex)
        {
            broken = true;
            Log.Write("SysInfo failed, context-switch columns disabled: " + ex.Message);
        }
        return null;
    }

    private static Dictionary<uint, SysThread>? ParseThreads(IntPtr proc, int count, int pid, long avail)
    {
        var map = new Dictionary<uint, SysThread>();
        if (count < 0 || count > 20000 || ProcHeader + (long)count * ThreadSize > avail) { Fail("thread count/size does not fit the buffer"); return null; }
        for (int i = 0; i < count; i++)
        {
            IntPtr t = proc + ProcHeader + i * ThreadSize;
            long owner = Marshal.ReadInt64(t, 40);
            if (owner != pid) { Fail($"thread #{i} reports owner {owner}, expected {pid}"); return null; }
            var s = new SysThread
            {
                KernelTime = Marshal.ReadInt64(t, 0),
                UserTime = Marshal.ReadInt64(t, 8),
                CreateTime = Marshal.ReadInt64(t, 16),
                StartAddress = (ulong)Marshal.ReadInt64(t, 32),
                Tid = (uint)Marshal.ReadInt64(t, 48),
                Priority = Marshal.ReadInt32(t, 56),
                BasePriority = Marshal.ReadInt32(t, 60),
                Ctx = (uint)Marshal.ReadInt32(t, 64),
                State = (uint)Marshal.ReadInt32(t, 68),
                WaitReason = (uint)Marshal.ReadInt32(t, 72),
                Win32Start = (ulong)Marshal.ReadInt64(t, 96),
            };
            map[s.Tid] = s;
        }
        if (!logged) { logged = true; Log.Write($"SysInfo: {count} threads of pid {pid} read, layout check passed"); }
        return map;
    }

    private static void Fail(string why)
    {
        broken = true;
        Log.Write("SysInfo layout check failed (" + why + "), context-switch columns disabled");
    }

    private static bool Query(out int used)
    {
        used = 0;
        if (buf == IntPtr.Zero) { cap = 4 << 20; buf = Marshal.AllocHGlobal(cap); }
        for (int attempt = 0; attempt < 4; attempt++)
        {
            int st = Native.NtQuerySystemInformation(ClassExtendedProcess, buf, cap, out int ret);
            if (st == 0) { used = ret > 0 && ret <= cap ? ret : cap; return true; }
            if (st != InfoLengthMismatch) { broken = true; Log.Write($"NtQuerySystemInformation status 0x{st:X8}"); return false; }
            Marshal.FreeHGlobal(buf);
            cap = Math.Max(cap * 2, ret + (256 << 10));
            buf = Marshal.AllocHGlobal(cap);
        }
        return false;
    }
}
