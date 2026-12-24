using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed class BufferedListView : ListView
{
    public int LastColumnMin = 120;
    public bool SuppressFit;
    private bool fitting;
    private int[] contentW = Array.Empty<int>();

    public Action<Point>? HeaderContextMenu;
    private int headerBottom = -1;

    public readonly HashSet<string> HiddenNames = new();
    private readonly Dictionary<string, int> savedWidths = new();

    private string NameOf(int i) => Columns[i].Tag as string ?? Columns[i].Text;
    public bool IsHidden(int i) => HiddenNames.Contains(NameOf(i));
    private bool ContentSized => contentW.Any(w => w > 0);

    private int NaturalWidth(int i)
    {
        int head = TextRenderer.MeasureText(Columns[i].Text, Font, new Size(int.MaxValue, 100), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width + 34;
        return Math.Max(head, i < contentW.Length ? contentW[i] : 0);
    }

    private int LastVisible()
    {
        for (int i = Columns.Count - 1; i >= 0; i--)
            if (!IsHidden(i)) return i;
        return -1;
    }

    public void SetColumnVisible(int i, bool visible)
    {
        string name = NameOf(i);
        if (visible)
        {
            HiddenNames.Remove(name);
            Columns[i].Width = savedWidths.TryGetValue(name, out var w) && w > 0 ? w : NaturalWidth(i);
        }
        else
        {
            if (Enumerable.Range(0, Columns.Count).Count(k => !IsHidden(k)) <= 1) return;
            savedWidths[name] = Columns[i].Width;
            HiddenNames.Add(name);
            Columns[i].Width = 0;
        }
        if (ContentSized) ApplyContentWidths(); else FitLastColumn();
        Invalidate();
    }

    public void ApplyHidden()
    {
        for (int i = 0; i < Columns.Count; i++)
            if (IsHidden(i)) Columns[i].Width = 0;
        FitLastColumn();
    }

    public void Note(int col, string text)
    {
        if (col >= contentW.Length) Array.Resize(ref contentW, Columns.Count);
        if (col >= contentW.Length || text.Length == 0) return;
        int w = TextRenderer.MeasureText(text, Font, new Size(int.MaxValue, 100), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width + 20;
        if (w > contentW[col]) contentW[col] = Math.Min(w, 900);
    }

    public void ResetContentWidths() => contentW = new int[Columns.Count];

    public void ApplyContentWidths()
    {
        if (Columns.Count == 0) return;
        if (contentW.Length != Columns.Count) Array.Resize(ref contentW, Columns.Count);
        SuppressFit = true;
        try
        {
            for (int i = 0; i < Columns.Count; i++)
            {
                int w = IsHidden(i) ? 0 : NaturalWidth(i);
                if (Columns[i].Width != w) Columns[i].Width = w;
            }
            LastColumnMin = NaturalWidth(Columns.Count - 1);
        }
        finally { SuppressFit = false; }
        FitLastColumn();
    }

    public BufferedListView()
    {
        DoubleBuffered = true;
        View = View.Details;
        FullRowSelect = true;
        GridLines = false;
        MultiSelect = true;
        HideSelection = false;
        BorderStyle = BorderStyle.None;
        OwnerDraw = true;
        SmallImageList = new ImageList { ImageSize = new Size(1, 26) };
        Resize += (_, _) => FitLastColumn();
        ColumnWidthChanged += (_, e) => { if (!fitting) FitLastColumn(); };
        ColumnWidthChanging += (_, e) =>
        {
            if (IsHidden(e.ColumnIndex) && e.NewWidth > 0) { e.Cancel = true; e.NewWidth = 0; }
        };
    }

    public void FitLastColumn()
    {
        if (Columns.Count == 0 || fitting || SuppressFit) return;
        fitting = true;
        try
        {
            int last = LastVisible();
            if (last < 0) return;
            int used = 0;
            for (int i = 0; i < Columns.Count; i++)
                if (i != last) used += Columns[i].Width;
            int min = last == Columns.Count - 1 ? LastColumnMin : ContentSized ? NaturalWidth(last) : LastColumnMin;
            int w = Math.Max(min, ClientSize.Width - used);
            if (Columns[last].Width != w) Columns[last].Width = w;
        }
        finally { fitting = false; }
    }

    private const TextFormatFlags Flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                                           TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

    protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
    {
        headerBottom = e.Bounds.Bottom;
        if (IsHidden(e.ColumnIndex)) return;
        using (var b = new SolidBrush(Theme.Panel)) e.Graphics.FillRectangle(b, e.Bounds);
        using (var p = new Pen(Theme.Border)) e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
        var r = new Rectangle(e.Bounds.X + 8, e.Bounds.Y, Math.Max(1, e.Bounds.Width - 16), e.Bounds.Height);
        var fl = Flags | (e.Header != null && e.Header.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left);
        TextRenderer.DrawText(e.Graphics, e.Header?.Text ?? "", Font, r, Theme.Muted, fl);
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_CONTEXTMENU = 0x007B;
        if (m.Msg == WM_CONTEXTMENU && HeaderContextMenu != null && headerBottom >= 0)
        {
            int x = unchecked((short)(long)m.LParam);
            int y = unchecked((short)((long)m.LParam >> 16));
            if (x != -1 || y != -1)
            {
                var client = PointToClient(new Point(x, y));
                if (client.Y >= 0 && client.Y < headerBottom)
                {
                    HeaderContextMenu(new Point(x, y));
                    return;
                }
            }
        }
        base.WndProc(ref m);
    }

    protected override void OnDrawItem(DrawListViewItemEventArgs e)
    {
    }

    private Color CellColor(ListViewItem item, ListViewItem.ListViewSubItem? sub)
    {
        var c = item.UseItemStyleForSubItems || sub == null ? item.ForeColor : sub.ForeColor;
        return c.IsEmpty || c == ForeColor || c == SystemColors.WindowText ? Theme.Text : c;
    }

    public Action<Graphics, ListViewItem, Rectangle, Color>? DrawFirst;

    protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
    {
        var item = e.Item;
        if (item == null || (e.ColumnIndex < Columns.Count && IsHidden(e.ColumnIndex))) return;
        var bounds = e.Bounds;
        if (e.ColumnIndex == 0 && Columns.Count > 0) bounds = new Rectangle(bounds.X, bounds.Y, Columns[0].Width, bounds.Height);

        Color back = item.Selected ? Theme.Selection : (item.BackColor == Theme.Window || item.BackColor == Color.Empty ? Theme.Window : item.BackColor);
        using (var b = new SolidBrush(back)) e.Graphics.FillRectangle(b, bounds);

        if (e.ColumnIndex == 0 && DrawFirst != null) { DrawFirst(e.Graphics, item, bounds, CellColor(item, e.SubItem)); return; }

        var r = new Rectangle(bounds.X + 8, bounds.Y, Math.Max(1, bounds.Width - 16), bounds.Height);
        bool right = e.ColumnIndex < Columns.Count && Columns[e.ColumnIndex].TextAlign == HorizontalAlignment.Right;
        TextRenderer.DrawText(e.Graphics, e.SubItem?.Text ?? "", Font, r, CellColor(item, e.SubItem), Flags | (right ? TextFormatFlags.Right : TextFormatFlags.Left));
    }
}
