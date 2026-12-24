using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ThreadScope;

internal sealed class TimelineForm : Form
{
    public TimelineForm(Inspection data)
    {
        Font = UiFont.Current;
        Text = "Timeline - " + data.Title;
        Width = 1400;
        Height = 700;
        StartPosition = FormStartPosition.CenterParent;
        KeyPreview = true;

        var line = new TimelinePanel { Dock = DockStyle.Fill, Zoomable = true };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 6, 8, 2), WrapContents = false };
        var full = new Button { Text = "Full screen (F11)", Width = 160, Height = 28 };
        var reset = new Button { Text = "Show all", Width = 100, Height = 28 };
        var help = new Label { Text = "Wheel: zoom    Drag: scroll    Right click: show all    Esc: close", AutoSize = true, Tag = "muted", Margin = new Padding(12, 9, 0, 0) };
        bar.Controls.Add(full); bar.Controls.Add(reset); bar.Controls.Add(help);
        Controls.Add(line);
        Controls.Add(bar);

        bool isFull = false;
        var before = FormWindowState.Normal;
        void Toggle()
        {
            isFull = !isFull;
            if (isFull)
            {
                before = WindowState;
                WindowState = FormWindowState.Normal;
                FormBorderStyle = FormBorderStyle.None;
                WindowState = FormWindowState.Maximized;
            }
            else
            {
                FormBorderStyle = FormBorderStyle.Sizable;
                WindowState = before;
            }
            full.Text = isFull ? "Leave full screen" : "Full screen (F11)";
        }
        full.Click += (_, _) => Toggle();
        reset.Click += (_, _) => line.ResetZoom();
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.F11) { Toggle(); e.Handled = true; }
            else if (e.KeyCode == Keys.Escape) { if (isFull) Toggle(); else Close(); e.Handled = true; }
        };

        Theme.Apply(this, Theme.IsDark);
        line.SetData(data);
        Shown += (_, _) => line.Focus();
    }
}
