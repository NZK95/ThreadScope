using System.Drawing;
using System.Windows.Forms;

namespace ThreadScope;

internal enum ThemeMode { Light, Dark, Amoled }

internal static class Theme
{
    public static ThemeMode Mode = ThemeMode.Dark;
    public static bool IsDark => Mode != ThemeMode.Light;
    private static bool Amoled => Mode == ThemeMode.Amoled;

    public static Color Window => Amoled ? Color.Black : IsDark ? Color.FromArgb(27, 27, 27) : Color.White;
    public static Color Panel => Amoled ? Color.FromArgb(8, 8, 8) : IsDark ? Color.FromArgb(36, 36, 36) : Color.FromArgb(243, 244, 247);
    public static Color Surface => Amoled ? Color.FromArgb(16, 16, 16) : IsDark ? Color.FromArgb(48, 48, 48) : Color.FromArgb(228, 231, 237);
    public static Color Hover => Amoled ? Color.FromArgb(30, 30, 30) : IsDark ? Color.FromArgb(62, 62, 62) : Color.FromArgb(214, 218, 227);
    public static Color Border => Amoled ? Color.FromArgb(34, 34, 34) : IsDark ? Color.FromArgb(64, 64, 64) : Color.FromArgb(205, 209, 218);
    public static Color Text => IsDark ? Color.FromArgb(226, 226, 226) : Color.FromArgb(30, 33, 40);
    public static Color Muted => IsDark ? Color.FromArgb(146, 146, 146) : Color.FromArgb(107, 114, 128);
    public static Color Accent => IsDark ? Color.FromArgb(76, 141, 255) : Color.FromArgb(37, 99, 235);
    public static Color AccentHover => IsDark ? Color.FromArgb(100, 158, 255) : Color.FromArgb(59, 117, 240);
    public static Color Selection => Amoled ? Color.FromArgb(24, 36, 58) : IsDark ? Color.FromArgb(46, 66, 102) : Color.FromArgb(214, 227, 255);
    public static Color Changed => Amoled ? Color.FromArgb(52, 42, 16) : IsDark ? Color.FromArgb(76, 62, 28) : Color.FromArgb(255, 236, 200);
    public static Color LowPrio => Amoled ? Color.FromArgb(58, 20, 20) : IsDark ? Color.FromArgb(84, 34, 34) : Color.FromArgb(255, 214, 214);
    public static Color HighPrio => Amoled ? Color.FromArgb(14, 46, 26) : IsDark ? Color.FromArgb(30, 72, 42) : Color.FromArgb(207, 240, 214);
    public static Color MainThread => Amoled ? Color.FromArgb(46, 24, 64) : IsDark ? Color.FromArgb(76, 44, 104) : Color.FromArgb(232, 214, 255);
    public static Color Overlay => Amoled ? Color.FromArgb(54, 18, 46) : IsDark ? Color.FromArgb(90, 30, 76) : Color.FromArgb(255, 210, 242);

    public static void Apply(Control root, ThemeMode mode)
    {
        Mode = mode;
        ApplyDarkCaption(root, IsDark);
        ApplyMenus();
        Walk(root);
    }

    public static void Apply(Control root, bool dark) => Apply(root, dark ? (Mode == ThemeMode.Light ? ThemeMode.Dark : Mode) : ThemeMode.Light);

    private static void ApplyDarkCaption(Control c, bool dark)
    {
        if (c is not Form f) return;
        void Do()
        {
            try
            {
                int v = dark ? 1 : 0;
                if (Native.DwmSetWindowAttribute(f.Handle, 20, ref v, 4) != 0)
                    Native.DwmSetWindowAttribute(f.Handle, 19, ref v, 4);
            }
            catch { }
        }
        if (f.IsHandleCreated) Do(); else f.HandleCreated += (_, _) => Do();
    }

    private static void Walk(Control c)
    {
        switch (c)
        {
            case ListView lv:
                lv.BackColor = Window;
                lv.ForeColor = Text;
                lv.Invalidate();
                SetNativeTheme(lv);
                break;
            case TextBox tb:
                tb.BackColor = Surface;
                tb.ForeColor = Text;
                tb.BorderStyle = BorderStyle.FixedSingle;
                SetNativeTheme(tb);
                break;
            case NumericUpDown nud:
                nud.BackColor = Surface;
                nud.ForeColor = Text;
                SetNativeTheme(nud);
                break;
            case ComboBox cb:
                cb.FlatStyle = FlatStyle.Flat;
                cb.BackColor = Surface;
                cb.ForeColor = Text;
                SetComboTheme(cb);
                break;
            case Button b:
                bool primary = b.Tag as string == "primary";
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderSize = 0;
                b.FlatAppearance.MouseOverBackColor = primary ? AccentHover : Hover;
                b.FlatAppearance.MouseDownBackColor = primary ? Accent : Border;
                b.BackColor = primary ? Accent : Surface;
                b.ForeColor = primary ? Color.White : Text;
                b.Cursor = Cursors.Hand;
                int need = TextRenderer.MeasureText(b.Text, b.Font).Width + 16;
                if (b.Parent is FlowLayoutPanel && b.Width < need) b.Width = need;
                break;
            case CheckBox ck:
                ck.BackColor = Panel;
                ck.ForeColor = Text;
                break;
            case LinkLabel link:
                link.BackColor = Color.Transparent;
                link.LinkColor = link.VisitedLinkColor = Accent;
                link.ActiveLinkColor = AccentHover;
                break;
            case Label lb:
                lb.BackColor = Color.Transparent;
                lb.ForeColor = lb.Tag as string == "muted" ? Muted : Text;
                break;
            default:
                c.BackColor = c.Tag as string == "window" ? Window : Panel;
                c.ForeColor = Text;
                if (c is ScrollableControl { AutoScroll: true }) SetNativeTheme(c);
                break;
        }
        foreach (Control child in c.Controls) Walk(child);
    }

    private static void ApplyMenus()
    {
        ToolStripManager.Renderer = new ThemedMenuRenderer();
        if (Environment.OSVersion.Version.Build < 18362) return;
        try
        {
            Native.SetPreferredAppMode(IsDark ? 2 : 3);
            Native.FlushMenuThemes();
        }
        catch { }
    }

    private static void SetComboTheme(ComboBox cb)
    {
        void Do()
        {
            try
            {
                Native.SetWindowTheme(cb.Handle, IsDark ? "DarkMode_CFD" : "CFD", null);
                var info = new Native.COMBOBOXINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.COMBOBOXINFO>() };
                if (Native.GetComboBoxInfo(cb.Handle, ref info))
                    Native.SetWindowTheme(info.hwndList, IsDark ? "DarkMode_Explorer" : "Explorer", null);
            }
            catch { }
        }
        if (cb.IsHandleCreated) Do(); else cb.HandleCreated += (_, _) => Do();
    }

    private static void SetNativeTheme(Control c)
    {
        bool dark = IsDark;
        void Do()
        {
            try { Native.SetWindowTheme(c.Handle, dark ? "DarkMode_Explorer" : "Explorer", null); }
            catch { }
        }
        if (c.IsHandleCreated) Do(); else c.HandleCreated += (_, _) => Do();
    }
}
