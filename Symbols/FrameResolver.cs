using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace ThreadScope;

internal sealed class FrameResolver
{
    private readonly Dictionary<int, ModuleMap> procMaps = new();
    private ModuleMap? kernel;
    private readonly SymbolService? sym;

    public FrameResolver(SymbolService? sym) { this.sym = sym; }

    public static bool IsKernel(ulong addr) => addr >= 0xFFFF800000000000UL;

    public string Format(int pid, ulong addr)
    {
        ModuleMap.Mod? m;
        int symPid;
        if (IsKernel(addr))
        {
            kernel ??= ModuleMap.ForKernel();
            m = kernel.Find(addr);
            symPid = 4;
        }
        else
        {
            if (!procMaps.TryGetValue(pid, out var map)) procMaps[pid] = map = ModuleMap.ForProcess(pid);
            m = map.Find(addr);
            symPid = pid;
        }
        if (m == null) return $"0x{addr:X}";
        if (sym != null && sym.Enabled)
        {
            string s = sym.ResolveNow(symPid, addr, m.Base, m.Path, m.Name);
            if (s.Length > 0) return s;
        }
        return $"{m.Name}+0x{addr - m.Base:X}";
    }
}
