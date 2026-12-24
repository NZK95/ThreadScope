using System.Drawing;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed class PromptForm : Form
{
    private readonly TextBox tb = new();
    public string Value => tb.Text.Trim();

    public PromptForm(string title, string label, string initial, bool dark)
    {
        Font = UiFont.Current;
        Text = title;
        Width = 520;
        Height = 170;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;

        var l = new Label { Left = 14, Top = 14, Width = 480, Text = label, Tag = "muted" };
        tb.SetBounds(14, 42, 480, 26);
        tb.Text = initial;
        tb.MaxLength = 80;
        var ok = new Button { Left = 306, Top = 86, Width = 90, Height = 32, Text = "OK", DialogResult = DialogResult.OK, Tag = "primary" };
        var cancel = new Button { Left = 404, Top = 86, Width = 90, Height = 32, Text = "Cancel", DialogResult = DialogResult.Cancel };
        AcceptButton = ok;
        CancelButton = cancel;
        Controls.Add(l); Controls.Add(tb); Controls.Add(ok); Controls.Add(cancel);
        Theme.Apply(this, dark);
        Shown += (_, _) => { tb.Focus(); tb.SelectAll(); };
    }
}
