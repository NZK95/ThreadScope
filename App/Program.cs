using System.Windows.Forms;

namespace ThreadScope;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        Dbg.InstallResolver();
        Native.EnablePrivilege("SeDebugPrivilege");
        Native.EnablePrivilege("SeSystemProfilePrivilege");
        Log.Write($"CPUs={Native.CpuCount}, Environment.ProcessorCount={Environment.ProcessorCount}");

        Application.ThreadException += (_, e) =>
        {
            Log.Write("UI exception: " + e.Exception);
            MessageBox.Show("Unexpected error:\n" + e.Exception.Message + "\n\nDetails: " + Log.FilePath, "ThreadScope");
        };
        Application.Run(new MainForm());
    }
}
