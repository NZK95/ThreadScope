using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace ThreadScope;

internal sealed class ModuleMap
{
    public sealed record Mod(ulong Base, ulong Size, string Path, string Name);

    private readonly List<Mod> mods = new();

    public int Count => mods.Count;

    public Mod? Find(ulong addr)
    {
        int lo = 0, hi = mods.Count - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            var m = mods[mid];
            if (addr < m.Base) hi = mid - 1;
            else if (addr >= m.Base + m.Size) lo = mid + 1;
            else return m;
        }
        return null;
    }

    public static ModuleMap ForProcess(int pid)
    {
        var map = new ModuleMap();
        var h = ThreadUtil.OpenProc(pid);
        if (h == IntPtr.Zero) return map;
        try
        {
            var arr = new IntPtr[2048];
            if (!Native.EnumProcessModulesEx(h, arr, arr.Length * IntPtr.Size, out int needed, 3)) return map;
            int n = Math.Min(arr.Length, needed / IntPtr.Size);
            for (int i = 0; i < n; i++)
            {
                if (!Native.GetModuleInformation(h, arr[i], out var mi, Marshal.SizeOf<Native.MODULEINFO>())) continue;
                var sb = new StringBuilder(1024);
                if (Native.GetModuleFileNameExW(h, arr[i], sb, sb.Capacity) == 0) continue;
                map.mods.Add(new Mod((ulong)mi.BaseOfDll.ToInt64(), mi.SizeOfImage, sb.ToString(), System.IO.Path.GetFileName(sb.ToString())));
            }
        }
        finally { Native.CloseHandle(h); }
        map.mods.Sort((a, b) => a.Base.CompareTo(b.Base));
        return map;
    }

    public static ModuleMap ForKernel()
    {
        var map = new ModuleMap();
        var arr = new IntPtr[2048];
        if (!Native.EnumDeviceDrivers(arr, arr.Length * IntPtr.Size, out int needed)) return map;
        int n = Math.Min(arr.Length, needed / IntPtr.Size);
        for (int i = 0; i < n; i++)
        {
            var sb = new StringBuilder(512);
            if (Native.GetDeviceDriverFileNameW(arr[i], sb, (uint)sb.Capacity) == 0) continue;
            string path = PathUtil.DeviceToDos(sb.ToString());
            map.mods.Add(new Mod((ulong)arr[i].ToInt64(), ImageSize(path), path, System.IO.Path.GetFileName(path)));
        }
        map.mods.Sort((a, b) => a.Base.CompareTo(b.Base));
        return map;
    }

    internal static ulong ImageSize(string path)
    {
        try
        {
            using var f = File.OpenRead(path);
            var b = new byte[4096];
            int got = f.Read(b, 0, b.Length);
            if (got < 0x100) return 0x100000;
            int pe = BitConverter.ToInt32(b, 0x3C);
            if (pe <= 0 || pe + 0x54 > got) return 0x100000;
            return BitConverter.ToUInt32(b, pe + 0x50);
        }
        catch { return 0x100000; }
    }
}
