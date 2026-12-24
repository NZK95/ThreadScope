using System.Globalization;
using System.Text.Json;
using System.Text;

namespace ThreadScope;

internal sealed class ThreadMetrics
{
    public uint Tid;
    public string Key = "";
    public string Title = "";
    public string Role = "";
    public string Setup = "";
    public double Seconds;
    public double RunMs, RunCorePct, ReadyPct, AsleepPct, SwitchInsPerSec;
    public double SliceAvgUs, SliceP99Us;
    public double StopsPreemptedPct, PreemptedPerSec;
    public double LatAvgUs, LatP95Us, LatP99Us, LatMaxUs;
    public double PwPerSec, PwAvgUs, PwP99Us, PwMaxUs, PwMsPerSec;
    public double SleepAvgUs;
    public double MigrationsPct, MigrationsPerSec, FromIdlePct, ToIdlePct;
    public double WakesInPerSec, WakesOutPerSec;
    public double IsrMsPerSec, DpcMsPerSec, PreemptsCausedPerSec;
    public int Prio;
    public double[] CoreRunMs = Array.Empty<double>();
}

internal sealed class RecordingSnapshot
{
    public string Id = "";
    public string Label = "";
    public DateTime Time;
    public double Seconds;
    public int CpuCount;
    public int Pid;
    public string Process = "";
    public Dictionary<string, ThreadMetrics> Threads = new();

    [System.Text.Json.Serialization.JsonIgnore]
    public string Display => $"{Label}   ({Time:dd.MM HH:mm:ss}, {Seconds:F0} s, {Process})";
}
