using System.Drawing;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed partial class MainForm
{
    private sealed class RowOrder : System.Collections.IComparer
    {
        public readonly Dictionary<ListViewItem, int> At = new();
        public int Compare(object? a, object? b) =>
            At.GetValueOrDefault((ListViewItem)a!).CompareTo(At.GetValueOrDefault((ListViewItem)b!));
    }

    private readonly RowOrder procOrder = new();
    private readonly CheckBox chkTree = new();
    private readonly HashSet<int> collapsed = new();
    private readonly Dictionary<string, Bitmap?> icons = new(StringComparer.OrdinalIgnoreCase);
    private List<ProcRow> lastProcRows = new();

    private void SampleProcesses()
    {
        lastProcRows = procTable.Sample();
        RebuildProcList();
        if (tab == ProcessesTab) status.Text = $"{lastProcRows.Count} processes, {lastProcRows.Sum(r => r.Threads)} threads.";
    }

    private void RebuildProcList()
    {
        var words = tbProcFilter.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var byPid = new Dictionary<int, ProcRow>();
        foreach (var r in lastProcRows) byPid[r.Pid] = r;
        ProcRow? Parent(ProcRow r) =>
            r.Pid != 0 && r.Parent != r.Pid && byPid.TryGetValue(r.Parent, out var p) && p.Created <= r.Created ? p : null;

        var cols = lastProcRows.ToDictionary(r => r, r => ProcColumns.Select(c => c.Text(r)).ToArray());
        var keep = new HashSet<ProcRow>();
        foreach (var r in lastProcRows)
        {
            if (!words.All(w => cols[r].Any(c => c.Contains(w, StringComparison.OrdinalIgnoreCase)))) continue;
            keep.Add(r);
            if (chkTree.Checked && words.Length > 0)
                for (var p = Parent(r); p != null && keep.Add(p); p = Parent(p)) { }
        }

        lvProcs.BeginUpdate();
        try
        {
            var items = new Dictionary<ProcRow, ListViewItem>();
            foreach (var r in keep)
            {
                var text = cols[r];
                if (!procItems.TryGetValue(r.Pid, out var it)) procItems[r.Pid] = it = new ListViewItem(text);
                for (int i = 0; i < text.Length; i++)
                {
                    if (it.SubItems[i].Text != text[i]) it.SubItems[i].Text = text[i];
                    lvProcs.Note(i, text[i]);
                }
                it.Tag = r;
                var fore = settings.RowColors && procControl.IsChanged(r.Pid) ? Color.FromArgb(255, 196, 80) : lvProcs.ForeColor;
                if (it.ForeColor != fore) it.ForeColor = fore;
                items[r] = it;
            }

            var order = new List<ListViewItem>();
            var sorted = Comparer<ProcRow>.Create((a, b) => sortProcs.Compare(items[a], items[b]));
            if (chkTree.Checked)
            {
                var children = keep.ToLookup(r => Parent(r) is { } p && keep.Contains(p) ? p.Pid : -1);
                void Add(ProcRow r, int depth)
                {
                    var kids = children[r.Pid].ToList();
                    r.Depth = depth;
                    r.HasChildren = kids.Count > 0;
                    order.Add(items[r]);
                    if (words.Length == 0 && collapsed.Contains(r.Pid)) return;
                    foreach (var k in kids.OrderBy(k => k, sorted)) Add(k, depth + 1);
                }
                foreach (var root in children[-1].OrderBy(k => k, sorted)) Add(root, 0);
            }
            else order.AddRange(keep.OrderBy(k => k, sorted).Select(r => items[r]));

            var shown = order.ToHashSet();
            foreach (var old in lvProcs.Items.Cast<ListViewItem>().Where(i => !shown.Contains(i)).ToList()) lvProcs.Items.Remove(old);
            procOrder.At.Clear();
            for (int i = 0; i < order.Count; i++) procOrder.At[order[i]] = i;
            foreach (var it in order)
                if (it.ListView == null) lvProcs.Items.Add(it);
            lvProcs.Sort();
            foreach (var dead in procItems.Keys.Where(k => !byPid.ContainsKey(k)).ToList()) procItems.Remove(dead);
            lvProcs.ApplyContentWidths();
        }
        finally { lvProcs.EndUpdate(); }
        lvProcs.Invalidate();
    }

    private int IconSize => Math.Max(16, Font.Height);

    private Bitmap? IconOf(string path)
    {
        if (icons.TryGetValue(path, out var known)) return known;
        Bitmap? b = null;
        try
        {
            using var ico = path.Length > 0 && File.Exists(path) ? Icon.ExtractAssociatedIcon(path) : null;
            b = (ico ?? SystemIcons.Application).ToBitmap();
        }
        catch (Exception ex) { Log.Write("Icon of " + path + ": " + ex.Message); }
        return icons[path] = b;
    }

    private void DrawProcName(Graphics g, ListViewItem item, Rectangle cell, Color color)
    {
        if (item.Tag is not ProcRow r) return;
        int size = IconSize, x = cell.X + 4;
        const TextFormatFlags f = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        var state = g.Save();
        g.SetClip(cell);
        if (chkTree.Checked)
        {
            x += r.Depth * size;
            if (r.HasChildren)
                TextRenderer.DrawText(g, collapsed.Contains(r.Pid) ? "+" : "-", Font, new Rectangle(x, cell.Y, size, cell.Height), Theme.Muted,
                    f | TextFormatFlags.HorizontalCenter | TextFormatFlags.PreserveGraphicsClipping);
            x += size;
        }
        if (IconOf(r.Info.Path) is { } icon) g.DrawImage(icon, new Rectangle(x, cell.Y + (cell.Height - size) / 2, size, size));
        x += size + 6;
        TextRenderer.DrawText(g, r.Name, Font, new Rectangle(x, cell.Y, Math.Max(1, cell.Right - x - 4), cell.Height), color,
            f | TextFormatFlags.PreserveGraphicsClipping);
        g.Restore(state);
    }

    private ProcRow? MarkAt(Point pt)
    {
        var item = lvProcs.GetItemAt(pt.X, pt.Y);
        if (!chkTree.Checked || item?.Tag is not ProcRow r || !r.HasChildren || lvProcs.IsHidden(0)) return null;
        int x = item.Bounds.X + 4 + r.Depth * IconSize;
        return pt.X >= x && pt.X < x + IconSize ? r : null;
    }

    private void SetCollapsed(ProcRow r, bool value)
    {
        if (value) collapsed.Add(r.Pid); else collapsed.Remove(r.Pid);
        RebuildProcList();
    }
}
