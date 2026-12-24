namespace ThreadScope;

internal static class Log
{
    private static readonly object Gate = new();
    public static string FilePath { get; } = Path.Combine(AppContext.BaseDirectory, "threadscope.log");

    public static void Write(string text)
    {
        try
        {
            lock (Gate)
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {text}{Environment.NewLine}");
        }
        catch { }
    }
}
