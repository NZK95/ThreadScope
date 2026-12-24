using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed partial class MainForm
{
    private readonly ComboBox cbProc = new();
    private readonly CheckBox chkLive = new();
    private readonly TextBox tbFilter = new();
    private readonly ProcessControl procControl = new();
    private readonly Label lblProcInfo = new();
    private readonly LinkLabel lnkProcPath = new();
    private readonly Label lblProcTail = new();
    private readonly BufferedListView lvThreads = new();
    private readonly ColumnSorter sortThreads = new();
    private readonly Dictionary<uint, ListViewItem> threadItems = new();
    private readonly System.Windows.Forms.Timer liveTimer = new();
    private readonly Stopwatch sampleWatch = Stopwatch.StartNew();
    private readonly Dictionary<uint, (string Role, string Why)> etwRoles = new();
    private ThreadReader? reader;
    private ProcItem? target;
    private List<ThreadRow> lastRows = new();

    private FlowLayoutPanel actions = null!, targetBar = null!, infoRow = null!, procBar = null!;
    private Panel headerArea = null!;

    private void ArrangeHeader()
    {
        bool threads = tab == 0, processes = tab == ProcessesTab;
        var home = processes ? procBar : threads ? targetBar : null;
        if (home != null && actions.Parent != home)
        {
            home.Controls.Add(actions);
            if (processes) home.Controls.SetChildIndex(actions, 2);
        }
        targetBar.Visible = threads;
        infoRow.Visible = threads || processes;
        headerArea.Visible = threads || processes;
        UpdateProcInfo();
    }

    private Panel BuildTargetBar()
    {
        cbProc.Width = 340;
        cbProc.DropDownStyle = ComboBoxStyle.DropDown;
        cbProc.AutoCompleteMode = AutoCompleteMode.Append;
        cbProc.AutoCompleteSource = AutoCompleteSource.ListItems;
        cbProc.SelectedIndexChanged += (_, _) => OnProcessChosen();
        cbProc.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            string q = cbProc.Text.Trim();
            var hit = cbProc.Items.Cast<ProcItem>().FirstOrDefault(i => i.ToString().Equals(q, StringComparison.OrdinalIgnoreCase))
                      ?? cbProc.Items.Cast<ProcItem>().FirstOrDefault(i => i.ToString().Contains(q, StringComparison.OrdinalIgnoreCase));
            if (hit != null) { cbProc.SelectedItem = hit; OnProcessChosen(); }
            e.Handled = true; e.SuppressKeyPress = true;
        };

        var btnRefresh = new Button { Text = "Refresh", Width = 90, Height = 28 };
        btnRefresh.Click += (_, _) => { RefreshProcessList(false); if (tab == ProcessesTab) SampleProcesses(); };
        var btnProc = new Button { Text = "Process settings...", Width = 150, Height = 28 };
        btnProc.Click += (_, _) => OpenProcessEditor();
        var btnReset = new Button { Text = "Reset all", Width = 88, Height = 28 };
        btnReset.Click += (_, _) => ResetAll();
        chkLive.Text = "Live";
        chkLive.Checked = true;
        chkLive.AutoSize = true;
        chkLive.Margin = new Padding(18, 6, 4, 0);
        chkRestore.Text = "Restore on exit";
        chkRestore.Checked = settings.RestoreOnExit;
        chkRestore.AutoSize = true;
        chkRestore.Margin = new Padding(8, 6, 4, 0);

        actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        foreach (var ctl in new Control[] { btnRefresh, btnReset, chkLive, chkRestore }) actions.Controls.Add(ctl);
        targetBar = Toolbar();
        foreach (var ctl in new Control[] { Lbl("Target process"), cbProc, btnProc, actions }) targetBar.Controls.Add(ctl);

        infoRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 28, WrapContents = false, Padding = new Padding(8, 3, 0, 0) };
        foreach (var l in new[] { lblProcInfo, lnkProcPath, lblProcTail })
        {
            l.AutoSize = true;
            l.UseMnemonic = false;
            l.Margin = Padding.Empty;
            l.Tag = "muted";
            infoRow.Controls.Add(l);
        }
        lnkProcPath.LinkClicked += (_, _) => ShowInExplorer(lnkProcPath.Text);

        var area = new Panel { Dock = DockStyle.Top, AutoSize = true };
        area.Controls.Add(infoRow);
        area.Controls.Add(targetBar);
        headerArea = area;
        return area;
    }

    private Panel BuildThreadsPage()
    {
        var page = new Panel();

        Cue.Set(tbFilter, "Search: module, symbol, TID, name, role, priority, core...");
        tbFilter.Width = 460;
        tbFilter.Margin = new Padding(2, 5, 2, 0);
        tbFilter.TextChanged += (_, _) => SampleThreads();
        var bar = Toolbar();
        bar.Controls.Add(Lbl("Search"));
        bar.Controls.Add(tbFilter);

        lvThreads.Dock = DockStyle.Fill;
        SetColumns(lvThreads, sortThreads,
            ("TID", 64, true), ("Name", 160, false), ("Start (function, else module+offset)", 260, false), ("Role", 150, false),
            ("Process class", 106, false), ("Priority offset", 112, false), ("Total priority", 100, true), ("Actual priority", 100, true),
            ("Memory priority", 124, false), ("I/O priority", 112, false),
            ("Boost", 62, false), ("Ideal", 52, true), ("Affinity", 72, false),
            ("State", 78, false), ("Wait reason", 130, false),
            ("Cycles/s", 126, true), ("Cycles total", 150, true), ("Ctx/s", 72, true), ("Ctx total", 92, true),
            ("Cycles/switch", 110, true), ("Kernel %", 74, true), ("Cores (ETW)", 150, false), ("ETW", 280, false));
        HookSorting(lvThreads, sortThreads);
        sortThreads.ParenNum.Add(4);
        sortThreads.ParenNum.Add(5);
        sortThreads.ParenNum.Add(8);
        sortThreads.ParenNum.Add(9);
        sortThreads.PinFirst = it => it.Tag is ThreadRow tr && IsFav(tr);
        sortThreads.BlankLastColumn = 1;
        sortThreads.Column = 1;
        sortThreads.Ascending = true;
        ShowSortArrow(lvThreads, sortThreads);
        lvThreads.HiddenNames.UnionWith(settings.HiddenThreadColumns.Split('|', StringSplitOptions.RemoveEmptyEntries));
        lvThreads.ApplyHidden();

        var menu = new ContextMenuStrip();
        var miStart = new ToolStripMenuItem("Select all with the same start address");
        miStart.Click += (_, _) => SelectSimilar(r => r.Start.Length > 0 && r.Start == FirstSelected()?.Start);
        var miName = new ToolStripMenuItem("Select all with the same name (ignoring numbers)");
        miName.Click += (_, _) =>
        {
            string key = BaseName(FirstSelected()?.Name ?? "");
            SelectSimilar(r => key.Length > 0 && BaseName(r.Name) == key);
        };
        var miCopy = new ToolStripMenuItem("Copy TID");
        miCopy.Click += (_, _) =>
        {
            var r = FirstSelected();
            if (r != null) { try { Clipboard.SetText(r.Tid.ToString()); } catch { } }
        };
        var miEdit = new ToolStripMenuItem("Edit thread...  (double-click)");
        miEdit.Click += (_, _) => OpenThreadEditor();
        var miSusp = new ToolStripMenuItem("Suspend thread");
        miSusp.Click += (_, _) => ThreadAction(control.Suspend, "Suspended");
        var miRes = new ToolStripMenuItem("Resume thread");
        miRes.Click += (_, _) => ThreadAction(control.Resume, "Resumed");
        var miKill = new ToolStripMenuItem("Terminate thread");
        miKill.Click += (_, _) =>
        {
            var n = SelectedRows().Count;
            if (n > 0 && Msg.Show(this, $"Terminate {n} thread(s)? This cannot be undone and can crash the process.", "Terminate thread",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes) ThreadAction(control.Terminate, "Terminated");
        };
        var miStar = new ToolStripMenuItem("Star / unstar thread  (Space)");
        miStar.Click += (_, _) => ToggleStar();
        var miRename = new ToolStripMenuItem("Name this thread...  (F2)");
        miRename.Click += (_, _) => RenameThread();
        var miProc = new ToolStripMenuItem("Process settings...");
        miProc.Click += (_, _) => OpenProcessEditor();
        var miInspect = new ToolStripMenuItem("Inspect this thread (needs an ETW recording)");
        miInspect.Click += (_, _) => { var r = FirstSelected(); if (r != null) InspectThread(r.Tid, r.Pid); };
        menu.Items.Add(miStar);
        menu.Items.Add(miRename);
        menu.Items.Add(miEdit);
        menu.Items.Add(miSusp);
        menu.Items.Add(miRes);
        menu.Items.Add(miKill);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(miProc);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(miInspect);
        menu.Items.Add(miStart);
        menu.Items.Add(miName);
        menu.Items.Add(miCopy);
        lvThreads.ContextMenuStrip = menu;
        lvThreads.DoubleClick += (_, _) => OpenThreadEditor();
        lvThreads.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Space) { ToggleStar(); e.Handled = true; }
            else if (e.KeyCode == Keys.F2) { RenameThread(); e.Handled = true; }
        };


        page.Controls.Add(lvThreads);
        page.Controls.Add(bar);
        return page;
    }

    private Dictionary<uint, int> favOrdinal = new();

    private void RebuildFavOrdinals(List<ThreadRow> rows)
    {
        var map = new Dictionary<uint, int>();
        foreach (var grp in rows.GroupBy(r => r.Start.Length > 0 ? r.Start : r.Name))
        {
            int i = 0;
            foreach (var r in grp.OrderBy(x => x.Tid)) map[r.Tid] = i++;
        }
        favOrdinal = map;
    }

    private string FavKey(ThreadRow r)
    {
        string id = r.Start.Length > 0 ? r.Start : r.Name;
        if (id.Length == 0) return "";
        favOrdinal.TryGetValue(r.Tid, out int n);
        return r.ProcName + "|" + id + "#" + n;
    }

    private string NoteOf(ThreadRow r)
    {
        string k = FavKey(r);
        return k.Length > 0 && settings.Notes.TryGetValue(k, out var n) ? n : "";
    }

    private string DisplayName(ThreadRow r)
    {
        string n = NoteOf(r);
        if (n.Length == 0) return r.Name;
        return r.Name.Length > 0 ? $"{n}  [{r.Name}]" : n;
    }

    private void RenameThread()
    {
        var rows = SelectedRows();
        if (rows.Count != 1) { status.Text = "Select one thread to give it a name."; return; }
        var r = rows[0];
        string k = FavKey(r);
        if (k.Length == 0) { status.Text = "This thread has neither a start address nor a name, so a note cannot be remembered for it."; return; }
        using var dlg = new PromptForm("Thread name", $"Your own name for thread {r.Tid} (empty removes it). Kept between runs, like the star.", NoteOf(r), settings.Dark);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string text = dlg.Value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        if (text.Length == 0) settings.Notes.Remove(k); else settings.Notes[k] = text;
        settings.Save();
        status.Text = text.Length == 0 ? "Name removed." : "Name saved.";
        SampleThreads();
    }

    private bool IsFav(ThreadRow r)
    {
        string k = FavKey(r);
        if (k.Length == 0) return false;
        if (settings.Favorites.Contains(k)) return true;
        return k.EndsWith("#0", StringComparison.Ordinal) && settings.Favorites.Contains(k.Substring(0, k.Length - 2));
    }

    private void ToggleStar()
    {
        var rows = SelectedRows();
        if (rows.Count == 0) return;
        bool add = !rows.All(IsFav);
        int skipped = 0;
        foreach (var r in rows)
        {
            string k = FavKey(r);
            if (k.Length == 0) { skipped++; continue; }
            if (add) settings.Favorites.Add(k);
            else { settings.Favorites.Remove(k); if (k.EndsWith("#0", StringComparison.Ordinal)) settings.Favorites.Remove(k.Substring(0, k.Length - 2)); }
        }
        settings.Save();
        status.Text = skipped > 0 ? $"{skipped} thread(s) have neither a start address nor a name and cannot be starred." : (add ? "Starred." : "Unstarred.");
        SampleThreads();
    }

    private void OpenThreadEditor()
    {
        var rows = SelectedRows();
        if (rows.Count == 0) return;
        using var dlg = new ThreadEditor(control, rows, tid => lastRows.FirstOrDefault(r => r.Tid == tid), () => { SampleThreads(); RefreshRules(); });
        dlg.ShowDialog(this);
    }

    private void ThreadAction(Func<ThreadRow, string> f, string verb)
    {
        var rows = SelectedRows();
        var errors = rows.Select(f).Where(e => e.Length > 0).ToList();
        status.Text = errors.Count == 0 ? $"{verb} {rows.Count} thread(s)." : errors[0];
        SampleThreads();
    }

    private void OpenProcessEditor()
    {
        if (target == null) { status.Text = "Pick a process first."; return; }
        using var dlg = new ProcessEditor(procControl, procTable, target.Pid, target.Name, () => SampleThreads());
        dlg.ShowDialog(this);
    }

    private void UpdateProcInfo()
    {
        var row = tab == ProcessesTab ? SelectedProc() : null;
        var subject = tab != ProcessesTab ? target : row is { Pid: > 0 } ? new ProcItem { Pid = row.Pid, Name = row.Name } : null;
        if (subject == null) { lblProcInfo.Text = lnkProcPath.Text = lblProcTail.Text = ""; return; }
        var i = ProcessControl.Query(subject.Pid);
        if (i == null)
        {
            lblProcInfo.Text = $"{subject.Name} ({subject.Pid}): cannot read process info";
            lnkProcPath.Text = lblProcTail.Text = "";
            return;
        }
        string cls = i.ClassIndex >= 0 ? $"{ProcessControl.ClassNames[i.ClassIndex]} ({ProcessControl.ClassBases[i.ClassIndex]})" : "?";
        lblProcInfo.Text = $"{subject.Name}  pid {i.Pid}  |  class {cls}  |  boost {(i.HasBoost ? (i.BoostDisabled ? "OFF" : "ON") : "?")}  |  affinity {AffinityText(i.Affinity)}  |  " +
                           $"{i.Threads} threads  |  {i.WorkingSet / 1048576.0:F0} MB" + (i.Path.Length > 0 ? "  |  " : "");
        lnkProcPath.Text = i.Path;
        lblProcTail.Text = procControl.IsChanged(i.Pid) ? "  |  changed here" : "";
    }

    private void ShowInExplorer(string path)
    {
        if (path.Length == 0) return;
        try
        {
            if (!File.Exists(path)) { status.Text = "File not found: " + path; return; }
            Process.Start("explorer.exe", $"/select,\"{path}\"")?.Dispose();
        }
        catch (Exception ex) { status.Text = "Cannot open Explorer: " + ex.Message; }
    }

    private static string BaseName(string name) => name.TrimEnd(' ', '0', '1', '2', '3', '4', '5', '6', '7', '8', '9', '_', '-', '#');

    private ThreadRow? FirstSelected() =>
        lvThreads.SelectedItems.Count > 0 ? lvThreads.SelectedItems[0].Tag as ThreadRow : null;

    private void SelectSimilar(Func<ThreadRow, bool> match)
    {
        foreach (var it in threadItems.Values)
            if (it.Tag is ThreadRow r) it.Selected = match(r);
    }

    private void RefreshProcessList(bool autoPick)
    {
        int keep = target?.Pid ?? -1;
        var items = new List<ProcItem>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (p.Id == 0 || p.Id == Environment.ProcessId) continue;
                items.Add(new ProcItem { Pid = p.Id, Name = p.ProcessName + ".exe" });
            }
        }
        items.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

        cbProc.Items.Clear();
        foreach (var i in items) cbProc.Items.Add(i);

        ProcItem? pick = items.FirstOrDefault(i => i.Pid == keep);
        if (pick == null && autoPick)
        {
            pick = items.FirstOrDefault(i => i.Name.Equals(settings.LastProcess, StringComparison.OrdinalIgnoreCase));
        }
        if (pick != null) cbProc.SelectedItem = pick;
        status.Text = pick == null && autoPick
            ? $"{items.Count} processes. Choose a process, or press \"Refresh\" on the Threads tab."
            : $"{items.Count} processes.";
    }

    private void OnProcessChosen()
    {
        if (cbProc.SelectedItem is not ProcItem item) return;
        reader?.Dispose();
        reader = new ThreadReader(item.Pid, item.Name);
        target = item;
        threadItems.Clear();
        lvThreads.Items.Clear();
        lvThreads.ResetContentWidths();
        etwRoles.Clear();
        sampleWatch.Restart();
        SampleThreads();
    }

    private static string AffinityText(ulong mask)
    {
        if (mask == 0) return "?";
        int n = Math.Min(Native.CpuCount, 63);
        ulong all = (1UL << n) - 1;
        if (mask == all) return "All cores";
        var parts = new List<string>();
        for (int i = 0; i < 64; i++)
        {
            if ((mask >> i & 1) == 0) continue;
            int j = i;
            while (j + 1 < 64 && (mask >> (j + 1) & 1) != 0) j++;
            parts.Add(j - i >= 2 ? $"{i}-{j}" : j - i == 1 ? $"{i},{j}" : i.ToString());
            i = j;
        }
        return "Cores " + string.Join(",", parts);
    }

    private string RoleOf(ThreadRow r) => etwRoles.TryGetValue(r.Tid, out var er) ? er.Role : r.Role;

    private string RoleWhy(ThreadRow r) => etwRoles.TryGetValue(r.Tid, out var er) ? er.Why : r.RoleWhy;

    private static string MemPriorityText(int p) => p < 0 ? "" : p switch
    {
        1 => "Very low", 2 => "Low", 3 => "Medium", 4 => "Below normal", 5 => "Normal", _ => "Level",
    } + $" ({p})";

    private static string IoPriorityText(int p) => p < 0 ? "" : p switch
    {
        0 => "Very low", 1 => "Low", 2 => "Normal", 3 => "High", 4 => "Critical", _ => "Level",
    } + $" ({p})";

    private string[] ThreadCols(ThreadRow r)
    {
        r.Function = sym.TryGet(r) ?? r.Function;
        string start = r.Function.Length > 0 ? r.Function : r.Start;
        string tag = target != null ? EtwTag(r.Tid, target.Pid) : "";
        string cores = target != null ? EtwCores(r.Tid, target.Pid) : "";
        var inv = CultureInfo.InvariantCulture;
        return new[]
        {
            r.Tid.ToString(), (IsFav(r) ? "\u2605 " : "") + DisplayName(r), start, RoleOf(r), r.ProcClass, SysInfo.OffsetText(r.Priority),
            r.HasSys ? r.BasePriority.ToString() : "", r.HasSys ? r.DynPriority.ToString() : "",
            MemPriorityText(r.MemPriority), IoPriorityText(r.IoPriority), r.Boost,
            r.Ideal >= 0 ? r.Ideal.ToString() : "", AffinityText(r.Affinity),
            r.State, r.WaitReason,
            ((long)r.CyclesPerSec).ToString("N0", inv), r.Cycles.ToString("N0", inv),
            r.HasSys ? r.CtxPerSec.ToString("F0", inv) : "", r.HasSys ? r.CtxTotal.ToString("N0", inv) : "",
            r.CyclesPerSwitch > 0 ? ((long)r.CyclesPerSwitch).ToString("N0", inv) : "",
            r.HasSys ? r.KernelPct.ToString("F0", inv) : "", cores, tag,
        };
    }

    private bool PassesFilter(string[] cols)
    {
        string f = tbFilter.Text.Trim();
        if (f.Length == 0) return true;
        foreach (var word in f.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (!cols.Any(c => c.Contains(word, StringComparison.OrdinalIgnoreCase))) return false;
        return true;
    }

    private static Color RowColor(ThreadRow r, string role)
    {
        if (role.StartsWith("Anti-cheat", StringComparison.OrdinalIgnoreCase)) return Theme.Overlay;
        if (role.StartsWith("Main", StringComparison.OrdinalIgnoreCase)) return Theme.MainThread;
        if (r.HasSys)
        {
            if (r.DynPriority >= 1 && r.DynPriority <= 3) return Theme.LowPrio;
            if (r.DynPriority >= 14) return Theme.HighPrio;
        }
        return Theme.Window;
    }

    private void PaintRow(ListViewItem it, ThreadRow r)
    {
        bool on = settings.RowColors;
        var back = on ? RowColor(r, RoleOf(r)) : Theme.Window;
        if (it.BackColor != back) it.BackColor = back;
        var fore = on && control.IsChanged(r.Tid) ? Color.FromArgb(255, 196, 80) : lvThreads.ForeColor;
        if (it.ForeColor != fore) it.ForeColor = fore;
    }

    private void SampleThreads()
    {
        if (reader == null || target == null) return;
        double dt = sampleWatch.Elapsed.TotalSeconds;
        sampleWatch.Restart();
        var rows = reader.Sample(dt);
        lastRows = rows;
        RebuildFavOrdinals(rows);
        UpdateProcInfo();

        lvThreads.BeginUpdate();
        try
        {
            var seen = new HashSet<uint>();
            foreach (var r in rows)
            {
                var cols = ThreadCols(r);
                if (!PassesFilter(cols)) continue;
                seen.Add(r.Tid);
                if (threadItems.TryGetValue(r.Tid, out var it))
                {
                    for (int i = 0; i < cols.Length && i < it.SubItems.Count; i++)
                        if (it.SubItems[i].Text != cols[i]) { it.SubItems[i].Text = cols[i]; lvThreads.Note(i, cols[i]); }
                    it.Tag = r;
                }
                else
                {
                    it = new ListViewItem(cols) { Tag = r };
                    for (int i = 0; i < cols.Length; i++) lvThreads.Note(i, cols[i]);
                    threadItems[r.Tid] = it;
                    lvThreads.Items.Add(it);
                }
                PaintRow(it, r);
            }
            foreach (var dead in threadItems.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                lvThreads.Items.Remove(threadItems[dead]);
                threadItems.Remove(dead);
            }
            lvThreads.Sort();
            lvThreads.ApplyContentWidths();
        }
        finally { lvThreads.EndUpdate(); }

        if (tab == 0)
            status.Text = rows.Count == 0
                ? $"{target.Name}: no threads (process exited?)"
                : $"{target.Name}  pid {target.Pid}  |  {rows.Count} threads  |  {rows.Sum(r => r.CyclesPerSec) / 1e6:F0} Mcycles/s  |  {rows.Sum(r => r.CtxPerSec):F0} ctx switches/s" +
                  (control.ChangedCount + procControl.ChangedCount > 0 ? $"  |  {control.ChangedCount + procControl.ChangedCount} changed by ThreadScope" : "");
    }
}
