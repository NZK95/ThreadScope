using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed class ColumnSorter : System.Collections.IComparer
{
    public int Column = -1;
    public bool Ascending;
    public HashSet<int> Numeric = new();
    public HashSet<int> ParenNum = new();
    public int BlankLastColumn = -1;
    public Func<ListViewItem, bool>? PinFirst;

    public int Compare(object? a, object? b)
    {
        if (Column < 0) return 0;
        var x = (ListViewItem)a!;
        var y = (ListViewItem)b!;
        if (PinFirst != null)
        {
            bool px = PinFirst(x), py = PinFirst(y);
            if (px != py) return px ? -1 : 1;
        }
        if (Column == BlankLastColumn)
        {
            bool bx = Text(x).Length == 0, by = Text(y).Length == 0;
            if (bx != by) return bx ? 1 : -1;
        }
        int r = ParenNum.Contains(Column) ? ParenValue(Text(x)).CompareTo(ParenValue(Text(y))) : Numeric.Contains(Column)
            ? Num(x).CompareTo(Num(y))
            : string.Compare(Text(x), Text(y), StringComparison.OrdinalIgnoreCase);
        return Ascending ? r : -r;
    }

    private static double ParenValue(string s)
    {
        int a = s.LastIndexOf('('), b = s.LastIndexOf(')');
        string t = a >= 0 && b > a ? s.Substring(a + 1, b - a - 1) : s;
        return double.TryParse(t.Replace("+", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.MinValue;
    }

    private string Text(ListViewItem i) => Column < i.SubItems.Count ? i.SubItems[Column].Text : "";

    private double Num(ListViewItem i) =>
        double.TryParse(Text(i), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var v) ? v : double.MinValue;
}
