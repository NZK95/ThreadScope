using System.Runtime.InteropServices;
using System.Text;

namespace ThreadScope;

internal sealed class ThreadRow
{
    public uint Tid;
    public int Pid;
    public string ProcName = "";
    public string Name = "";
    public string Start = "";
    public string Module = "";
    public string Role = "";
    public string RoleWhy = "";
    public string Tags = "";
    public ulong Cycles;
    public double CyclesPerSec;
    public int Priority;
    public int Ideal = -1;
    public ulong Affinity;
    public long Created;
    public int MemPriority = -1;
    public int IoPriority = -1;
    public string Boost = "";
    public ulong StartAddress;
    public ulong ModuleBase;
    public string ModulePath = "";
    public string Function = "";
    public string Detail = "";

    public bool HasSys;
    public string State = "";
    public string WaitReason = "";
    public uint CtxTotal;
    public double CtxPerSec;
    public int DynPriority;
    public int BasePriority;
    public double KernelPct;
    public ulong Win32Start;
    public int ProcClassBase;
    public string ProcClass = "";

    public double CyclesPerSwitch => CtxPerSec > 0 ? CyclesPerSec / CtxPerSec : 0;

    public ThreadRow Clone() => (ThreadRow)MemberwiseClone();

    public void SetStart(StartInfo? si)
    {
        if (si == null) return;
        Start = si.Value.Text;
        Module = ThreadUtil.ModuleOf(si.Value.Text);
        StartAddress = si.Value.Addr;
        ModuleBase = si.Value.ModBase;
        ModulePath = si.Value.ModPath;
    }
}
