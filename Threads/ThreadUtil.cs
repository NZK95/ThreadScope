using System.Runtime.InteropServices;
using System.Text;

namespace ThreadScope;

internal static class ThreadUtil
{
    public static Dictionary<int, List<uint>> Snapshot(int onlyPid = -1)
    {
        var result = new Dictionary<int, List<uint>>();
        var snap = Native.CreateToolhelp32Snapshot(Native.TH32CS_SNAPTHREAD, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return result;
        try
        {
            uint size = (uint)Marshal.SizeOf<Native.THREADENTRY32>();
            var e = new Native.THREADENTRY32 { dwSize = size };
            if (!Native.Thread32First(snap, ref e)) return result;
            do
            {
                int pid = (int)e.th32OwnerProcessID;
                if (onlyPid < 0 || pid == onlyPid)
                {
                    if (!result.TryGetValue(pid, out var list)) result[pid] = list = new List<uint>();
                    list.Add(e.th32ThreadID);
                }
                e.dwSize = size;
            }
            while (Native.Thread32Next(snap, ref e));
        }
        finally { Native.CloseHandle(snap); }
        return result;
    }

    public static string? GetName(IntPtr hThread)
    {
        try
        {
            if (Native.GetThreadDescription(hThread, out var p) < 0 || p == IntPtr.Zero) return null;
            try
            {
                var s = Marshal.PtrToStringUni(p);
                return string.IsNullOrEmpty(s) ? null : s;
            }
            finally { Native.LocalFree(p); }
        }
        catch (EntryPointNotFoundException) { return null; }
    }

    public static StartInfo? GetStartInfo(IntPtr hThread, IntPtr hProcess, Dictionary<long, (string Name, string Path)> moduleCache)
    {
        if (Native.NtQueryInformationThread(hThread, 9, out IntPtr addr, IntPtr.Size, IntPtr.Zero) != 0 || addr == IntPtr.Zero)
            return null;
        long a = addr.ToInt64();
        if (hProcess == IntPtr.Zero) return new StartInfo($"0x{a:X}", (ulong)a, 0, "", "");
        var len = (UIntPtr)(uint)Marshal.SizeOf<Native.MEMORY_BASIC_INFORMATION>();
        if (Native.VirtualQueryEx(hProcess, addr, out var mbi, len) == UIntPtr.Zero)
            return new StartInfo($"0x{a:X}", (ulong)a, 0, "", "");
        long moduleBase = mbi.AllocationBase.ToInt64();
        if (!moduleCache.TryGetValue(moduleBase, out var module))
        {
            var sb = new StringBuilder(1024);
            uint n = Native.GetMappedFileName(hProcess, addr, sb, (uint)sb.Capacity);
            string dos = n > 0 ? PathUtil.DeviceToDos(sb.ToString()) : "";
            module = (dos.Length > 0 ? Path.GetFileName(dos) : "", dos);
            moduleCache[moduleBase] = module;
        }
        string text = module.Name.Length > 0 ? $"{module.Name}+0x{a - moduleBase:X}" : $"0x{a:X}";
        return new StartInfo(text, (ulong)a, (ulong)moduleBase, module.Path, module.Name);
    }

    public static ulong ReadAffinity(IntPtr h)
    {
        IntPtr buf = Marshal.AllocHGlobal(48);
        try
        {
            if (Native.NtQueryInformationThreadBuf(h, 0, buf, 48, IntPtr.Zero) != 0) return 0;
            return (ulong)Marshal.ReadInt64(buf, 32);
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    public static string ReadBoost(IntPtr h) =>
        Native.GetThreadPriorityBoost(h, out bool disabled) ? (disabled ? "OFF" : "ON") : "";

    public static int ReadUInt(IntPtr h, int infoClass)
    {
        IntPtr buf = Marshal.AllocHGlobal(4);
        try { return Native.NtQueryInformationThreadBuf(h, infoClass, buf, 4, IntPtr.Zero) == 0 ? Marshal.ReadInt32(buf) : -1; }
        finally { Marshal.FreeHGlobal(buf); }
    }

    public static string ModuleOf(string start)
    {
        int i = start.IndexOf("+0x", StringComparison.Ordinal);
        return i > 0 ? start.Substring(0, i) : "";
    }

    public static IntPtr OpenProc(int pid)
    {
        var h = Native.OpenProcess(Native.PROCESS_QUERY_INFORMATION | Native.PROCESS_VM_READ, false, pid);
        if (h == IntPtr.Zero) h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        return h;
    }

    public static IntPtr OpenThr(uint tid)
    {
        var h = Native.OpenThread(Native.THREAD_QUERY_INFORMATION, false, tid);
        if (h == IntPtr.Zero) h = Native.OpenThread(Native.THREAD_QUERY_LIMITED_INFORMATION, false, tid);
        return h;
    }

    public static string ProcessName(int pid)
    {
        if (pid == 0) return "Idle";
        if (pid == 4) return "System";
        try { return System.Diagnostics.Process.GetProcessById(pid).ProcessName + ".exe"; }
        catch { return "?"; }
    }
}
