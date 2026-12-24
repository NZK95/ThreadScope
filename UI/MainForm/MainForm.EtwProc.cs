using System.Diagnostics;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed class EtwProcItem : ProcItem
{
    public double RunMs;
    public override string ToString() => RunMs > 0 ? $"{Name} ({Pid})  {RunMs:F0} ms" : $"{Name} ({Pid})";
}

internal sealed partial class MainForm
{
    private readonly ComboBox cbEtwProc = new();
    private ProcItem? etwPick;
    private int etwViewSerial;

    private void AddEtwProcPicker(FlowLayoutPanel bar)
    {
        cbEtwProc.DropDownStyle = ComboBoxStyle.DropDownList;
        cbEtwProc.Width = 300;
        cbEtwProc.DropDown += (_, _) => FillEtwProcs();
        cbEtwProc.SelectionChangeCommitted += (_, _) => OnEtwProcChosen();
        bar.Controls.Add(Lbl("Process"));
        bar.Controls.Add(cbEtwProc);
    }

    private void FillEtwProcs()
    {
        var list = new List<EtwProcItem>();
        if (etw != null)
        {
            var byPid = new Dictionary<int, double>();
            foreach (var (tid, st) in etw.Stats)
            {
                int pid = tid == 0 ? 0 : etw.PidOf(tid);
                if (pid > 0) byPid[pid] = byPid.GetValueOrDefault(pid) + st.RunUs.Take(etw.CpuCount).Sum() / 1000.0;
            }
            list.AddRange(byPid.Where(k => k.Value >= 1).OrderByDescending(k => k.Value)
                .Select(k => new EtwProcItem { Pid = k.Key, Name = etw.ProcName(k.Key), RunMs = k.Value }));
        }
        var have = list.Select(p => p.Pid).ToHashSet();
        var running = new List<EtwProcItem>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (p.Id == 0 || p.Id == Environment.ProcessId || have.Contains(p.Id)) continue;
                running.Add(new EtwProcItem { Pid = p.Id, Name = p.ProcessName + ".exe" });
            }
        }
        list.AddRange(running.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase));

        var current = etwPick ?? target;
        cbEtwProc.BeginUpdate();
        cbEtwProc.Items.Clear();
        foreach (var p in list) cbEtwProc.Items.Add(p);
        var hit = list.FirstOrDefault(p => p.Pid == current?.Pid);
        if (hit != null) cbEtwProc.SelectedItem = hit;
        cbEtwProc.EndUpdate();
    }

    private void OnEtwProcChosen()
    {
        if (cbEtwProc.SelectedItem is not ProcItem p) return;
        etwPick = p;
        if (etw == null) { status.Text = $"{p.Name}: press Record."; return; }
        SetEtwTarget(p);
        RefreshInspectorProcs();
        ShowEtwView();
        SampleThreads();
    }

    private void SetEtwTarget(ProcItem? p)
    {
        etwTarget = p;
        etwTargetRows = new List<ThreadRow>();
        etwRoles.Clear();
        if (etw == null || p == null) return;

        if (target?.Pid == p.Pid) etwTargetRows = lastRows.ToList();
        else
        {
            using var rd = new ThreadReader(p.Pid, p.Name);
            etwTargetRows = rd.Sample(0);
        }
        var cur = etwTargetRows.ToDictionary(r => r.Tid, r => r.Role);
        foreach (var kv in Roles.RefineFromEtw(etw, p.Pid, cur)) etwRoles[kv.Key] = kv.Value;
    }

    private ProcItem? EtwProcToRecord()
    {
        if (etwPick == null) return target;
        var found = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(etwPick.Name));
        try
        {
            if (found.Length == 0) { etwPick = null; return target; }
            if (found.All(p => p.Id != etwPick.Pid)) etwPick = new ProcItem { Pid = found[0].Id, Name = etwPick.Name };
            return etwPick;
        }
        finally { foreach (var p in found) p.Dispose(); }
    }
}
