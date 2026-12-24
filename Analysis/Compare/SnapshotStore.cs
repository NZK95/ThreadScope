using System.Globalization;
using System.Text.Json;
using System.Text;

namespace ThreadScope;

internal static class SnapshotStore
{
    private const int MaxFiles = 40;
    public static string Dir { get; } = Path.Combine(AppContext.BaseDirectory, "recordings");
    private static readonly JsonSerializerOptions Opt = new() { IncludeFields = true, WriteIndented = false };

    public static List<RecordingSnapshot> LoadAll()
    {
        var list = new List<RecordingSnapshot>();
        try
        {
            if (!Directory.Exists(Dir)) return list;
            foreach (var f in Directory.GetFiles(Dir, "*.json"))
            {
                try
                {
                    var s = JsonSerializer.Deserialize<RecordingSnapshot>(File.ReadAllText(f), Opt);
                    if (s != null && s.Threads.Count > 0) { s.Id = Path.GetFileNameWithoutExtension(f); list.Add(s); }
                }
                catch (Exception ex) { Log.Write("Recording file " + f + ": " + ex.Message); }
            }
        }
        catch (Exception ex) { Log.Write("Recordings load failed: " + ex.Message); }
        return list.OrderByDescending(s => s.Time).ToList();
    }

    public static void Save(RecordingSnapshot s)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            if (s.Id.Length == 0) s.Id = s.Time.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            File.WriteAllText(Path.Combine(Dir, s.Id + ".json"), JsonSerializer.Serialize(s, Opt));
            var files = new DirectoryInfo(Dir).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            foreach (var old in files.Skip(MaxFiles)) { try { old.Delete(); } catch { } }
        }
        catch (Exception ex) { Log.Write("Recording save failed: " + ex.Message); }
    }

    public static void Delete(RecordingSnapshot s)
    {
        try { File.Delete(Path.Combine(Dir, s.Id + ".json")); } catch (Exception ex) { Log.Write("Recording delete failed: " + ex.Message); }
    }
}
