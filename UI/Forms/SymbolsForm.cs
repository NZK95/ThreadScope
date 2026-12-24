using System.Drawing;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed class SymbolsForm : Form
{
    private readonly TextBox tbDbg = new();
    private readonly TextBox tbSym = new();
    private readonly CheckBox chkOn = new();

    public string DbgHelpPath => tbDbg.Text.Trim();
    public string SymbolPath => tbSym.Text.Trim();
    public bool ResolveEnabled => chkOn.Checked;

    public SymbolsForm(AppSettings s)
    {
        Font = UiFont.Current;
        Text = "Symbols";
        Width = 740;
        Height = 360;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;

        var info = new Label
        {
            Left = 14, Top = 12, Width = 700, Height = 80, Tag = "muted",
            Text = "Resolves thread start addresses to function names (nvwgf2umx.dll!Function). " +
                   "Needs dbghelp.dll together with symsrv.dll: install \"Debugging Tools for Windows\" from the Windows SDK " +
                   "(or copy both files next to ThreadScope.exe). The Windows built-in dbghelp cannot download symbols. " +
                   "The first lookup in a module can take a few seconds while the PDB is downloaded.",
        };
        var l1 = new Label { Left = 14, Top = 100, Width = 300, Text = "dbghelp.dll path" };
        tbDbg.SetBounds(14, 124, 560, 26);
        tbDbg.Text = s.DbgHelpPath;
        var browse = new Button { Left = 582, Top = 122, Width = 60, Height = 30, Text = "..." };
        var auto = new Button { Left = 648, Top = 122, Width = 66, Height = 30, Text = "Detect" };
        var l2 = new Label { Left = 14, Top = 162, Width = 300, Text = "Symbol path (cache and server)" };
        tbSym.SetBounds(14, 186, 700, 26);
        tbSym.Text = s.SymbolPath;
        chkOn.Left = 14; chkOn.Top = 226; chkOn.Width = 500; chkOn.Text = "Resolve function names";
        chkOn.Checked = s.ResolveSymbols;

        var ok = new Button { Left = 530, Top = 272, Width = 90, Height = 34, Text = "OK", DialogResult = DialogResult.OK, Tag = "primary" };
        var cancel = new Button { Left = 626, Top = 272, Width = 90, Height = 34, Text = "Cancel", DialogResult = DialogResult.Cancel };
        AcceptButton = ok;
        CancelButton = cancel;

        browse.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog { Filter = "dbghelp.dll|dbghelp.dll|DLL|*.dll" };
            if (dlg.ShowDialog(this) == DialogResult.OK) tbDbg.Text = dlg.FileName;
        };
        auto.Click += (_, _) =>
        {
            var found = SymbolService.FindDbgHelp();
            if (found != null) tbDbg.Text = found;
            else Msg.Show(this, "dbghelp.dll with symsrv.dll was not found. Install the Windows SDK (Debugging Tools for Windows) " +
                                       "or put both files next to ThreadScope.exe.", "ThreadScope", MessageBoxButtons.OK);
        };

        Controls.Add(info);
        Controls.Add(l1); Controls.Add(tbDbg); Controls.Add(browse); Controls.Add(auto);
        Controls.Add(l2); Controls.Add(tbSym); Controls.Add(chkOn);
        Controls.Add(ok); Controls.Add(cancel);
        Theme.Apply(this, s.Dark);
    }
}
