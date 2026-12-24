namespace ThreadScope;

internal sealed class AppSettings
{
    public bool Dark = true;
    public ThemeMode Theme = ThemeMode.Dark;
    public bool BottomPanelVisible = true;
    public bool ThreadDetailVisible = true;
    public bool CaptureExtra = true;
    public bool RowColors = true;
    public string DbgHelpPath = "";
    public string SymbolPath = @"SRV*C:\Symbols*https://msdl.microsoft.com/download/symbols";
    public bool ResolveSymbols = true;
    public bool MonoFont = true;
    public bool RestoreOnExit = true;
    public bool CaptureStacks = false;
    public bool CaptureIntr = true;
    public int EtwSeconds = 15;
    public int BgSeconds = 10;
    public string LastProcess = "";
    public bool ProcessTree = true;
    public string HiddenProcessColumns = "Parent PID|Mcycles/s|Base priority|Kernel %|Session|Started|Command line";
    public string HiddenThreadColumns = "";
    public HashSet<string> Favorites = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Notes = new(StringComparer.OrdinalIgnoreCase);

    private static string FilePath => Path.Combine(AppContext.BaseDirectory, "threadscope.settings.txt");

    public static AppSettings Load()
    {
        var s = new AppSettings();
        bool sawTheme = false, sawDetail = false;
        try
        {
            if (!File.Exists(FilePath)) return s;
            foreach (var raw in File.ReadAllLines(FilePath))
            {
                int i = raw.IndexOf('=');
                if (i <= 0) continue;
                string k = raw.Substring(0, i).Trim();
                string v = raw.Substring(i + 1).Trim();
                switch (k.ToLowerInvariant())
                {
                    case "dark": s.Dark = v != "0"; break;
                    case "theme":
                        sawTheme = true;
                        s.Theme = v.Equals("amoled", StringComparison.OrdinalIgnoreCase) ? ThemeMode.Amoled
                                : v.Equals("light", StringComparison.OrdinalIgnoreCase) ? ThemeMode.Light : ThemeMode.Dark;
                        break;
                    case "bottompanelvisible": s.BottomPanelVisible = v != "0"; break;
                    case "threaddetailvisible": s.ThreadDetailVisible = v != "0"; sawDetail = true; break;
                    case "rowcolors": s.RowColors = v != "0"; break;
                    case "captureextra": s.CaptureExtra = v != "0"; break;
                    case "dbghelppath": s.DbgHelpPath = v; break;
                    case "symbolpath": if (v.Length > 0) s.SymbolPath = v; break;
                    case "resolvesymbols": s.ResolveSymbols = v != "0"; break;
                    case "monofont": s.MonoFont = v != "0"; break;
                    case "restoreonexit": s.RestoreOnExit = v != "0"; break;
                    case "capturestacks": s.CaptureStacks = v == "1"; break;
                    case "captureintr": s.CaptureIntr = v != "0"; break;
                    case "etwseconds": if (int.TryParse(v, out var e)) s.EtwSeconds = Math.Clamp(e, 5, 120); break;
                    case "bgseconds": if (int.TryParse(v, out var b)) s.BgSeconds = Math.Clamp(b, 3, 120); break;
                    case "lastprocess": s.LastProcess = v; break;
                    case "processtree": s.ProcessTree = v != "0"; break;
                    case "hiddenprocesscolumns": s.HiddenProcessColumns = v; break;
                    case "hiddenthreadcolumns": s.HiddenThreadColumns = v; break;
                    case "fav": if (v.Length > 0) s.Favorites.Add(v); break;
                    case "note":
                    {
                        int tab = v.IndexOf('\t');
                        if (tab > 0 && tab < v.Length - 1) s.Notes[v.Substring(0, tab)] = v.Substring(tab + 1).Trim();
                        break;
                    }
                }
            }
        }
        catch (Exception ex) { Log.Write("Settings load failed: " + ex.Message); }
        if (!sawTheme) s.Theme = s.Dark ? ThemeMode.Dark : ThemeMode.Light;
        s.Dark = s.Theme != ThemeMode.Light;
        if (!sawDetail) s.ThreadDetailVisible = s.BottomPanelVisible;
        return s;
    }

    public void Save()
    {
        try
        {
            File.WriteAllLines(FilePath, new[]
            {
                $"Dark={(Dark ? 1 : 0)}",
                $"Theme={Theme}",
                $"BottomPanelVisible={(BottomPanelVisible ? 1 : 0)}",
                $"ThreadDetailVisible={(ThreadDetailVisible ? 1 : 0)}",
                $"CaptureExtra={(CaptureExtra ? 1 : 0)}",
                $"RowColors={(RowColors ? 1 : 0)}",
                $"DbgHelpPath={DbgHelpPath}",
                $"SymbolPath={SymbolPath}",
                $"ResolveSymbols={(ResolveSymbols ? 1 : 0)}",
                $"MonoFont={(MonoFont ? 1 : 0)}",
                $"RestoreOnExit={(RestoreOnExit ? 1 : 0)}",
                $"CaptureStacks={(CaptureStacks ? 1 : 0)}",
                $"CaptureIntr={(CaptureIntr ? 1 : 0)}",
                $"EtwSeconds={EtwSeconds}",
                $"BgSeconds={BgSeconds}",
                $"LastProcess={LastProcess}",
                $"HiddenThreadColumns={HiddenThreadColumns}",
                $"HiddenProcessColumns={HiddenProcessColumns}",
                $"ProcessTree={(ProcessTree ? 1 : 0)}",
            }.Concat(Favorites.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).Select(f => "Fav=" + f))
             .Concat(Notes.OrderBy(n => n.Key, StringComparer.OrdinalIgnoreCase).Select(n => "Note=" + n.Key + "\t" + n.Value))
             );
        }
        catch (Exception ex) { Log.Write("Settings save failed: " + ex.Message); }
    }
}
