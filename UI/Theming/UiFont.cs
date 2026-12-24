using System.Drawing;

namespace ThreadScope;

internal static class UiFont
{
    public static Font Current { get; private set; } = Make(true);

    public static Font Make(bool mono)
    {
        if (!mono) return new Font("Segoe UI", 9.5f);
        try
        {
            using var fonts = new System.Drawing.Text.InstalledFontCollection();
            var have = new HashSet<string>(fonts.Families.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
            foreach (var n in new[] { "JetBrainsMono Nerd Font", "JetBrainsMono NF", "JetBrainsMono Nerd Font Mono", "JetBrainsMono NFM", "JetBrains Mono" })
                if (have.Contains(n)) return new Font(n, 9f);
        }
        catch { }
        return new Font("Consolas", 9.5f);
    }

    public static Font Set(bool mono) => Current = Make(mono);
}
