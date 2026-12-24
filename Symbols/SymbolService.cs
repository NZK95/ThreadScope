using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace ThreadScope;

internal sealed class SymbolService
{
    private const int NameMax = 512;
    private const int SymOffsetName = 84;
    private const int SymSize = 88;

    public bool Enabled { get; private set; }
    private string symbolPath = "";
    private readonly object gate = new();
    private readonly HashSet<int> inited = new();
    private readonly HashSet<(int, ulong)> loaded = new();
    private readonly ConcurrentDictionary<(int, ulong), string> cache = new();
    private readonly ConcurrentDictionary<(int, ulong), byte> pending = new();
    private readonly BlockingCollection<(int Pid, ulong Addr, ulong Base, string Path, string Name)> queue = new();
    private Thread? worker;
    private bool loggedDbg;
    private int failLogged;
    private int loadLogged;
    public string LastResult = "";

    public event Action<string>? Problem;
    private bool problemRaised;
    private int sysOk, sysFail;

    private static bool IsWindowsModule(string path) =>
        path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase);

    private void Raise(string text)
    {
        if (problemRaised) return;
        problemRaised = true;
        Log.Write("Symbols problem: " + text);
        try { Problem?.Invoke(text); } catch { }
    }

    private static bool HasSymSrv(string dbghelp) =>
        File.Exists(dbghelp) && File.Exists(Path.Combine(Path.GetDirectoryName(dbghelp)!, "symsrv.dll"));

    public static string? FindDbgHelp()
    {
        var dirs = new List<string> { AppContext.BaseDirectory };
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows Kits\Installed Roots")
                          ?? Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Microsoft\Windows Kits\Installed Roots");
            if (k != null)
            {
                foreach (var name in new[] { "WindowsDebuggersRoot10", "WindowsDebuggersRoot81", "KitsRoot10" })
                    if (k.GetValue(name) is string root && root.Length > 0)
                    {
                        dirs.Add(Path.Combine(root, "x64"));
                        dirs.Add(Path.Combine(root, "Debuggers", "x64"));
                    }
            }
        }
        catch { }
        foreach (var pf in new[] { Environment.GetEnvironmentVariable("ProgramFiles(x86)"), Environment.GetEnvironmentVariable("ProgramFiles") })
        {
            if (string.IsNullOrEmpty(pf)) continue;
            foreach (var kit in new[] { "10", "11", "8.1" })
                dirs.Add(Path.Combine(pf, "Windows Kits", kit, "Debuggers", "x64"));
            dirs.Add(Path.Combine(pf, "Debugging Tools for Windows (x64)"));
            try
            {
                var store = Path.Combine(pf, "WindowsApps");
                if (Directory.Exists(store))
                    foreach (var d in Directory.GetDirectories(store, "Microsoft.WinDbg*").OrderByDescending(x => x))
                        dirs.Add(Path.Combine(d, "amd64"));
            }
            catch { }
        }
        foreach (var d in dirs)
        {
            try
            {
                var c = Path.Combine(d, "dbghelp.dll");
                if (HasSymSrv(c)) return c;
            }
            catch { }
        }
        return null;
    }

    public void Configure(bool enabled, string dbghelpPath, string symPath)
    {
        symbolPath = symPath;
        problemRaised = false; sysOk = sysFail = 0;
        if (dbghelpPath.Length > 0 && File.Exists(dbghelpPath)) Dbg.CustomPath = dbghelpPath;
        Enabled = enabled;
        if (enabled)
        {
            if (Dbg.CustomPath == null)
                Raise("dbghelp.dll with symsrv.dll was not found in the standard places (Windows SDK \"Debugging Tools for Windows\", WinDbg). Function names need both files.");
            else if (!HasSymSrv(Dbg.CustomPath))
                Raise("symsrv.dll is missing next to " + Dbg.CustomPath + ", so symbols cannot be downloaded.");
            else
            {
                Dbg.PreloadSymSrv();
                if (Dbg.Problem.Length > 0) Raise(Dbg.Problem);
            }
            cache.Clear(); pending.Clear(); failLogged = 0;
        }
        if (enabled && worker == null)
        {
            worker = new Thread(Work) { IsBackground = true, Name = "Symbols" };
            worker.Start();
        }
    }

    public string? TryGet(ThreadRow r)
    {
        if (!Enabled || r.StartAddress == 0 || r.ModuleBase == 0 || r.ModulePath.Length == 0) return null;
        var key = (r.Pid, r.StartAddress);
        if (cache.TryGetValue(key, out var v)) return v;
        if (pending.TryAdd(key, 0)) queue.Add((r.Pid, r.StartAddress, r.ModuleBase, r.ModulePath, r.Module));
        return null;
    }

    private void Work()
    {
        foreach (var it in queue.GetConsumingEnumerable())
        {
            var key = (it.Pid, it.Addr);
            cache[key] = ResolveNow(it.Pid, it.Addr, it.Base, it.Path, it.Name);
            pending.TryRemove(key, out _);
        }
    }

    public string ResolveNow(int pid, ulong addr, ulong modBase, string modPath, string modName)
    {
        if (!Enabled || modBase == 0 || modPath.Length == 0) return "";
        lock (gate)
        {
            IntPtr buf = IntPtr.Zero;
            try
            {
                var h = new IntPtr(0x40000000 + pid);
                if (inited.Add(pid))
                {
                    Dbg.SymSetOptions(0x2 | 0x4 | 0x200 | 0x80000);
                    if (!Dbg.SymInitializeW(h, symbolPath, false)) Log.Write($"SymInitialize failed {Marshal.GetLastWin32Error()}");
                    else if (!loggedDbg)
                    {
                        loggedDbg = true;
                        try
                        {
                            foreach (System.Diagnostics.ProcessModule pm in System.Diagnostics.Process.GetCurrentProcess().Modules)
                                if (pm.ModuleName.Equals("dbghelp.dll", StringComparison.OrdinalIgnoreCase) || pm.ModuleName.Equals("symsrv.dll", StringComparison.OrdinalIgnoreCase))
                                    Log.Write($"Symbols: loaded {pm.FileName}");
                        }
                        catch { }
                        Log.Write($"Symbols: search path {symbolPath}");
                    }
                }
                if (loaded.Add((pid, modBase)))
                {
                    bool exists = File.Exists(modPath);
                    uint size = exists ? (uint)ModuleMap.ImageSize(modPath) : 0;
                    ulong rc = Dbg.SymLoadModuleExW(h, IntPtr.Zero, modPath, null, modBase, size, IntPtr.Zero, 0);
                    int lerr = Marshal.GetLastWin32Error();
                    if (loadLogged++ < 6) Log.Write($"Symbols: load {modPath} base=0x{modBase:X} size=0x{size:X} exists={exists} rc=0x{rc:X} error={lerr}");
                    if (rc == 0 && lerr != 0) Log.Write($"SymLoadModule {modPath} failed {lerr}");
                }
                buf = Marshal.AllocHGlobal(SymSize + NameMax * 2);
                for (int i = 0; i < SymSize + NameMax * 2; i++) Marshal.WriteByte(buf, i, 0);
                Marshal.WriteInt32(buf, 0, SymSize);
                Marshal.WriteInt32(buf, 80, NameMax);
                if (!Dbg.SymFromAddrW(h, addr, out ulong disp, buf))
                {
                    int err = Marshal.GetLastWin32Error();
                    LastResult = $"no symbol for {modName}+0x{addr - modBase:X} (error {err})";
                    if (failLogged++ < 20) Log.Write("Symbols: SymFromAddr " + LastResult);
                    if (IsWindowsModule(modPath) && ++sysFail >= 12 && sysOk == 0)
                        Raise($"Symbols could not be loaded for Windows modules ({LastResult}). Check the internet connection and the dbghelp.dll / symsrv.dll pair.");
                    return "";
                }
                int len = Marshal.ReadInt32(buf, 76);
                if (len <= 0 || len > NameMax) return "";
                string name = Marshal.PtrToStringUni(IntPtr.Add(buf, SymOffsetName), len) ?? "";
                if (name.Length == 0) return "";
                string okText = $"{modName}!{name}" + (disp > 0 ? $"+0x{disp:X}" : "");
                LastResult = okText;
                if (IsWindowsModule(modPath)) sysOk++;
                return okText;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                Log.Write("dbghelp unavailable: " + ex.Message);
                Enabled = false;
                Raise("dbghelp.dll could not be loaded: " + ex.Message);
                return "";
            }
            catch (Exception ex)
            {
                Log.Write("Symbol lookup failed: " + ex.Message);
                return "";
            }
            finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
        }
    }
}
