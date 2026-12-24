using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace ThreadScope;

internal static class PathUtil
{
    private static Dictionary<string, string>? drives;

    public static string DeviceToDos(string path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        if (path.StartsWith(@"\??\", StringComparison.Ordinal)) return path.Substring(4);
        if (path.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
            return Path.Combine(Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows", path.Substring(12));
        if (!path.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase)) return path;

        if (drives == null)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (char c = 'A'; c <= 'Z'; c++)
            {
                var sb = new StringBuilder(512);
                if (Native.QueryDosDeviceW(c + ":", sb, (uint)sb.Capacity) > 0)
                    map[sb.ToString().Split('\0')[0]] = c + ":";
            }
            drives = map;
        }
        foreach (var (dev, letter) in drives)
            if (path.StartsWith(dev + @"\", StringComparison.OrdinalIgnoreCase))
                return letter + path.Substring(dev.Length);
        return path;
    }
}
