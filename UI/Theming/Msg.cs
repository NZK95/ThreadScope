using System.Drawing;
using System.Windows.Forms;

namespace ThreadScope;

internal static class Msg
{
    public static DialogResult Show(IWin32Window owner, string text, string caption,
        MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.None)
    {
        using var f = new Form
        {
            Text = caption,
            Font = UiFont.Current,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
        };
        var root = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, RowCount = 2, Padding = new Padding(16) };
        if (icon == MessageBoxIcon.Warning)
            root.Controls.Add(new PictureBox { Image = SystemIcons.Warning.ToBitmap(), SizeMode = PictureBoxSizeMode.AutoSize, Margin = new Padding(0, 0, 12, 0) }, 0, 0);
        root.Controls.Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(480, 0), UseMnemonic = false }, 1, 0);

        var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Anchor = AnchorStyles.Right, Margin = new Padding(0, 18, 0, 0) };
        var results = buttons switch
        {
            MessageBoxButtons.YesNo => new[] { DialogResult.Yes, DialogResult.No },
            MessageBoxButtons.YesNoCancel => new[] { DialogResult.Yes, DialogResult.No, DialogResult.Cancel },
            _ => new[] { DialogResult.OK },
        };
        var made = results.Select(r => new Button { Text = r.ToString(), DialogResult = r, Width = 90, Height = 32, Tag = r == results[0] ? "primary" : null }).ToArray();
        for (int i = made.Length - 1; i >= 0; i--) row.Controls.Add(made[i]);
        root.Controls.Add(row, 0, 1);
        root.SetColumnSpan(row, 2);
        f.Controls.Add(root);
        f.AcceptButton = made[0];
        f.CancelButton = made[^1];
        Theme.Apply(f, Theme.IsDark);
        f.ActiveControl = made[0];
        var result = f.ShowDialog(owner);
        return results.Contains(result) ? result : results[^1];
    }
}
