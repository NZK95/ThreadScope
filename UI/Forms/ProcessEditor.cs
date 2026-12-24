using System.Drawing;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed class ProcessEditor : Form
{
    private const string Unchanged = "(unchanged)";
    private readonly ProcessControl pc;
    private readonly int pid;
    private readonly Action changed;
    private readonly Label lblInfo = new();
    private readonly ComboBox cbClass = new(), cbBoost = new();
    private readonly CheckBox[] cores;
    private ulong initialMask;

    public ProcessEditor(ProcessControl pc, ProcessTable table, int pid, string name, Action changed)
    {
        Font = UiFont.Current;
        this.pc = pc; this.pid = pid; this.changed = changed;
        Text = $"Process {name} ({pid})";
        Width = 700; Height = 730;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false;

        lblInfo.SetBounds(14, 12, 660, 170);
        lblInfo.Font = new Font("Consolas", 9.5f);
        int y = 190;
        Controls.Add(new Label { Text = "Priority class", Left = 14, Top = y + 4, Width = 140 });
        cbClass.DropDownStyle = ComboBoxStyle.DropDownList;
        cbClass.SetBounds(160, y, 180, 26);
        cbClass.Items.Add(Unchanged);
        for (int i = 0; i < ProcessControl.ClassNames.Length; i++) cbClass.Items.Add($"{ProcessControl.ClassNames[i]} ({ProcessControl.ClassBases[i]})");
        cbClass.SelectedIndex = 0;
        Controls.Add(cbClass);
        Controls.Add(new Label { Text = "base priority of all threads; Realtime can freeze Windows, use with care", Left = 350, Top = y + 4, Width = 330, Height = 40, Tag = "muted" });
        y += 40;
        Controls.Add(new Label { Text = "Priority boost", Left = 14, Top = y + 4, Width = 140 });
        cbBoost.DropDownStyle = ComboBoxStyle.DropDownList;
        cbBoost.SetBounds(160, y, 180, 26);
        cbBoost.Items.AddRange(new object[] { Unchanged, "ON", "OFF" });
        cbBoost.SelectedIndex = 0;
        Controls.Add(cbBoost);
        y += 40;
        Controls.Add(new Label { Text = "Affinity (cores)", Left = 14, Top = y + 4, Width = 140 });
        int n = Math.Min(Native.CpuCount, 64);
        cores = new CheckBox[n];
        for (int i = 0; i < n; i++)
        {
            cores[i] = new CheckBox { Text = i.ToString(), Left = 160 + (i % 8) * 54, Top = y + (i / 8) * 26, Width = 52, AutoSize = false };
            Controls.Add(cores[i]);
        }
        int arows = (n + 7) / 8;
        var bAll = new Button { Text = "All", Left = 160, Top = y + arows * 26 + 2, Width = 60, Height = 26 };
        var bNone = new Button { Text = "None", Left = 226, Top = y + arows * 26 + 2, Width = 60, Height = 26 };
        bAll.Click += (_, _) => { foreach (var c in cores) c.Checked = true; };
        bNone.Click += (_, _) => { foreach (var c in cores) c.Checked = false; };
        Controls.Add(bAll); Controls.Add(bNone);
        y += arows * 26 + 46;

        var levels = new List<(ComboBox Box, int Class, int First)>();
        void Level(string title, int cls, int first, string hint, params string[] names)
        {
            int now = table.Get(pid, cls);
            var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 160, Top = y, Width = 180 };
            box.Items.Add(Unchanged);
            box.Items.AddRange(names.Cast<object>().ToArray());
            box.SelectedIndex = 0;
            string current = now >= first && now - first < names.Length ? names[now - first] : "unknown";
            Controls.Add(new Label { Text = title, Left = 14, Top = y + 4, Width = 140 });
            Controls.Add(box);
            if (cls == ProcessTable.GpuPriorityClass && now < 0 && table.LastGpuStatus != 0) current += $" (0x{table.LastGpuStatus:X8})";
            Controls.Add(new Label { Text = $"now: {current}. {hint}", Left = 350, Top = y + 4, Width = 330, Height = 36, Tag = "muted" });
            levels.Add((box, cls, first));
            y += 40;
        }
        Level("Memory priority", ProcessTable.PagePriorityClass, 1, "", "Very low", "Low", "Medium", "Below normal", "Normal");
        Level("I/O priority", ProcessTable.IoPriorityClass, 0, "", "Very low", "Low", "Normal");
        Level("GPU priority", ProcessTable.GpuPriorityClass, 0, "Realtime can freeze the screen.",
            "Idle", "Below normal", "Normal", "Above normal", "High", "Realtime");

        var apply = new Button { Text = "Apply", Left = 14, Top = y, Width = 100, Height = 32, Tag = "primary" };
        var revert = new Button { Text = "Revert", Left = 120, Top = y, Width = 90, Height = 32 };
        var close = new Button { Text = "Close", Left = 580, Top = y, Width = 90, Height = 32, DialogResult = DialogResult.Cancel };
        apply.Click += (_, _) =>
        {
            var picked = levels.Where(l => l.Box.SelectedIndex > 0).ToList();
            bool basics = cbClass.SelectedIndex > 0 || cbBoost.SelectedIndex > 0 || Mask() != initialMask;
            if (basics || picked.Count == 0) DoApply();
            var errors = picked.Select(l => table.SetPriority(pid, l.Class, l.First + l.Box.SelectedIndex - 1)).Where(e => e.Length > 0).ToList();
            if (picked.Count > 0) Afterwards(errors.Count > 0 ? errors[0] : "Applied.");
        };
        revert.Click += (_, _) => { pc.RestoreOne(pid); table.RestoreAll(pid); Afterwards("Reverted."); };
        y += 44;
        var bSusp = new Button { Text = "Suspend process", Left = 14, Top = y, Width = 140, Height = 30 };
        var bRes = new Button { Text = "Resume process", Left = 160, Top = y, Width = 140, Height = 30 };
        var bKill = new Button { Text = "Terminate process", Left = 306, Top = y, Width = 150, Height = 30 };
        bSusp.Click += (_, _) => Afterwards(pc.Suspend(pid) is { Length: > 0 } e ? e : "Suspended.");
        bRes.Click += (_, _) => Afterwards(pc.Resume(pid) is { Length: > 0 } e ? e : "Resumed.");
        bKill.Click += (_, _) =>
        {
            if (Msg.Show(this, $"Terminate {name} ({pid})? Unsaved data of that program is lost.", "Terminate process",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            string e = pc.Terminate(pid);
            Afterwards(e.Length > 0 ? e : "Terminated.");
        };
        Controls.Add(apply); Controls.Add(revert); Controls.Add(close);
        Controls.Add(bSusp); Controls.Add(bRes); Controls.Add(bKill); Controls.Add(lblInfo);
        CancelButton = close;

        var info = ProcessControl.Query(pid);
        initialMask = info?.Affinity ?? ((1UL << n) - 1);
        for (int i = 0; i < n; i++) cores[i].Checked = (initialMask >> i & 1) != 0;
        Theme.Apply(this, Theme.IsDark);
        ShowInfo();
    }

    private ulong Mask() { ulong m = 0; for (int i = 0; i < cores.Length; i++) if (cores[i].Checked) m |= 1UL << i; return m; }

    private void ShowInfo()
    {
        var i = ProcessControl.Query(pid);
        if (i == null) { lblInfo.Text = "The process is gone or cannot be opened."; return; }
        string cls = i.ClassIndex >= 0 ? $"{ProcessControl.ClassNames[i.ClassIndex]} ({ProcessControl.ClassBases[i.ClassIndex]})" : "?";
        lblInfo.Text =
            $"Name        {i.Name}\r\nPID         {i.Pid}\r\nPath        {i.Path}\r\n" +
            $"Started     {(i.Started == default ? "?" : i.Started.ToString("yyyy-MM-dd HH:mm:ss"))}\r\n" +
            $"Threads     {i.Threads}     Working set {i.WorkingSet / 1048576.0:F0} MB\r\n" +
            $"Class       {cls}\r\nBoost       {(i.HasBoost ? (i.BoostDisabled ? "OFF" : "ON") : "?")}\r\n" +
            $"Affinity    {ThreadEditor.AffinityString(i.Affinity)}";
    }

    private void DoApply()
    {
        ulong? aff = Mask() != initialMask && Mask() != 0 ? Mask() : null;
        if (cbClass.SelectedIndex == ProcessControl.ClassNames.Length &&
            Msg.Show(this, "Realtime class can starve mouse, audio and the system. Continue?", "Realtime", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        string e = pc.Apply(pid, cbClass.SelectedIndex - 1, cbBoost.SelectedIndex > 0 ? cbBoost.Text : "DEF", aff);
        if (aff != null) initialMask = aff.Value;
        Afterwards(e.Length > 0 ? e : "Applied.");
    }

    private void Afterwards(string msg) { changed(); ShowInfo(); Text = msg; }
}
