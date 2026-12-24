using System.Text;

namespace ThreadScope;

internal static class PriorityInfo
{
    public static readonly string[] OffsetNames = { "Time Critical (+15)", "Highest (+2)", "Above Normal (+1)", "Normal (0)", "Below Normal (-1)", "Lowest (-2)", "Idle (-15)" };
    public static readonly int[] OffsetValues = { 15, 2, 1, 0, -1, -2, -15 };

    public static int Total(int classBase, int offset)
    {
        bool rt = classBase >= 16;
        if (offset >= 15) return rt ? 31 : 15;
        if (offset <= -15) return rt ? 16 : 1;
        return Math.Clamp(classBase + offset, rt ? 16 : 1, rt ? 31 : 15);
    }

    public static string Explain(ThreadRow r)
    {
        if (!r.HasSys || r.ProcClassBase == 0) return "";
        int cb = r.ProcClassBase;
        int predicted = Total(cb, r.Priority);
        var sb = new StringBuilder();
        sb.AppendLine("How the priority is calculated");
        sb.AppendLine($"  Process class      {r.ProcClass}");
        sb.AppendLine($"  + priority offset  {SysInfo.OffsetText(r.Priority)}");
        sb.AppendLine($"  = total priority   {predicted}" + (predicted != r.BasePriority ? $"   (kernel reports {r.BasePriority}: set directly, not via class+offset)" : ""));
        if (r.Priority == 15 || r.Priority == -15)
            sb.AppendLine("    (Time Critical / Idle are fixed levels: " + (cb >= 16 ? "31 / 16 in the real-time class" : "15 / 1 in every other class") + ")");
        int diff = r.DynPriority - r.BasePriority;
        string act;
        if (diff == 0) act = "= total priority, no boost right now";
        else if (r.DynPriority > 15 && r.BasePriority <= 15) act = "above 15: not a boost but an absolute value (NtSetInformationThread / MMCSS). 16-31 does not decay";
        else if (diff > 0) act = $"= total + {diff} boost (I/O, window, wake-up); drops one level per quantum back to {r.BasePriority}";
        else act = $"below total by {-diff}: lowered by the system or set absolutely";
        sb.AppendLine($"  Actual priority    {r.DynPriority}   {act}");
        if (r.Boost == "OFF") sb.AppendLine("  Boost is OFF for this thread: the scheduler adds no temporary boosts.");
        sb.AppendLine("  Scale: 0 idle thread | 1-15 normal, dynamic | 16-31 real-time range, fixed");
        return sb.ToString();
    }
}
