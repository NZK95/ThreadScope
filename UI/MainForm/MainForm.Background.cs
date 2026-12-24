using System.Globalization;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed partial class MainForm
{
    private readonly NumericUpDown numBg = new();
    private readonly Button btnBg = new();
    private readonly CheckBox chkGroup = new();
    private readonly CheckBox chkExclude = new();
    private readonly Label lblBg = new();
    private readonly BufferedListView lvBg = new();
    private readonly ColumnSorter sortBg = new();
    private List<ThreadRow> bgRows = new();
    private CancellationTokenSource? bgCts;

    private Panel BuildBackgroundPage()
    {
        var page = new Panel();
        numBg.Minimum = 3; numBg.Maximum = 120; numBg.Value = settings.BgSeconds; numBg.Width = 60;
        btnBg.Text = "Record";
        btnBg.Width = 90; btnBg.Height = 28; btnBg.Tag = "primary";
        btnBg.Click += (_, _) => StartBackground();
        chkGroup.Text = "Group by process";
        chkGroup.AutoSize = true;
        chkGroup.Checked = true;
        chkGroup.CheckedChanged += (_, _) => PopulateBackground();
        chkExclude.Text = "Hide the selected game";
        chkExclude.AutoSize = true;
        chkExclude.Checked = true;
        chkExclude.CheckedChanged += (_, _) => PopulateBackground();
        lblBg.AutoSize = true;
        lblBg.Margin = new Padding(6, 7, 2, 0);

        var bar = Toolbar();
        bar.Controls.Add(Lbl("Seconds"));
        bar.Controls.Add(numBg);
        bar.Controls.Add(btnBg);
        bar.Controls.Add(chkGroup);
        bar.Controls.Add(chkExclude);
        bar.Controls.Add(lblBg);

        lvBg.Dock = DockStyle.Fill;
        HookSorting(lvBg, sortBg);
        SetBgColumns();

        page.Controls.Add(lvBg);
        AddImpactView(page, bar);
        page.Controls.Add(bar);
        return page;
    }

    private void SetBgColumns()
    {
        if (chkGroup.Checked)
            SetColumns(lvBg, sortBg, ("Process", 200, false), ("PID", 60, true), ("Threads in top", 100, true),
                ("Mcycles/s", 90, true), ("% of listed", 80, true), ("Busiest thread", 380, false));
        else
            SetColumns(lvBg, sortBg, ("Process", 180, false), ("PID", 60, true), ("TID", 60, true), ("Name", 150, false),
                ("Start (module+offset)", 280, false), ("Role", 80, false), ("Prio", 45, true), ("Boost", 50, false), ("Mcycles/s", 90, true));
        sortBg.Column = chkGroup.Checked ? 3 : 8;
        sortBg.Ascending = false;
    }

    private void StartBackground()
    {
        if (bgCts != null) { bgCts.Cancel(); return; }
        int secs = (int)numBg.Value;
        bgCts = new CancellationTokenSource();
        var cts = bgCts;
        btnBg.Text = "Stop";
        lblBg.Text = "Recording...";
        Task.Run(() =>
        {
            List<ThreadRow> rows;
            try { rows = BackgroundRecorder.Record(secs, s => BeginInvoke(new Action(() => lblBg.Text = $"Recording {s}/{secs} s")), cts.Token); }
            catch (Exception ex) { Log.Write("Background record failed: " + ex); rows = new List<ThreadRow>(); }
            BeginInvoke(new Action(() =>
            {
                bgCts = null;
                btnBg.Text = "Record";
                bgRows = rows;
                lblBg.Text = $"Done: {rows.Count} active threads.";
                PopulateBackground();
            }));
        });
    }

    private void PopulateBackground()
    {
        SetBgColumns();
        var rows = bgRows.AsEnumerable();
        if (chkExclude.Checked && target != null) rows = rows.Where(r => r.Pid != target.Pid);
        var list = rows.ToList();
        double total = Math.Max(1, list.Sum(r => r.CyclesPerSec));

        lvBg.BeginUpdate();
        try
        {
            lvBg.Items.Clear();
            if (chkGroup.Checked)
            {
                foreach (var g in list.GroupBy(r => r.Pid))
                {
                    var top = g.OrderByDescending(r => r.CyclesPerSec).First();
                    double sum = g.Sum(r => r.CyclesPerSec);
                    string label = (top.Name.Length > 0 ? $"[{top.Name}] " : "") + top.Start;
                    lvBg.Items.Add(new ListViewItem(new[]
                    {
                        top.ProcName, g.Key.ToString(), g.Count().ToString(),
                        (sum / 1e6).ToString("F1", CultureInfo.InvariantCulture),
                        (sum * 100 / total).ToString("F1", CultureInfo.InvariantCulture), label,
                    }));
                }
            }
            else
            {
                foreach (var r in list)
                    lvBg.Items.Add(new ListViewItem(new[]
                    {
                        r.ProcName, r.Pid.ToString(), r.Tid.ToString(), r.Name, r.Start, r.Role, r.Priority.ToString(), r.Boost,
                        (r.CyclesPerSec / 1e6).ToString("F1", CultureInfo.InvariantCulture),
                    }) { Tag = r });
            }
            lvBg.Sort();
        }
        finally { lvBg.EndUpdate(); }
    }
}
