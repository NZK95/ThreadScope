using System.Globalization;
using System.Text;

namespace ThreadScope;

internal sealed class InspSection
{
    public string Title = "";
    public string Note = "";
    public (string Text, int Width, bool Numeric)[] Cols = Array.Empty<(string, int, bool)>();
    public List<string[]> Rows = new();
    public List<bool> HighlightFirstCol = new();

    public void AddRow(string[] cells, bool highlight = false)
    {
        Rows.Add(cells);
        HighlightFirstCol.Add(highlight);
    }
}

internal sealed class Inspection
{
    public uint Tid;
    public string Title = "";
    public double Seconds;
    public double[] RunPct = Array.Empty<double>();
    public double[] MaxWaitUs = Array.Empty<double>();
    public int[] Preempts = Array.Empty<int>();
    public List<InspSection> Sections = new();
}
