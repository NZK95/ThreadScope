using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ThreadScope;

internal static class Cue
{
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);

    public static void Set(TextBox tb, string text)
    {
        void Do() { try { SendMessage(tb.Handle, 0x1501, (IntPtr)1, text); } catch { } }
        if (tb.IsHandleCreated) Do(); else tb.HandleCreated += (_, _) => Do();
    }
}
