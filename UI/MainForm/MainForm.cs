using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed partial class MainForm : Form
{
    private readonly AppSettings settings = AppSettings.Load();
    private readonly SymbolService sym = new();
    private readonly ThreadControl control = new();

    private readonly Panel[] pages = new Panel[6];
    private readonly Button[] tabButtons = new Button[6];
    private int tab;
    private readonly Label status = new();
    private Panel? bottomPanel;
    private readonly Panel infoBar = new();
    private readonly Label lblInfo = new();
    private string? pendingSymProblem;

    public MainForm()
    {
        Text = "ThreadScope";
        Width = 1360;
        Height = 880;
        StartPosition = FormStartPosition.CenterScreen;
        Font = UiFont.Set(settings.MonoFont);

        if (settings.ResolveSymbols && (settings.DbgHelpPath.Length == 0 || !File.Exists(settings.DbgHelpPath)))
        {
            var found = SymbolService.FindDbgHelp();
            if (found != null) { settings.DbgHelpPath = found; Log.Write("Symbols: found " + found); }
        }
        sym.Problem += text =>
        {
            if (IsHandleCreated) BeginInvoke(new Action(() => ShowSymBar(text)));
            else pendingSymProblem = text;
        };
        sym.Configure(settings.ResolveSymbols, settings.DbgHelpPath, settings.SymbolPath);

        var top = BuildTopBar();
        var targetArea = BuildTargetBar();
        pages[0] = BuildThreadsPage();
        pages[1] = BuildBackgroundPage();
        pages[2] = BuildEtwPage();
        pages[3] = BuildInspectorPage();
        pages[4] = BuildCoresPage();
        pages[ProcessesTab] = BuildProcessesPage();
        var host = new Panel { Dock = DockStyle.Fill };
        foreach (var p in pages) { p.Dock = DockStyle.Fill; host.Controls.Add(p); }
        bottomPanel = BuildBottomPanel();
        ApplyBottomLayout();

        status.Dock = DockStyle.Bottom;
        status.Height = 28;
        status.Text = "Ready.";
        status.Padding = new Padding(10, 6, 0, 0);
        status.Tag = "muted";

        Controls.Add(host);
        Controls.Add(bottomPanel);
        Controls.Add(status);
        BuildInfoBar();
        Controls.Add(infoBar);
        Controls.Add(targetArea);
        Controls.Add(top);

        ApplyTheme();
        ShowTab(ProcessesTab);

        liveTimer.Interval = 1000;
        liveTimer.Tick += (_, _) =>
        {
            if (!chkLive.Checked) return;
            if (tab == 0) { SampleThreads(); return; }
            UpdateProcInfo();
            if (tab == ProcessesTab && !lvProcs.ContextMenuStrip!.Visible) SampleProcesses();
        };
        liveTimer.Start();

        Load += (_, _) =>
        {
            RefreshProcessList(false);
            status.Text = "Pick a process: type in the Process box (Enter), use the list, or double-click it on the Processes tab.";
            ShowEtwView();
            if (pendingSymProblem != null) ShowSymBar(pendingSymProblem);
        };
        FormClosing += (_, _) => OnClosing();
    }

    private Panel BuildTopBar()
    {
        var bar = new Panel { Dock = DockStyle.Top, Height = 48 };

        var left = new FlowLayoutPanel { Dock = DockStyle.Left, AutoSize = true, WrapContents = false, Padding = new Padding(10, 8, 0, 0) };
        string[] names = { "Threads", "Background", "ETW", "Inspector", "Cores", "Processes" };
        foreach (int i in new[] { ProcessesTab, 0, 3, 2, 4, 1 })
        {
            int idx = i;
            var b = new Button { Text = names[i], Width = 96, Height = 32, Margin = new Padding(0, 0, 6, 0) };
            b.Click += (_, _) => ShowTab(idx);
            tabButtons[i] = b;
            left.Controls.Add(b);
        }

        var right = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, Padding = new Padding(0, 8, 10, 0) };
        var btnSettings = new Button { Text = "\u2699 Settings", Width = 104, Height = 32, Margin = new Padding(10, 0, 0, 0) };
        btnSettings.Click += (_, _) => ShowSettingsMenu(btnSettings);
        right.Controls.Add(btnSettings);
        right.Controls.Add(new GitHubButton());

        bar.Controls.Add(left);
        bar.Controls.Add(right);
        return bar;
    }

    private void ShowSettingsMenu(Control anchor)
    {
        var menu = new ContextMenuStrip();

        var miSymbols = new ToolStripMenuItem("Symbols settings...");
        miSymbols.Click += (_, _) => OpenSymbols();

        var miMono = new ToolStripMenuItem("Mono font") { Checked = settings.MonoFont, CheckOnClick = true };
        miMono.Click += (_, _) => ApplyFont(miMono.Checked);

        var miLight = new ToolStripMenuItem("White") { Checked = settings.Theme == ThemeMode.Light };
        var miDark = new ToolStripMenuItem("Black") { Checked = settings.Theme == ThemeMode.Dark };
        var miAmoled = new ToolStripMenuItem("AMOLED") { Checked = settings.Theme == ThemeMode.Amoled };
        void PickTheme(ThemeMode m) { settings.Theme = m; settings.Dark = m != ThemeMode.Light; settings.Save(); ApplyTheme(); }
        miLight.Click += (_, _) => PickTheme(ThemeMode.Light);
        miDark.Click += (_, _) => PickTheme(ThemeMode.Dark);
        miAmoled.Click += (_, _) => PickTheme(ThemeMode.Amoled);
        var miTheme = new ToolStripMenuItem("Theme");
        miTheme.DropDownItems.Add(miLight);
        miTheme.DropDownItems.Add(miDark);
        miTheme.DropDownItems.Add(miAmoled);

        var miBottom = new ToolStripMenuItem("Show config line generator") { Checked = settings.BottomPanelVisible, CheckOnClick = true };
        miBottom.Click += (_, _) => { settings.BottomPanelVisible = miBottom.Checked; settings.Save(); ApplyBottomLayout(); };
        var miDetail = new ToolStripMenuItem("Show thread details (bottom right)") { Checked = settings.ThreadDetailVisible, CheckOnClick = true };
        miDetail.Click += (_, _) => { settings.ThreadDetailVisible = miDetail.Checked; settings.Save(); ApplyBottomLayout(); };

        menu.Items.Add(miSymbols);
        menu.Items.Add(miMono);
        menu.Items.Add(miTheme);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(miBottom);
        menu.Items.Add(miDetail);
        var miColors = new ToolStripMenuItem("Colour highlighting on Threads") { Checked = settings.RowColors, CheckOnClick = true };
        miColors.Click += (_, _) =>
        {
            settings.RowColors = miColors.Checked;
            settings.Save();
            foreach (var it in threadItems.Values) PaintRow(it, (ThreadRow)it.Tag!);
            lvThreads.Invalidate();
        };
        menu.Items.Add(miColors);
        menu.Show(anchor, new Point(0, anchor.Height));
    }

    private void ShowTab(int i)
    {
        tab = i;
        for (int k = 0; k < pages.Length; k++) pages[k].Visible = k == i;
        StyleTabs();
        ArrangeHeader();
        ApplyBottomLayout();
        RefreshRules();
        if (i == ProcessesTab) SampleProcesses();
        if (i == 0) SampleThreads();
        CoresTabShown(i == 4);
        if (i == 1) RefreshImpact();
        if (i == 2) FillEtwProcs();
    }

    private void StyleTabs()
    {
        for (int i = 0; i < tabButtons.Length; i++)
        {
            var b = tabButtons[i];
            bool active = i == tab;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.BackColor = active ? Theme.Accent : Theme.Surface;
            b.ForeColor = active ? Color.White : Theme.Text;
        }
    }

    private void ApplyTheme()
    {
        Theme.Apply(this, settings.Theme);
        infoBar.BackColor = Theme.Changed;
        lblInfo.BackColor = Theme.Changed;
        lblInfo.ForeColor = Theme.Text;
        StyleTabs();
        foreach (var it in threadItems.Values)
            PaintRow(it, (ThreadRow)it.Tag!);
    }

    private void OnClosing()
    {
        bgCts?.Cancel();
        etwCts?.Cancel();
        coreTimer.Stop();
        StopCoreLive();
        coreSampler.Dispose();
        if (chkRestore.Checked) { if (control.ChangedCount > 0) control.RestoreAll(out _); if (procControl.ChangedCount > 0) procControl.RestoreAll(out _); procTable.RestoreAll(); }
        settings.EtwSeconds = (int)numEtw.Value;
        settings.BgSeconds = (int)numBg.Value;
        settings.CaptureStacks = chkStacks.Checked;
        settings.CaptureIntr = chkIntr.Checked;
        settings.CaptureExtra = chkExtra.Checked;
        settings.RestoreOnExit = chkRestore.Checked;
        if (target != null) settings.LastProcess = target.Name;
        settings.ProcessTree = chkTree.Checked;
        settings.HiddenProcessColumns = string.Join("|", lvProcs.HiddenNames);
        procTable.Dispose();
        settings.HiddenThreadColumns = string.Join("|", lvThreads.HiddenNames);
        settings.Save();
        reader?.Dispose();
    }

    private void OpenSymbols()
    {
        using var dlg = new SymbolsForm(settings);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        bool dbgChanged = !string.Equals(settings.DbgHelpPath, dlg.DbgHelpPath, StringComparison.OrdinalIgnoreCase);
        settings.DbgHelpPath = dlg.DbgHelpPath;
        if (dlg.SymbolPath.Length > 0) settings.SymbolPath = dlg.SymbolPath;
        settings.ResolveSymbols = dlg.ResolveEnabled;
        settings.Save();
        sym.Configure(settings.ResolveSymbols, settings.DbgHelpPath, settings.SymbolPath);
        if (settings.ResolveSymbols) { TestSymbols(); return; }
        status.Text = dbgChanged && settings.ResolveSymbols
            ? "Symbols: restart ThreadScope so the new dbghelp.dll is loaded."
            : settings.ResolveSymbols ? "Symbols enabled: function names appear in the Function column." : "Symbols disabled.";
    }

    private void BuildInfoBar()
    {
        infoBar.Dock = DockStyle.Top;
        infoBar.Height = 44;
        infoBar.Visible = false;
        lblInfo.Dock = DockStyle.Fill;
        lblInfo.Padding = new Padding(12, 6, 8, 0);
        lblInfo.AutoEllipsis = true;
        var btns = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, Padding = new Padding(0, 6, 8, 0) };
        var choose = new Button { Text = "Choose dbghelp.dll...", Width = 170, Height = 30 };
        choose.Click += (_, _) => ChooseDbgHelp();
        var settingsBtn = new Button { Text = "Symbol settings", Width = 130, Height = 30 };
        settingsBtn.Click += (_, _) => OpenSymbols();
        var hide = new Button { Text = "Hide", Width = 70, Height = 30 };
        hide.Click += (_, _) => infoBar.Visible = false;
        btns.Controls.Add(choose); btns.Controls.Add(settingsBtn); btns.Controls.Add(hide);
        infoBar.Controls.Add(lblInfo);
        infoBar.Controls.Add(btns);
    }

    private void ShowSymBar(string text)
    {
        lblInfo.Text = "Function names: " + text;
        infoBar.BackColor = Theme.Changed;
        infoBar.Visible = true;
    }

    private void ChooseDbgHelp()
    {
        using var dlg = new OpenFileDialog { Title = "dbghelp.dll (from Debugging Tools for Windows, with symsrv.dll next to it)", Filter = "dbghelp.dll|dbghelp.dll|DLL|*.dll" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string dir = Path.GetDirectoryName(dlg.FileName) ?? "";
        if (!File.Exists(Path.Combine(dir, "symsrv.dll")))
        {
            ShowSymBar("symsrv.dll is not in " + dir + ". Pick a dbghelp.dll that has symsrv.dll next to it (Windows SDK > Debuggers > x64).");
            return;
        }
        bool changed = !string.Equals(settings.DbgHelpPath, dlg.FileName, StringComparison.OrdinalIgnoreCase);
        settings.DbgHelpPath = dlg.FileName;
        settings.ResolveSymbols = true;
        settings.Save();
        sym.Configure(true, settings.DbgHelpPath, settings.SymbolPath);
        if (changed && Dbg.Loaded) { ShowSymBar("Path saved. Restart ThreadScope once so this dbghelp.dll is loaded."); return; }
        TestSymbols();
    }

    private void TestSymbols()
    {
        var probe = lastRows.FirstOrDefault(r => r.ModuleBase != 0 && r.ModulePath.Length > 0 &&
                                                 r.ModulePath.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase))
                    ?? lastRows.FirstOrDefault(r => r.ModuleBase != 0 && r.ModulePath.Length > 0);
        if (probe == null) { status.Text = "Symbols are on: names appear in the Function column once a process is picked."; return; }
        status.Text = $"Symbols: testing {probe.Start} (the first lookup in a module can take a few seconds)...";
        var pr = probe;
        System.Threading.Tasks.Task.Run(() => sym.ResolveNow(pr.Pid, pr.StartAddress, pr.ModuleBase, pr.ModulePath, pr.Module))
            .ContinueWith(t => BeginInvoke(new Action(() =>
            {
                string res = t.IsCompletedSuccessfully ? t.Result : "";
                if (res.Length > 0) { status.Text = "Symbols work: " + res; infoBar.Visible = false; }
                else
                {
                    string why = Dbg.Problem.Length > 0 ? Dbg.Problem : sym.LastResult.Length > 0 ? sym.LastResult : "see threadscope.log";
                    status.Text = "Symbols: no name for " + pr.Start + " - " + why;
                    if (IsWindowsPath(pr.ModulePath)) ShowSymBar(why);
                }
            })));
    }

    private static bool IsWindowsPath(string p) =>
        p.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase);

    private void ApplyFont(bool mono)
    {
        settings.MonoFont = mono;
        settings.Save();
        SuspendLayout();
        Font = UiFont.Set(mono);
        ResetListWidths(this);
        ResumeLayout(true);
        SampleThreads();
        ShowEtwView();
    }

    private static void ResetListWidths(Control c)
    {
        if (c is BufferedListView bl) { bl.ResetContentWidths(); bl.ApplyContentWidths(); }
        foreach (Control ch in c.Controls) ResetListWidths(ch);
    }

    private static void SetColumns(ListView lv, ColumnSorter sorter, params (string Text, int Width, bool Numeric)[] cols)
    {
        var bl = lv as BufferedListView;
        if (bl != null) bl.SuppressFit = true;
        lv.Columns.Clear();
        sorter.Numeric.Clear();
        sorter.Column = -1;
        for (int i = 0; i < cols.Length; i++)
        {
            var h = lv.Columns.Add(cols[i].Text, cols[i].Width);
            h.Tag = cols[i].Text;
            if (cols[i].Numeric)
            {
                sorter.Numeric.Add(i);
                h.TextAlign = HorizontalAlignment.Right;
            }
        }
        if (bl != null)
        {
            bl.SuppressFit = false;
            bl.LastColumnMin = cols.Length > 0 ? cols[^1].Width : 100;
            bl.FitLastColumn();
            AttachColumnChooser(bl);
            bl.ApplyHidden();
        }
    }

    private static void AttachColumnChooser(BufferedListView lv)
    {
        lv.HeaderContextMenu = pt =>
        {
            var menu = new ContextMenuStrip();
            int visible = Enumerable.Range(0, lv.Columns.Count).Count(i => !lv.IsHidden(i));
            for (int i = 0; i < lv.Columns.Count; i++)
            {
                int idx = i;
                string text = lv.Columns[idx].Tag as string ?? lv.Columns[idx].Text;
                bool shown = !lv.IsHidden(idx);
                var mi = new ToolStripMenuItem(text) { Checked = shown, Enabled = !shown || visible > 1 };
                mi.Click += (_, _) => lv.SetColumnVisible(idx, !shown);
                menu.Items.Add(mi);
            }
            menu.Show(pt);
        };
    }

    private static void ShowSortArrow(ListView lv, ColumnSorter sorter)
    {
        for (int i = 0; i < lv.Columns.Count; i++)
        {
            string baseText = lv.Columns[i].Tag as string ?? lv.Columns[i].Text;
            lv.Columns[i].Text = i == sorter.Column ? baseText + (sorter.Ascending ? "  ▲" : "  ▼") : baseText;
        }
    }

    private void HookSorting(ListView lv, ColumnSorter sorter)
    {
        lv.ListViewItemSorter = sorter;
        lv.ColumnClick += (_, e) =>
        {
            if (sorter.Column == e.Column) sorter.Ascending = !sorter.Ascending;
            else { sorter.Column = e.Column; sorter.Ascending = !sorter.Numeric.Contains(e.Column); }
            lv.Sort();
            ShowSortArrow(lv, sorter);
        };
        lv.SelectedIndexChanged += (_, _) => RefreshRules();
    }

    private static FlowLayoutPanel Toolbar() =>
        new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 6, 8, 6), WrapContents = true };

    private static Label Lbl(string text) =>
        new Label { Text = text, AutoSize = true, Margin = new Padding(8, 9, 2, 0) };

    private ListView ActiveList() => tab switch { 1 => lvBg, 2 => lvEtw, 3 => lvInspThreads, ProcessesTab => lvProcs, _ => lvThreads };
}
