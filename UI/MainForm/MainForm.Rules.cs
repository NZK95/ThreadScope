using System.Drawing;
using System.Globalization;
using System.Text;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed partial class MainForm
{
    private readonly ComboBox cbPrio = new();
    private readonly TextBox tbAff = new();
    private readonly ComboBox cbBoost = new();
    private readonly TextBox tbIdeal = new();
    private readonly CheckBox chkStart = new();
    private readonly CheckBox chkModule = new();
    private readonly CheckBox chkRestore = new();
    private readonly TextBox tbOut = new();
    private readonly TextBox tbDetail = new();
    private Control? generatorBar;

    private void ApplyBottomLayout()
    {
        if (bottomPanel == null || generatorBar == null) return;
        bool gen = settings.BottomPanelVisible, detail = settings.ThreadDetailVisible;
        bottomPanel.SuspendLayout();
        generatorBar.Visible = tbOut.Visible = gen;
        tbDetail.Visible = detail;
        tbDetail.Dock = gen ? DockStyle.Right : DockStyle.Fill;
        tbDetail.Width = 480;
        bottomPanel.ResumeLayout(true);
        bottomPanel.Visible = tab != ProcessesTab && (gen || detail);
    }

    private Panel BuildBottomPanel()
    {
        var panel = new Panel { Dock = DockStyle.Bottom, Height = 196 };

        cbPrio.DropDownStyle = ComboBoxStyle.DropDown;
        cbPrio.Width = 72;
        cbPrio.Items.AddRange(new object[] { "DEF", "15", "2", "1", "0", "-1", "-2", "-15", "-200", "-300" });
        cbPrio.Text = "DEF";
        cbBoost.DropDownStyle = ComboBoxStyle.DropDownList;
        cbBoost.Width = 72;
        cbBoost.Items.AddRange(new object[] { "DEF", "ON", "OFF" });
        cbBoost.SelectedIndex = 0;
        tbAff.Width = 96;
        tbAff.Margin = new Padding(2, 5, 2, 0);
        tbIdeal.Width = 44;
        tbIdeal.Margin = new Padding(2, 5, 2, 0);
        chkStart.Text = "match by start address (else by name)";
        chkStart.Checked = true;
        chkStart.AutoSize = true;
        chkStart.Margin = new Padding(12, 6, 4, 0);
        chkModule.Text = "module only";
        chkModule.AutoSize = true;
        chkModule.Margin = new Padding(8, 6, 4, 0);

        var btnCopy = new Button { Text = "Copy", Width = 76, Height = 26, Margin = new Padding(12, 2, 3, 3), Tag = "primary" };
        btnCopy.Click += (_, _) =>
        {
            if (tbOut.Text.Length == 0 || tbOut.Text.StartsWith("(")) return;
            try { Clipboard.SetText(tbOut.Text); status.Text = "Rule lines copied."; }
            catch (Exception ex) { status.Text = "Clipboard: " + ex.Message; }
        };

        EventHandler changed = (_, _) => RefreshRules();
        cbPrio.TextChanged += changed;
        cbBoost.SelectedIndexChanged += changed;
        tbAff.TextChanged += changed;
        tbIdeal.TextChanged += changed;
        chkStart.CheckedChanged += changed;
        chkModule.CheckedChanged += changed;

        var caption = new Label { Text = "Config line generator", AutoSize = true, Tag = "muted", Margin = new Padding(8, 9, 10, 0), Font = new Font(Font, FontStyle.Bold) };
        var bar = Toolbar();
        bar.Padding = new Padding(4, 3, 4, 3);
        bar.Controls.Add(caption);
        bar.Controls.Add(Lbl("Priority"));
        bar.Controls.Add(cbPrio);
        bar.Controls.Add(Lbl("Affinity"));
        bar.Controls.Add(tbAff);
        bar.Controls.Add(Lbl("Boost"));
        bar.Controls.Add(cbBoost);
        bar.Controls.Add(Lbl("Ideal"));
        bar.Controls.Add(tbIdeal);
        bar.Controls.Add(chkStart);
        bar.Controls.Add(chkModule);
        bar.Controls.Add(btnCopy);
        generatorBar = bar;

        tbOut.Multiline = true;
        tbOut.ReadOnly = true;
        tbOut.ScrollBars = ScrollBars.Vertical;
        tbOut.Dock = DockStyle.Fill;
        tbOut.Font = new Font("Consolas", 9.5f);

        tbDetail.Multiline = true;
        tbDetail.ReadOnly = true;
        tbDetail.ScrollBars = ScrollBars.Both;
        tbDetail.WordWrap = false;
        tbDetail.Dock = DockStyle.Right;
        tbDetail.Width = 480;
        tbDetail.Font = new Font("Consolas", 9f);

        panel.Controls.Add(tbOut);
        panel.Controls.Add(tbDetail);
        panel.Controls.Add(bar);
        return panel;
    }

    private RuleOptions CurrentOptions() => new()
    {
        Priority = cbPrio.Text,
        Affinity = tbAff.Text,
        Boost = cbBoost.Text,
        Ideal = tbIdeal.Text,
        PreferStart = chkStart.Checked,
        ModuleOnly = chkModule.Checked,
    };

    private List<ThreadRow> SelectedRows() =>
        ActiveList().SelectedItems.Cast<ListViewItem>().Select(i => i.Tag).OfType<ThreadRow>().ToList();

    private void RefreshRules()
    {
        var rows = SelectedRows();
        if (rows.Count == 0 && ActiveList().SelectedItems.Count > 0 && ActiveList().SelectedItems[0].Tag is DetailTag dt)
        {
            tbOut.Text = "# This row is not a thread, there is nothing to apply. Details on the right.";
            tbDetail.Text = dt.Text;
            return;
        }
        if (rows.Count == 0)
        {
            tbOut.Text = "# Select threads in the table (Ctrl/Shift for several).\r\n# ThreadTuner rule lines appear here.";
            tbDetail.Text = "";
            return;
        }
        var o = CurrentOptions();
        var sb = new StringBuilder();
        foreach (var g in rows.GroupBy(r => r.ProcName))
        {
            if (sb.Length > 0) sb.AppendLine().AppendLine();
            sb.Append(RuleBuilder.Build(g.Key, g, o));
        }
        tbOut.Text = sb.ToString();
        tbDetail.Text = DescribeRow(rows[0]) + (rows.Count > 1 ? $"{Environment.NewLine}({rows.Count} threads selected, showing the first)" : "");
    }

    private string DescribeRow(ThreadRow r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Thread {r.Tid}: {r.ProcName} (pid {r.Pid})");
        if (r.Name.Length > 0) sb.AppendLine("Name:     " + r.Name);
        sb.AppendLine("Start:    " + (r.Start.Length > 0 ? r.Start : "(unavailable: protected process or no rights)"));
        string fn = sym.TryGet(r) ?? r.Function;
        if (fn.Length > 0) sb.AppendLine("Function: " + fn);
        string role = RoleOf(r);
        if (role.Length > 0)
        {
            string why = RoleWhy(r);
            sb.AppendLine("Role:     " + role + (why.Length > 0 ? "  (" + why + ")" : ""));
        }
        sb.AppendLine($"Priority {r.Priority}, boost {(r.Boost.Length > 0 ? r.Boost : "?")}, ideal {(r.Ideal >= 0 ? r.Ideal.ToString() : "?")}, affinity {AffinityText(r.Affinity)}");
        if (r.HasSys)
        {
            sb.AppendLine();
            sb.Append(PriorityInfo.Explain(r));
            sb.AppendLine();
            sb.AppendLine($"State {r.State}{(r.WaitReason.Length > 0 ? " / " + r.WaitReason : "")}, {r.CtxPerSec:F0} ctx switches/s ({r.CtxTotal:N0} total), kernel time {r.KernelPct:F0}%");
        }
        if (r.CyclesPerSec > 0)
        {
            sb.AppendLine($"CPU: {r.CyclesPerSec:N0} cycles/s ({(r.CyclesPerSec / 1e6).ToString("F1", CultureInfo.InvariantCulture)} Mcycles/s), {r.Cycles:N0} cycles in total");
            if (r.CyclesPerSwitch > 0) sb.AppendLine($"          about {r.CyclesPerSwitch:N0} cycles between two context switches");
        }
        if (target != null)
        {
            string cores = EtwCores(r.Tid, r.Pid);
            if (cores.Length > 0) sb.AppendLine("Ran on cores: " + cores);
            string tag = EtwTag(r.Tid, r.Pid);
            if (tag.Length > 0) sb.AppendLine("ETW: " + tag);
        }
        if (control.IsChanged(r.Tid)) sb.AppendLine("Changed by ThreadScope (Reset all restores it).");
        if (r.Detail.Length > 0) { sb.AppendLine(); sb.Append(r.Detail); }
        return sb.ToString();
    }

    private void ResetAll()
    {
        if (control.ChangedCount + procControl.ChangedCount == 0) { status.Text = "Nothing to reset: no thread was changed from this window."; return; }
        int pOk = procControl.RestoreAll(out int pFailed);
        procTable.RestoreAll();
        int ok = control.RestoreAll(out int failed);
        ok += pOk; failed += pFailed;
        status.Text = $"Restored {ok} thread(s)" + (failed > 0 ? $", {failed} could not be restored (thread gone?)." : ".");
        SampleThreads();
        RefreshRules();
    }
}
