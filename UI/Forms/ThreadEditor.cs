using System.Drawing;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed class ThreadEditor : Form
{
    private const string Unchanged = "(unchanged)";
    private readonly ThreadControl control;
    private readonly List<ThreadRow> rows;
    private readonly Func<uint, ThreadRow?> find;
    private readonly Action changed;
    private readonly ComboBox cbOffset = new(), cbAbs = new(), cbBoost = new(), cbIdeal = new();
    private readonly CheckBox[] cores;
    private readonly Label lblNow = new(), lblCalc = new();
    private ulong initialMask;

    public ThreadEditor(ThreadControl control, List<ThreadRow> rows, Func<uint, ThreadRow?> find, Action changed)
    {
        Font = UiFont.Current;
        this.control = control; this.rows = rows; this.find = find; this.changed = changed;
        var first = rows[0];
        Text = rows.Count == 1 ? $"Thread {first.Tid}  {first.Name}" : $"{rows.Count} threads of {first.ProcName}";
        Width = 700; Height = 680;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false;

        int y = 12;
        lblNow.SetBounds(14, y, 660, 120);
        lblNow.Font = new Font("Consolas", 9.5f);
        y += 128;

        Row("Priority offset", cbOffset, ref y, new[] { Unchanged }.Concat(PriorityInfo.OffsetNames).ToArray(),
            "relative to the process class; this is what SetThreadPriority and ThreadTuner rules do");
        Row("Absolute priority", cbAbs, ref y, new[] { Unchanged }.Concat(Enumerable.Range(1, 31).Select(i => i.ToString())).ToArray(),
            "1-31, sets the current priority directly; 16-31 = real-time range without a real-time process");
        Row("Boost", cbBoost, ref y, new[] { Unchanged, "ON", "OFF" }, "OFF: the scheduler adds no temporary boosts to this thread");
        int n = Math.Min(Native.CpuCount, 64);
        Row("Ideal core", cbIdeal, ref y, new[] { Unchanged }.Concat(Enumerable.Range(0, n).Select(i => i.ToString())).ToArray(), "preferred core, not a hard limit");

        Controls.Add(new Label { Text = "Affinity (cores)", Left = 14, Top = y + 4, Width = 140 });
        cores = new CheckBox[n];
        for (int i = 0; i < n; i++)
        {
            var c = new CheckBox { Text = i.ToString(), Left = 160 + (i % 8) * 54, Top = y + (i / 8) * 26, Width = 52, AutoSize = false };
            c.CheckedChanged += (_, _) => UpdateCalc();
            cores[i] = c;
            Controls.Add(c);
        }
        int arows = (n + 7) / 8;
        var bAll = new Button { Text = "All", Left = 160, Top = y + arows * 26 + 2, Width = 60, Height = 26 };
        var bNone = new Button { Text = "None", Left = 226, Top = y + arows * 26 + 2, Width = 60, Height = 26 };
        bAll.Click += (_, _) => { foreach (var c in cores) c.Checked = true; };
        bNone.Click += (_, _) => { foreach (var c in cores) c.Checked = false; };
        Controls.Add(bAll); Controls.Add(bNone);
        y += arows * 26 + 38;

        lblCalc.SetBounds(14, y, 660, 88);
        lblCalc.Font = new Font("Consolas", 9f);
        lblCalc.Tag = "muted";
        y += 96;

        var apply = new Button { Text = "Apply", Left = 14, Top = y, Width = 100, Height = 32, Tag = "primary" };
        var applyClose = new Button { Text = "Apply && close", Left = 120, Top = y, Width = 120, Height = 32 };
        var revert = new Button { Text = "Revert", Left = 246, Top = y, Width = 90, Height = 32 };
        var close = new Button { Text = "Close", Left = 580, Top = y, Width = 90, Height = 32, DialogResult = DialogResult.Cancel };
        apply.Click += (_, _) => DoApply();
        applyClose.Click += (_, _) => { if (DoApply()) Close(); };
        revert.Click += (_, _) => { foreach (var r in rows) control.RestoreOne(r.Tid); Afterwards("Reverted."); };
        y += 42;
        var bSusp = new Button { Text = "Suspend", Left = 14, Top = y, Width = 100, Height = 30 };
        var bRes = new Button { Text = "Resume", Left = 120, Top = y, Width = 100, Height = 30 };
        var bKill = new Button { Text = "Terminate", Left = 226, Top = y, Width = 100, Height = 30 };
        bSusp.Click += (_, _) => Act(control.Suspend, "Suspended");
        bRes.Click += (_, _) => Act(control.Resume, "Resumed");
        bKill.Click += (_, _) =>
        {
            if (Msg.Show(this, $"Terminate {rows.Count} thread(s)? TerminateThread cannot be undone and can leave the process locked or crashed.",
                    "Terminate thread", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes) Act(control.Terminate, "Terminated");
        };
        Controls.Add(apply); Controls.Add(applyClose); Controls.Add(revert); Controls.Add(close);
        Controls.Add(bSusp); Controls.Add(bRes); Controls.Add(bKill);
        Controls.Add(lblNow); Controls.Add(lblCalc);
        CancelButton = close;

        initialMask = rows.Count == 1 ? first.Affinity : (1UL << n) - 1;
        SetMask(initialMask);
        cbOffset.SelectedIndexChanged += (_, _) => UpdateCalc();
        cbAbs.SelectedIndexChanged += (_, _) => UpdateCalc();
        Theme.Apply(this, Theme.IsDark);
        Refresh2();
    }

    private void Row(string label, ComboBox cb, ref int y, string[] items, string hint)
    {
        Controls.Add(new Label { Text = label, Left = 14, Top = y + 4, Width = 140 });
        cb.DropDownStyle = ComboBoxStyle.DropDownList;
        cb.SetBounds(160, y, 180, 26);
        cb.Items.AddRange(items.Cast<object>().ToArray());
        cb.SelectedIndex = 0;
        Controls.Add(cb);
        Controls.Add(new Label { Text = hint, Left = 350, Top = y, Width = 330, Height = 40, Tag = "muted" });
        y += 46;
    }

    private void SetMask(ulong m) { for (int i = 0; i < cores.Length; i++) cores[i].Checked = (m >> i & 1) != 0; }

    private ulong Mask() { ulong m = 0; for (int i = 0; i < cores.Length; i++) if (cores[i].Checked) m |= 1UL << i; return m; }

    private ThreadRow Current() => find(rows[0].Tid) ?? rows[0];

    private void Refresh2()
    {
        var r = Current();
        lblNow.Text = rows.Count > 1 ? $"{rows.Count} selected threads; the first one:\r\n" : "";
        lblNow.Text += $"Thread {r.Tid} {r.Name}\r\n" +
                       $"Class {r.ProcClass}   offset {SysInfo.OffsetText(r.Priority)}\r\n" +
                       $"Total {r.BasePriority}   Actual {r.DynPriority}   Boost {r.Boost}   Ideal {(r.Ideal >= 0 ? r.Ideal.ToString() : "?")}\r\n" +
                       $"Affinity {AffinityString(r.Affinity)}   State {r.State}" + (control.IsSuspended(r.Tid) ? "   (suspended here)" : "");
        UpdateCalc();
    }

    internal static string AffinityString(ulong m)
    {
        if (m == 0) return "?";
        var l = new List<string>();
        for (int i = 0; i < 64; i++) if ((m >> i & 1) != 0) l.Add(i.ToString());
        return string.Join(",", l);
    }

    private void UpdateCalc()
    {
        var r = Current();
        var t = new System.Text.StringBuilder();
        int cb = r.ProcClassBase;
        if (cbAbs.SelectedIndex > 0)
            t.AppendLine($"Actual priority becomes {cbAbs.Text} directly: class and offset are ignored, no boost, no decay.");
        else if (cbOffset.SelectedIndex > 0 && cb > 0)
        {
            int off = PriorityInfo.OffsetValues[cbOffset.SelectedIndex - 1];
            t.AppendLine($"Total priority = class {cb} + offset {off:+0;-0;0} = {PriorityInfo.Total(cb, off)}  (can be boosted temporarily)");
        }
        else t.AppendLine("Pick an offset or an absolute priority to see the result.");
        if (Mask() != initialMask) t.AppendLine("Affinity will change to cores " + AffinityString(Mask()) + ".");
        if (Mask() == 0) t.AppendLine("No core selected: affinity will not be applied.");
        lblCalc.Text = t.ToString();
    }

    private bool DoApply()
    {
        var o = new RuleOptions
        {
            Priority = cbOffset.SelectedIndex > 0 ? PriorityInfo.OffsetValues[cbOffset.SelectedIndex - 1].ToString() : "DEF",
            Absolute = cbAbs.SelectedIndex > 0 ? cbAbs.Text : "",
            Boost = cbBoost.SelectedIndex > 0 ? cbBoost.Text : "DEF",
            Ideal = cbIdeal.SelectedIndex > 0 ? cbIdeal.Text : "",
            Affinity = Mask() != initialMask && Mask() != 0 ? AffinityString(Mask()) : "",
        };
        int ok = 0; var errors = new List<string>();
        foreach (var r in rows)
        {
            string e = control.Apply(r, o);
            if (e.Length == 0) ok++; else errors.Add(e);
        }
        Afterwards(errors.Count == 0 ? $"Applied to {ok} thread(s)." : $"Applied to {ok}, {errors.Count} failed: {errors[0]}");
        return errors.Count == 0;
    }

    private void Act(Func<ThreadRow, string> f, string verb)
    {
        var errors = rows.Select(f).Where(e => e.Length > 0).ToList();
        Afterwards(errors.Count == 0 ? $"{verb} {rows.Count} thread(s)." : errors[0]);
    }

    private void Afterwards(string msg)
    {
        changed();
        Refresh2();
        Text = msg;
    }
}
