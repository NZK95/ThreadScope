using System.Diagnostics;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed partial class MainForm
{
    private const int ProcessesTab = 5;
    private readonly ProcessTable procTable = new();
    private readonly BufferedListView lvProcs = new();
    private readonly ColumnSorter sortProcs = new();
    private readonly TextBox tbProcFilter = new();
    private readonly Dictionary<int, ListViewItem> procItems = new();

    private static readonly (string Title, int Width, bool Numeric, Func<ProcRow, string> Text)[] ProcColumns =
    {
        ("Name", 220, false, r => r.Name),
        ("PID", 64, true, r => r.Pid.ToString()),
        ("Parent PID", 90, true, r => r.Parent.ToString()),
        ("CPU %", 70, true, r => r.Cpu.ToString("F1")),
        ("Mcycles/s", 100, true, r => r.Mcycles.ToString("F0")),
        ("Private MB", 100, true, r => (r.Private / 1048576.0).ToString("F1")),
        ("Working set MB", 130, true, r => (r.WorkingSet / 1048576.0).ToString("F1")),
        ("Threads", 70, true, r => r.Threads.ToString()),
        ("Handles", 80, true, r => r.Handles.ToString()),
        ("Priority class", 120, false, r => r.Pid == 0 ? "" : SysInfo.ClassName(r.BasePriority)),
        ("Base priority", 100, true, r => r.BasePriority.ToString()),
        ("Affinity", 90, false, r => r.Affinity == 0 ? "" : AffinityText(r.Affinity)),
        ("Boost", 60, false, r => r.Boost),
        ("Memory priority", 130, false, r => MemPriorityText(r.MemPriority)),
        ("I/O priority", 110, false, r => IoPriorityText(r.IoPriority)),
        ("GPU priority", 120, false, r => GpuPriorityText(r.GpuPriority) + (r.GpuAssumed ? " set here" : "")),
        ("Ctx/s", 80, true, r => r.CtxRate.ToString("F0")),
        ("Kernel %", 80, true, r => r.KernelPct.ToString("F0")),
        ("CPU time", 100, false, r => TimeSpan.FromTicks(r.CpuTime).ToString(@"dd\.hh\:mm\:ss")),
        ("I/O read KB/s", 120, true, r => r.ReadRate.ToString("F1")),
        ("I/O write KB/s", 120, true, r => r.WriteRate.ToString("F1")),
        ("Page faults/s", 110, true, r => r.FaultRate.ToString("F0")),
        ("User", 180, false, r => r.Info.User),
        ("Elevated", 80, false, r => r.Info.Elevated),
        ("Session", 70, true, r => r.Session.ToString()),
        ("Started", 150, false, r => r.Created > 0 ? DateTime.FromFileTime(r.Created).ToString("yyyy-MM-dd HH:mm:ss") : ""),
        ("Description", 240, false, r => r.Info.Description),
        ("Path", 360, false, r => r.Info.Path),
        ("Command line", 360, false, r => r.Info.CommandLine),
    };

    private static string GpuPriorityText(int p) =>
        p < 0 || p > 5 ? "" : new[] { "Idle", "Below normal", "Normal", "Above normal", "High", "Realtime" }[p] + $" ({p})";

    private Panel BuildProcessesPage()
    {
        var page = new Panel();
        tbProcFilter.Width = 420;
        tbProcFilter.Margin = new Padding(2, 5, 2, 0);
        Cue.Set(tbProcFilter, "Search: name, PID, user, path, command line...");
        tbProcFilter.TextChanged += (_, _) => RebuildProcList();

        chkTree.Text = "Tree";
        chkTree.AutoSize = true;
        chkTree.Checked = settings.ProcessTree;
        chkTree.Margin = new Padding(12, 6, 4, 0);
        chkTree.CheckedChanged += (_, _) => RebuildProcList();

        procBar = Toolbar();
        procBar.Controls.Add(Lbl("Search"));
        procBar.Controls.Add(tbProcFilter);
        procBar.Controls.Add(chkTree);

        lvProcs.Dock = DockStyle.Fill;
        lvProcs.MultiSelect = false;
        SetColumns(lvProcs, sortProcs, ProcColumns.Select(c => (c.Title, c.Width, c.Numeric)).ToArray());
        HookSorting(lvProcs, sortProcs);
        lvProcs.ListViewItemSorter = procOrder;
        lvProcs.ColumnClick += (_, _) => RebuildProcList();
        lvProcs.DrawFirst = DrawProcName;
        lvProcs.SelectedIndexChanged += (_, _) => UpdateProcInfo();
        lvProcs.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left && MarkAt(e.Location) is { } m) SetCollapsed(m, !collapsed.Contains(m.Pid)); };
        sortProcs.Column = 3;
        sortProcs.Ascending = false;
        ShowSortArrow(lvProcs, sortProcs);
        lvProcs.HiddenNames.UnionWith(settings.HiddenProcessColumns.Split('|', StringSplitOptions.RemoveEmptyEntries));
        lvProcs.ApplyHidden();

        lvProcs.DoubleClick += (_, _) => { if (MarkAt(lvProcs.PointToClient(Cursor.Position)) == null) OpenThreadsOfSelected(); };
        lvProcs.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { OpenThreadsOfSelected(); e.Handled = true; }
            else if ((e.KeyCode == Keys.Left || e.KeyCode == Keys.Right) && chkTree.Checked && SelectedProc() is { HasChildren: true } r)
            {
                SetCollapsed(r, e.KeyCode == Keys.Left);
                e.Handled = true;
            }
        };
        lvProcs.ContextMenuStrip = BuildProcessMenu();

        page.Controls.Add(lvProcs);
        page.Controls.Add(procBar);
        return page;
    }

    private ProcRow? SelectedProc() => lvProcs.SelectedItems.Count > 0 ? lvProcs.SelectedItems[0].Tag as ProcRow : null;

    private ContextMenuStrip BuildProcessMenu()
    {
        var menu = new ContextMenuStrip();
        ToolStripMenuItem Item(string text, Action<ProcRow> act)
        {
            var mi = new ToolStripMenuItem(text);
            mi.Click += (_, _) => { var r = SelectedProc(); if (r != null && r.Pid > 0) act(r); };
            return mi;
        }
        void Done(ProcRow r, string error, string ok)
        {
            status.Text = error.Length > 0 ? $"{r.Name}: {error}" : $"{r.Name}: {ok}";
            SampleProcesses();
        }
        menu.Items.Add(Item("Show threads  (double-click)", r => OpenThreads(r)));
        menu.Items.Add(Item("Process settings (priority, boost, affinity)...", r =>
        {
            using var dlg = new ProcessEditor(procControl, procTable, r.Pid, r.Name, SampleProcesses);
            dlg.ShowDialog(this);
        }));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("Suspend", r => Done(r, procControl.Suspend(r.Pid), "suspended.")));
        menu.Items.Add(Item("Resume", r => Done(r, procControl.Resume(r.Pid), "resumed.")));
        menu.Items.Add(Item("Terminate", r =>
        {
            if (Msg.Show(this, $"Terminate {r.Name} ({r.Pid})? Unsaved data will be lost.", "Terminate process",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                Done(r, procControl.Terminate(r.Pid), "terminated.");
        }));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("Open file location", r => ShowInExplorer(r.Info.Path)));
        menu.Items.Add(Item("Copy path", r => Copy(r.Info.Path)));
        menu.Items.Add(Item("Copy command line", r => Copy(r.Info.CommandLine)));
        menu.Items.Add(Item("Copy PID", r => Copy(r.Pid.ToString())));
        return menu;
    }

    private static void Copy(string text)
    {
        if (text.Length == 0) return;
        try { Clipboard.SetText(text); } catch { }
    }

    private void OpenThreadsOfSelected()
    {
        var r = SelectedProc();
        if (r != null) OpenThreads(r);
    }

    private void OpenThreads(ProcRow r)
    {
        if (r.Pid <= 0) return;
        var item = cbProc.Items.Cast<ProcItem>().FirstOrDefault(i => i.Pid == r.Pid);
        if (item == null)
        {
            item = new ProcItem { Pid = r.Pid, Name = r.Name.Contains('.') ? r.Name : r.Name + ".exe" };
            cbProc.Items.Add(item);
        }
        cbProc.SelectedItem = item;
        ShowTab(0);
    }
}
