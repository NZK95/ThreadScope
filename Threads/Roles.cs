namespace ThreadScope;

internal static class Roles
{
    private static readonly string[] GpuModules =
        { "nvwgf2um", "nvlddmkm", "nvoglv", "amdxx", "atidxx", "aticfx", "amdvlk", "igd10", "igd11", "igd12", "igdumd", "dxgi", "d3d11", "d3d12", "vulkan" };
    private static readonly string[] InputModules =
        { "win32u", "user32", "inputhost", "windows.gaming.input", "hid", "dinput", "xinput", "rawinput", "textinputframework" };
    private static readonly string[] AudioModules =
        { "dsound", "audioses", "mmdevapi", "xaudio", "fmod", "wwise", "audioeng", "wasapi", "openal", "bass", "avrt" };
    private static readonly string[] NetModules =
        { "ws2_32", "mswsock", "winhttp", "wininet", "steamnetworking", "steam_api", "eossdk", "raknet", "enet" };
    private static readonly string[] OverlayModules =
    {
        "easyanticheat", "eac_",
        "beservice", "bedaemon", "bedrv", "beclient", "battleye",
        "vgc", "vguard", "vgk",
        "discordhook", "discord_overlay", "discordoverlay",
        "gameoverlayrenderer", "steamoverlay",
        "rtsshooks", "rtss",
        "nvoverlay", "nvspcap", "nvcplui",
        "reshade",
    };

    private static readonly (string[] Words, string Role)[] NameRules =
    {
        (new[] { "render", "rhi", "present", "swapchain", "gfx", "gpu", "d3d", "vulkan", "draw" }, "Render"),
        (new[] { "audio", "sound", "fmod", "wwise", "mixer", "xaudio" }, "Audio"),
        (new[] { "input", "hid", "mouse", "keyboard", "pointer", "raw" }, "Input"),
        (new[] { "net", "socket", "recv", "rakn", "steamnet", "packet", "http" }, "Network"),
        (new[] { "load", "stream", "async", "file", "disk", "io " }, "IO"),
        (new[] { "worker", "job", "task", "pool", "thread pool", "tbb", "fiber" }, "Worker"),
        (new[] { "main", "game thread", "gamethread", "update", "simulation" }, "Main"),
    };

    public static void Assign(List<ThreadRow> rows)
    {
        if (rows.Count == 0) return;

        var groups = rows.Where(r => r.Start.Length > 0).GroupBy(r => r.Start).ToDictionary(g => g.Key, g => g.Count());
        double max = rows.Max(r => r.CyclesPerSec);
        var earliest = rows.Where(r => r.Created > 0).OrderBy(r => r.Created).FirstOrDefault();

        foreach (var r in rows)
        {
            string why = "";
            string role = ByName(r.Name, out why);
            if (role.Length == 0) role = ByModule(r.Module, out why);
            if (role.Length == 0 && r.Start.Length > 0 && groups.TryGetValue(r.Start, out int n) && n >= 4) { role = "Worker"; why = $"{n} threads start at the same address"; }
            if (role.Length == 0 && earliest != null && ReferenceEquals(r, earliest)) { role = "Main"; why = "earliest created thread of the process"; }
            if (role.Length == 0 && max > 0 && r.CyclesPerSec < max * 0.001 && r.CyclesPerSec < 200_000) { role = "Idle"; why = "almost no CPU time"; }
            r.Role = role;
            r.RoleWhy = why;
        }
    }

    private static string ByName(string name, out string why)
    {
        why = "";
        if (name.Length == 0) return "";
        string n = name.ToLowerInvariant();
        foreach (var (words, role) in NameRules)
            foreach (var w in words)
                if (n.Contains(w)) { why = $"thread name contains \"{w}\""; return role; }
        return "";
    }

    private static string ByModule(string module, out string why)
    {
        why = "";
        if (module.Length == 0) return "";
        string m = module.ToLowerInvariant();
        why = $"start module {module}";
        if (OverlayModules.Any(m.Contains)) return "Anti-cheat/Overlay";
        if (GpuModules.Any(m.Contains)) return "GPU driver";
        if (InputModules.Any(m.Contains)) return "Input";
        if (AudioModules.Any(m.Contains)) return "Audio";
        if (NetModules.Any(m.Contains)) return "Network";
        why = "";
        return "";
    }

    public static Dictionary<uint, (string Role, string Why)> RefineFromEtw(EtwResult r, int pid, IReadOnlyDictionary<uint, string> currentRoles)
    {
        var result = new Dictionary<uint, (string Role, string Why)>();
        double secs = Math.Max(1, r.Seconds);
        int minEdge = (int)Math.Max(20, secs * 2);

        var run = new Dictionary<uint, double>();
        uint mainTid = 0;
        double mainRun = 0;
        foreach (var (tid, st) in r.Stats)
        {
            if (tid == 0 || r.PidOf(tid) != pid) continue;
            double share = st.RunUs.Take(r.CpuCount).Sum() / 1e6 / secs;
            run[tid] = share;
            if (share > mainRun) { mainRun = share; mainTid = tid; }
        }
        if (mainRun < 0.3) mainTid = 0;

        int dwmPid = r.ProcNames.Where(k => string.Equals(k.Value, "dwm.exe", StringComparison.OrdinalIgnoreCase)).Select(k => k.Key).FirstOrDefault();
        var inE = new Dictionary<uint, Dictionary<uint, int>>();
        var outE = new Dictionary<uint, Dictionary<uint, int>>();
        var toDwm = new Dictionary<uint, int>();
        var fromDwm = new Dictionary<uint, int>();
        foreach (var (key, count) in r.Edges)
        {
            uint waker = (uint)(key >> 32), wakee = (uint)(key & 0xFFFFFFFF);
            int wakerPid = waker == 0 ? 0 : r.PidOf(waker), wakeePid = r.PidOf(wakee);
            if (wakeePid == pid)
            {
                if (!inE.TryGetValue(wakee, out var d)) inE[wakee] = d = new Dictionary<uint, int>();
                d[waker] = d.GetValueOrDefault(waker) + count;
                if (dwmPid > 0 && wakerPid == dwmPid) fromDwm[wakee] = fromDwm.GetValueOrDefault(wakee) + count;
            }
            if (wakerPid == pid && waker != 0)
            {
                if (!outE.TryGetValue(waker, out var d)) outE[waker] = d = new Dictionary<uint, int>();
                d[wakee] = d.GetValueOrDefault(wakee) + count;
                if (dwmPid > 0 && wakeePid == dwmPid) toDwm[waker] = toDwm.GetValueOrDefault(waker) + count;
            }
        }

        var irq = new Dictionary<uint, Dictionary<string, int>>();
        foreach (var tid in run.Keys)
        {
            if (!r.Deep.TryGetValue(tid, out var dp) || dp.IrqWakes.Count == 0) continue;
            var d = new Dictionary<string, int>();
            foreach (var (k, n) in dp.IrqWakes)
            {
                string cls = r.Routines.TryGetValue(k, out var rs) && rs.Class.Length > 0 ? rs.Class : "Other";
                d[cls] = d.GetValueOrDefault(cls) + n;
            }
            irq[tid] = d;
        }

        bool Active(uint tid) => run.GetValueOrDefault(tid) >= 0.001 ||
            (r.Stats.TryGetValue(tid, out var s0) && (s0.WakesIn + s0.WakesOut) >= secs * 2);

        int Fan(Dictionary<uint, Dictionary<uint, int>> m, uint tid) =>
            m.TryGetValue(tid, out var d) ? d.Count(kv => kv.Key != 0 && kv.Key != tid && r.PidOf(kv.Key) == pid && kv.Value >= minEdge) : 0;

        var gpuWoken = new HashSet<uint>();
        var assigned = new HashSet<uint>();
        foreach (var tid in run.Keys)
        {
            if (!Active(tid)) continue;
            r.Stats.TryGetValue(tid, out var st);
            string baseRole = currentRoles.TryGetValue(tid, out var b) ? b : "";
            int totalIn = st?.WakesIn ?? 0;

            if (tid == mainTid)
            {
                int toWorkers = Fan(outE, tid);
                bool input = baseRole == "Input" || fromDwm.GetValueOrDefault(tid) >= minEdge ||
                             (irq.TryGetValue(tid, out var mi) && mi.GetValueOrDefault("USB/HID") >= 5);
                string why = $"busiest thread: {run[tid] * 100:F0}% of one core, wakes {toWorkers} game thread(s)";
                if (toDwm.GetValueOrDefault(tid) >= minEdge) why += $", wakes dwm.exe {toDwm[tid] / secs:F0}/s (it also presents)";
                if (input) why += "; receives input / window events";
                result[tid] = (input ? "Main/UI + Input" : "Main/UI", why);
                assigned.Add(tid);
                continue;
            }

            if (irq.TryGetValue(tid, out var byCls) && totalIn >= 20)
            {
                var top = byCls.OrderByDescending(k => k.Value).First();
                if (top.Value >= totalIn * 0.5 || top.Value >= totalIn * 0.3 && top.Value >= 200)
                {
                    string role = top.Key switch
                    {
                        "GPU" => "Woken by GPU DPC",
                        "Network" => "Woken by network DPC",
                        "Audio" => "Audio (woken by audio DPC)",
                        "USB/HID" => "Input (woken by USB/HID DPC)",
                        "Storage" => "Woken by storage DPC",
                        _ => "Woken by DPC/ISR",
                    };
                    result[tid] = (role, $"{top.Value * 100 / totalIn}% of its wake-ups ({top.Value}x) come from {top.Key} driver interrupt routines");
                    if (top.Key == "GPU") gpuWoken.Add(tid);
                    assigned.Add(tid);
                    continue;
                }
            }

            double dwmRate = (toDwm.GetValueOrDefault(tid) + fromDwm.GetValueOrDefault(tid)) / secs;
            if (dwmRate >= 10)
            {
                result[tid] = ("Present", $"exchanges {dwmRate:F0} wake-ups/s with dwm.exe (frame hand-off to the compositor)");
                assigned.Add(tid);
            }
        }

        foreach (var tid in run.Keys)
        {
            if (assigned.Contains(tid) || !Active(tid)) continue;
            string baseRole = currentRoles.TryGetValue(tid, out var b) ? b : "";
            int toGpu = outE.TryGetValue(tid, out var o) ? o.Where(k => gpuWoken.Contains(k.Key)).Sum(k => k.Value) : 0;
            int fromGpu = inE.TryGetValue(tid, out var i2) ? i2.Where(k => gpuWoken.Contains(k.Key)).Sum(k => k.Value) : 0;
            if (toGpu + fromGpu >= minEdge)
            {
                result[tid] = ("GPU queue/submit", $"{toGpu + fromGpu} wake-ups exchanged with threads fed by GPU interrupts");
                assigned.Add(tid);
            }
            else if (baseRole == "Render")
            {
                result[tid] = ("GPU queue/submit", "render thread by name");
                assigned.Add(tid);
            }
            else if (baseRole == "GPU driver")
            {
                result[tid] = ("GPU driver", "starts in a GPU driver module");
                assigned.Add(tid);
            }
        }

        foreach (var tid in run.Keys)
        {
            if (assigned.Contains(tid)) continue;
            string baseRole = currentRoles.TryGetValue(tid, out var b) ? b : "";
            bool definite = baseRole.Length > 0 && baseRole != "Idle" && baseRole != "Worker";
            if (definite) continue;
            r.Stats.TryGetValue(tid, out var st);
            if (st == null) continue;
            double share = run[tid];
            int fanOut = Fan(outE, tid), fanIn = Fan(inE, tid);
            inE.TryGetValue(tid, out var ins);
            int total = ins?.Values.Sum() ?? 0;
            int fm = mainTid != 0 && ins != null ? ins.GetValueOrDefault(mainTid) : 0;
            int fi = ins?.GetValueOrDefault(0u) ?? 0;
            bool workerLike = baseRole == "Worker";

            if (fanOut >= 3 && fanIn >= 3)
                result[tid] = ("Job coordinator", $"woken by {fanIn} game threads and wakes {fanOut} (>= {minEdge} wake-ups each)");
            else if (fanOut >= 3)
                result[tid] = ("Job upstream", $"wakes {fanOut} game threads (>= {minEdge} each)" + (total > 0 && fm * 2 >= total ? "; fed by the main thread" : ""));
            else if (total >= 20 && fi >= total * 0.5)
                result[tid] = ("IRQ-fed", $"{fi * 100 / total}% of its wake-ups come from interrupt context");
            else if (workerLike || (total >= 20 && fm >= total * 0.5 && share >= 0.01))
                result[tid] = (share >= 0.01 ? "Job worker" : "Job worker (spare)", workerLike
                    ? $"{(share * 100):F1}% of one core; {(total > 0 ? $"{fm * 100 / Math.Max(1, total)}% of its wake-ups come from the main thread" : "rarely woken")}"
                    : $"{fm * 100 / total}% of its wake-ups come from the main thread");
            else if ((st.WakesIn + st.WakesOut) / secs >= 300)
                result[tid] = ("Hub", $"{(st.WakesIn + st.WakesOut) / secs:F0} wake events per second, {share * 100:F0}% of a core");
            else if (share >= 0.2)
                result[tid] = ("Busy", $"uses {share * 100:F0}% of one core");
        }
        return result;
    }
}
