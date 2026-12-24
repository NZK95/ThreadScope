using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ThreadScope;

internal class ProcItem
{
    public int Pid;
    public string Name = "";
    public override string ToString() => $"{Name} ({Pid})";
}
