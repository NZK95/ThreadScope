namespace ThreadScope;

internal sealed class GNode
{
    public string Id = "";
    public string Title = "";
    public string Role = "";
    public uint Tid;
    public int Pid;
    public bool External;
    public double RunPct;
    public double OutPerSec, InPerSec;
    public int Col;
    public float X, Y;
}

internal sealed class GEdge
{
    public GNode From = null!, To = null!;
    public double PerSec;
    public bool Irq;
}

internal sealed class WakeGraph
{
    public List<GNode> Nodes = new();
    public List<GEdge> Edges = new();
    public const float NodeW = 210, NodeH = 42, ColW = 320, RowH = 62;
}
