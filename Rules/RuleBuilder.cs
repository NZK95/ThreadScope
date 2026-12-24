using System.Text;

namespace ThreadScope;

internal sealed class RuleOptions
{
    public string Priority = "DEF";
    public string Affinity = "";
    public string Absolute = "";
    public string Boost = "DEF";
    public string Ideal = "";
    public bool PreferStart = true;
    public bool ModuleOnly = false;
}

internal static class RuleBuilder
{
    public static string Build(string processName, IEnumerable<ThreadRow> threads, RuleOptions o)
    {
        var sb = new StringBuilder();
        sb.Append('[').Append(processName).AppendLine("]");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string values = Values(o);
        foreach (var t in threads)
        {
            string? key = Key(t, o);
            if (key == null)
            {
                sb.AppendLine($"# tid {t.Tid}: no name and no start address, skipped");
                continue;
            }
            if (!seen.Add(key)) continue;
            sb.Append(key).Append('=').AppendLine(values);
        }
        return sb.ToString().TrimEnd();
    }

    public static string? Key(ThreadRow t, RuleOptions o)
    {
        string? start = null;
        if (t.Start.Length > 0)
            start = "start:" + (o.ModuleOnly && t.Module.Length > 0 ? t.Module : t.Start);
        string? name = t.Name.Length > 0 ? "name:" + t.Name : null;
        return o.PreferStart ? start ?? name : name ?? start;
    }

    public static string Values(RuleOptions o)
    {
        string prio = Clean(o.Priority);
        string aff = Clean(o.Affinity);
        string boost = Clean(o.Boost);
        string ideal = Clean(o.Ideal);

        var parts = new List<string> { prio, aff, boost };
        while (parts.Count > 0 && parts[^1] == "DEF") parts.RemoveAt(parts.Count - 1);
        var text = string.Join(",", parts);
        if (ideal != "DEF")
            text = text.Length == 0 ? $"DEF,DEF,DEF,Ideal={ideal}" : $"{PadTo3(parts)},Ideal={ideal}";
        return text.Length == 0 ? "DEF" : text;
    }

    private static string PadTo3(List<string> parts)
    {
        var p = new List<string>(parts);
        while (p.Count < 3) p.Add("DEF");
        return string.Join(",", p);
    }

    private static string Clean(string s)
    {
        s = (s ?? "").Trim();
        return s.Length == 0 ? "DEF" : s;
    }
}
