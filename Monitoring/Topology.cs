using System.Runtime.InteropServices;

namespace ThreadScope;

internal static class Topology
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetLogicalProcessorInformationEx(int relationship, IntPtr buffer, ref uint length);

    public static readonly int[] Sibling = new int[256];
    public static readonly int[] Class = new int[256];
    public static readonly bool HasSmt, IsHybrid;

    static Topology()
    {
        Array.Fill(Sibling, -1);
        var classes = new HashSet<int>();
        try
        {
            uint len = 0;
            GetLogicalProcessorInformationEx(0, IntPtr.Zero, ref len);
            if (len == 0) return;
            IntPtr buf = Marshal.AllocHGlobal((int)len);
            try
            {
                if (!GetLogicalProcessorInformationEx(0, buf, ref len)) return;
                for (int off = 0; off < len;)
                {
                    int size = Marshal.ReadInt32(buf, off + 4);
                    if (size <= 0) break;
                    int cls = Marshal.ReadByte(buf, off + 9);
                    ulong mask = (ulong)Marshal.ReadInt64(buf, off + 32);
                    int group = Marshal.ReadInt16(buf, off + 40);
                    if (group == 0)
                    {
                        var cpus = Enumerable.Range(0, 64).Where(i => (mask >> i & 1) != 0).ToArray();
                        foreach (var c in cpus) Class[c] = cls;
                        classes.Add(cls);
                        if (cpus.Length >= 2) { Sibling[cpus[0]] = cpus[1]; Sibling[cpus[1]] = cpus[0]; HasSmt = true; }
                    }
                    off += size;
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch (Exception ex) { Log.Write("Topology: " + ex.Message); }
        IsHybrid = classes.Count > 1;
    }

    public static string TypeName(int cpu) => !IsHybrid ? "core" : Class[cpu] == Class.Max() ? "P" : "E";
}
