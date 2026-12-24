using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace ThreadScope;

internal static class Dbg
{
    public static string? CustomPath;
    public static bool Loaded;
    private static bool installed;

    public static void InstallResolver()
    {
        if (installed) return;
        installed = true;
        NativeLibrary.SetDllImportResolver(typeof(Dbg).Assembly, (name, asm, searchPath) =>
        {
            if (CustomPath != null && string.Equals(name, "dbghelp.dll", StringComparison.OrdinalIgnoreCase) && File.Exists(CustomPath))
            {
                try { Loaded = true; return NativeLibrary.Load(CustomPath); } catch (Exception ex) { Log.Write("dbghelp load failed: " + ex.Message); }
            }
            return IntPtr.Zero;
        });
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectoryW(string? path);

    private static bool preloaded;
    public static string Problem = "";

    public static void PreloadSymSrv()
    {
        if (preloaded || CustomPath == null) return;
        try
        {
            string dir = Path.GetDirectoryName(CustomPath) ?? "";
            if (dir.Length == 0) return;
            SetDllDirectoryW(dir);
            string ss = Path.Combine(dir, "symsrv.dll");
            if (File.Exists(ss))
            {
                if (NativeLibrary.TryLoad(ss, out _)) Log.Write("Symbols: preloaded " + ss);
                else { Problem = "symsrv.dll next to dbghelp.dll cannot be loaded (error " + Marshal.GetLastWin32Error() + "): wrong bitness or damaged copy"; Log.Write("Symbols: " + Problem); }
            }
            else { Problem = "symsrv.dll is missing in " + dir + " - copy it there together with dbghelp.dll"; Log.Write("Symbols: " + Problem); }
            preloaded = true;
        }
        catch (Exception ex) { Log.Write("Symbols: preload failed: " + ex.Message); }
    }

    [DllImport("dbghelp.dll", SetLastError = true)]
    public static extern uint SymSetOptions(uint options);

    [DllImport("dbghelp.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SymInitializeW(IntPtr process, string? searchPath, bool invade);

    [DllImport("dbghelp.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern ulong SymLoadModuleExW(IntPtr process, IntPtr file, string imageName, string? moduleName,
        ulong baseOfDll, uint dllSize, IntPtr data, uint flags);

    [DllImport("dbghelp.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SymFromAddrW(IntPtr process, ulong address, out ulong displacement, IntPtr symbol);
}
