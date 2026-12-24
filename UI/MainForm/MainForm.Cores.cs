using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed partial class MainForm
{
    private readonly CoreSampler coreSampler = new();
    private readonly CoreLive coreLive = new();
    private readonly ThreadNames coreNames = new();
    private readonly CoreCards coreCards = new();
    private readonly Panel coreCardPanel = new();
    private readonly Panel coreDetails = new();
    private readonly CheckBox chkCoreLive = new() { Text = "Live threads and interrupts (ETW)", AutoSize = true, Checked = true };
    private readonly CheckBox chkCorePause = new() { Text = "Pause", AutoSize = true };
    private readonly Label lblCoreStatus = new() { AutoSize = true, Tag = "muted" };
    private readonly Label lblCoreHeader = new();
    private readonly BufferedListView lvCoreThreads = new(), lvCorePairs = new(), lvCoreIntr = new();
    private readonly Label capCoreThreads = new(), capCorePairs = new(), capCoreIntr = new();
    private readonly System.Windows.Forms.Timer coreTimer = new();
    private LiveSnapshot? coreLastSnap;
    private bool coreLiveOn;
    private bool coreLiveWanted;
    private ModuleMap? coreKernelMap;
    private DateTime coreKernelMapAt = DateTime.MinValue;
    private int coreSelected;

    private Panel BuildCoresPage()
    {
        var page = new Panel();

        var bar = Toolbar();
        chkCoreLive.Margin = new Padding(8, 9, 16, 0);
        chkCorePause.Margin = new Padding(0, 9, 16, 0);
        lblCoreStatus.Margin = new Padding(0, 11, 0, 0);
        bar.Controls.Add(chkCoreLive);
        bar.Controls.Add(chkCorePause);
        bar.Controls.Add(lblCoreStatus);

        coreDetails.Dock = DockStyle.Bottom;
        coreDetails.Height = 320;
        lblCoreHeader.Dock = DockStyle.Top;
        lblCoreHeader.Height = 26;
        lblCoreHeader.Padding = new Padding(10, 5, 0, 0);

        SetupCoreList(lvCoreThreads, capCoreThreads, "Threads on this core (last second)");
        SetupCoreList(lvCorePairs, capCorePairs, "Who wins the core (kicked a running thread off)");
        SetupCoreList(lvCoreIntr, capCoreIntr, "Interrupts that hit this core");
        SetColumns(lvCoreThreads, new ColumnSorter(),
            ("Thread", 190, false), ("Process", 120, false), ("Prio", 44, true), ("Run ms", 66, true), ("Share %", 66, true),
            ("In", 50, true), ("Won", 50, true), ("Lost", 50, true), ("Max wait us", 90, true));
        SetColumns(lvCorePairs, new ColumnSorter(), ("Winner", 200, false), ("Loser", 200, false), ("Times", 56, true), ("Winner priority was", 170, false));
        SetColumns(lvCoreIntr, new ColumnSorter(), ("Kind", 70, false), ("Driver", 140, false), ("Class", 70, false), ("Count/s", 64, true), ("us/s", 64, true), ("Max us", 64, true));
        coreDetails.Controls.Add(lvCoreThreads);
        coreDetails.Controls.Add(lvCorePairs);
        coreDetails.Controls.Add(lvCoreIntr);
        coreDetails.Controls.Add(capCoreThreads);
        coreDetails.Controls.Add(capCorePairs);
        coreDetails.Controls.Add(capCoreIntr);
        coreDetails.Controls.Add(lblCoreHeader);
        coreDetails.Resize += (_, _) => LayoutCoreDetails();

        coreCardPanel.Dock = DockStyle.Fill;
        coreCardPanel.AutoScroll = true;
        coreCards.Left = 0; coreCards.Top = 0;
        coreCards.Samples = coreSampler.Cores;
        coreCards.Names = coreNames;
        coreCards.CoreSelected += i => { coreSelected = i; RefreshCores(); };
        coreCardPanel.Controls.Add(coreCards);
        coreCardPanel.Resize += (_, _) => FitCoreCards();

        page.Controls.Add(coreCardPanel);
        page.Controls.Add(coreDetails);
        page.Controls.Add(bar);

        coreTimer.Interval = 1000;
        coreTimer.Tick += (_, _) => CoreTick();
        chkCoreLive.CheckedChanged += (_, _) => { coreLiveWanted = chkCoreLive.Checked; if (coreLiveWanted) StartCoreLive(); else StopCoreLive(); };
        chkCoreLive.Checked = true;
        coreLiveWanted = true;
        return page;
    }

    private static void SetupCoreList(BufferedListView lv, Label cap, string text)
    {
        lv.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        lv.LastColumnMin = 40;
        cap.Text = text; cap.Height = 22; cap.Tag = "muted";
    }

    private void LayoutCoreDetails()
    {
        int top = lblCoreHeader.Height;
        int w = coreDetails.ClientRectangle.Width, h = coreDetails.ClientRectangle.Height - top;
        int w1 = (int)(w * 0.43), w2 = (int)(w * 0.32), w3 = w - w1 - w2;
        capCoreThreads.SetBounds(0, top, w1, 22); lvCoreThreads.SetBounds(0, top + 22, w1, h - 22);
        capCorePairs.SetBounds(w1, top, w2, 22); lvCorePairs.SetBounds(w1, top + 22, w2, h - 22);
        capCoreIntr.SetBounds(w1 + w2, top, w3, 22); lvCoreIntr.SetBounds(w1 + w2, top + 22, w3, h - 22);
    }

    private void FitCoreCards()
    {
        coreCards.Width = Math.Max(300, coreCardPanel.ClientRectangle.Width);
        coreCards.Height = Math.Max(coreCardPanel.ClientRectangle.Height, coreCards.WantedHeight);
        coreCards.Invalidate();
    }

    private void CoresTabShown(bool shown)
    {
        if (shown)
        {
            coreSampler.Sample();
            if (coreLiveWanted) StartCoreLive();
            coreTimer.Start();
            LayoutCoreDetails();
            FitCoreCards();
            RefreshCores();
        }
        else
        {
            coreTimer.Stop();
            StopCoreLive();
        }
    }

    private void StartCoreLive()
    {
        if (coreLiveOn) return;
        string err = coreLive.Start();
        coreLiveOn = err.Length == 0;
        if (!coreLiveOn) { chkCoreLive.Checked = false; lblCoreStatus.Text = err; coreCards.LiveNote = "Live threads off. " + err; }
        else lblCoreStatus.Text = coreSampler.FreqSource;
    }

    private void StopCoreLive()
    {
        if (!coreLiveOn) return;
        coreLive.Dispose();
        coreLiveOn = false;
        coreCards.Live = null;
        coreLastSnap = null;
        coreCards.LiveNote = "Live threads off.";
    }

    private void CoreTick()
    {
        if (chkCorePause.Checked) return;
        coreSampler.Sample();
        if (coreLiveOn && !coreLive.Running)
        {
            coreLiveOn = false;
            chkCoreLive.Checked = false;
            lblCoreStatus.Text = "Live ETW stopped: another program (or an ETW recording) took the kernel trace.";
            coreCards.Live = null; coreLastSnap = null;
        }
        if (coreLiveOn)
        {
            coreLastSnap = coreLive.Take();
            var unknown = coreLastSnap.Cores.SelectMany(c => c.Cur != 0 ? c.Threads.Keys.Append(c.Cur) : c.Threads.Keys).Distinct();
            coreNames.Refresh(unknown);
            coreCards.Live = coreLastSnap.Cores;
            coreCards.LiveSeconds = coreLastSnap.Seconds;
        }
        else lblCoreStatus.Text = lblCoreStatus.Text.Length == 0 ? coreSampler.FreqSource : lblCoreStatus.Text;
        RefreshCores();
    }

    private void RefreshCores()
    {
        coreCards.Invalidate();
        if (coreSelected >= coreSampler.Cores.Length) coreSelected = 0;
        var s = coreSampler.Cores.Length > 0 ? coreSampler.Cores[coreSelected] : default;
        var snap = coreLastSnap;
        double secs = snap?.Seconds ?? 1;
        lblCoreHeader.Text = coreSampler.Cores.Length == 0 ? "" :
            $"CPU {coreSelected}:  load {s.Load:F0}%  (user {s.User:F0}  kernel {s.Kernel:F0}  DPC {s.Dpc:F1}  ISR {s.Isr:F1})   " +
            (s.MHz > 0 ? $"{s.MHz / 1000.0:F2} GHz   " : "") + $"{CoreCards.FormatRate(s.IntPerSec)} interrupts/s";

        lvCoreThreads.BeginUpdate(); lvCorePairs.BeginUpdate(); lvCoreIntr.BeginUpdate();
        lvCoreThreads.Items.Clear(); lvCorePairs.Items.Clear(); lvCoreIntr.Items.Clear();
        if (snap != null && coreSelected < snap.Cores.Length)
        {
            var c = snap.Cores[coreSelected];
            foreach (var (tid, t) in c.Threads.Where(kv => kv.Key != 0).OrderByDescending(kv => kv.Value.RunUs).Take(40).Select(kv => (kv.Key, kv.Value)))
            {
                string nm = coreNames.Name(tid);
                lvCoreThreads.Items.Add(new ListViewItem(new[]
                {
                    nm.Length > 0 ? $"{nm} ({tid})" : tid.ToString(), coreNames.Process(tid), t.Prio.ToString(), (t.RunUs / 1000.0).ToString("F1"),
                    (100.0 * t.RunUs / (secs * 1_000_000.0)).ToString("F1"), t.SwitchIns.ToString(), t.Won.ToString(), t.Lost.ToString(), t.MaxWaitUs.ToString(),
                }));
            }
            foreach (var (key, p) in c.Pairs.OrderByDescending(kv => kv.Value.Count).Take(40).Select(kv => (kv.Key, kv.Value)))
            {
                uint win = (uint)(key >> 32), lose = (uint)key;
                int tot = Math.Max(1, p.Count);
                lvCorePairs.Items.Add(new ListViewItem(new[]
                {
                    coreNames.Label(win), coreNames.Label(lose), p.Count.ToString(),
                    $"higher {100 * p.Higher / tot}%  equal {100 * p.Equal / tot}%  lower {100 * p.Lower / tot}%",
                }));
            }
            ResolveCoreKernelMap(c);
            foreach (var (key, li) in c.Intr.OrderByDescending(kv => kv.Value.Us).Take(40).Select(kv => (kv.Key, kv.Value)))
            {
                string module = "", cls = "";
                var m = coreKernelMap?.Find(key.Routine);
                if (m != null) { module = m.Name; cls = DriverClass.Of(module); }
                lvCoreIntr.Items.Add(new ListViewItem(new[]
                {
                    key.Kind == 0 ? "ISR" : key.Kind == 2 ? "Timer DPC" : "DPC", module.Length > 0 ? module : $"0x{key.Routine:X}", cls,
                    (li.Count / secs).ToString("F0"), (li.Us / secs).ToString("F0"), li.MaxUs.ToString(),
                }));
            }
        }
        lvCoreThreads.EndUpdate(); lvCorePairs.EndUpdate(); lvCoreIntr.EndUpdate();
    }

    private void ResolveCoreKernelMap(LiveCore c)
    {
        if (c.Intr.Count == 0) return;
        bool stale = coreKernelMap == null || (DateTime.UtcNow - coreKernelMapAt).TotalSeconds > 120;
        if (!stale) return;
        try { coreKernelMap = ModuleMap.ForKernel(); coreKernelMapAt = DateTime.UtcNow; } catch { }
    }
}
