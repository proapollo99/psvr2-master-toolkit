using System.Diagnostics;
using System.IO;
using System.Text.Json;
using FramePacer;

namespace FramePacer.Core;

public sealed class MeasureResult
{
    public string Zeit { get; set; } = DateTime.Now.ToString("s");
    public string AppKey { get; set; }
    public string Prozess { get; set; }
    public double Messdauer { get; set; }
    public int Frames { get; set; }
    public double DisplayHz { get; set; }
    public double AppFps { get; set; }
    public double Budget { get; set; }
    public double MissRate { get; set; }
    public int CpuMiss { get; set; }
    public int GpuMiss { get; set; }
    public long Dropped { get; set; }
    public int MotionFrames { get; set; }
    public double GpuP50 { get; set; }
    public double GpuP95 { get; set; }
    public double GpuP99 { get; set; }
    public double CompGpuAvg { get; set; }
    public double AppCpuAvg { get; set; }
    public double AppGpuAvg { get; set; }
    public string Limit { get; set; } = "unbekannt";
    public bool SpielBeendet { get; set; }
    public double CpuAvg { get; set; }
    public double CpuMaxKern { get; set; }
    public double NvUtil { get; set; }
    public double NvClock { get; set; }
    public double NvClockMax { get; set; }
    public double NvTempMax { get; set; }
    public double NvPowerMax { get; set; }
    public double NvPowerLimit { get; set; }
    public double NvVramMax { get; set; }
    public double NvVramTotal { get; set; }
    public int NvThrottlePct { get; set; }
    public int NvPowerCapPct { get; set; }
    public string Pcie { get; set; }
    public bool PcieOk { get; set; } = true;
    public List<GpuUser> GpuNutzer { get; set; } = new();
    // Ursache je verpasstem Frame (Einzelframe-Analyse)
    public int MissFrames { get; set; }
    public int MissGpuSpike { get; set; }
    public int MissCpuSpike { get; set; }
    public int MissOther { get; set; }
    public int MissBursts { get; set; }
    public int MissInTop3Bursts { get; set; }
    public double GpuOverPct { get; set; }
    public double CpuIntervalP99 { get; set; }
    public double GpuMax { get; set; }
    public string Datei { get; set; }

    public sealed class GpuUser { public string Name { get; set; } public double GPU { get; set; } }

    public static string VerdictText(string l) => l switch
    {
        "OK" => "läuft stabil",
        "GPU" => "Grafikkarte schafft das Frame-Budget nicht",
        "CPU" => "Prozessor schafft das Frame-Budget nicht",
        "GPU-Spitzen" => "im Schnitt genug Reserve, aber einzelne Frames brauchen auf der Grafikkarte zu lange",
        "CPU-Spitzen" => "einzelne Hänger im Spiel selbst (Prozessor/Nachladen), nicht die Grafikkarte",
        "Szenenwechsel" => "Aussetzer nur in wenigen Momenten (Laden, Song- oder Szenenwechsel)",
        "Unklar" => "Frames fehlen, aber weder CPU noch GPU am Limit",
        "zu kurz" => "zu kurz gemessen",
        _ => "zu wenig Daten",
    };

    /// <summary>Klartext der Einzelframe-Analyse (null, wenn nichts verpasst wurde oder alte Messung).</summary>
    public string MissExplain()
    {
        if (MissFrames == 0) return null;
        static string P(int a, int n) => $"{Math.Round(100.0 * a / n)} %";
        return $"Einzelframe-Analyse: {MissFrames} Aussetzer – {P(MissGpuSpike, MissFrames)} durch GPU-Spitzen, " +
               $"{P(MissCpuSpike, MissFrames)} durch Hänger im Spiel, {P(MissOther, MissFrames)} ohne erkennbare Ursache. " +
               $"Verteilt auf {MissBursts} Sekunden der Messung. GPU-Zeit: typisch {GpuP50:F2} ms, 99 %-Wert {GpuP99:F2} ms, " +
               $"längster Frame {GpuMax:F2} ms (Budget {Budget:F2} ms); {GpuOverPct:F1} % der Frames liegen über 95 % des Budgets.";
    }

    static readonly string[] System = { "vrcompositor", "vrserver", "vrmonitor", "vrdashboard", "vrwebhelper", "dwm" };
    public static bool IsSystem(string n) => System.Contains(n, StringComparer.OrdinalIgnoreCase);
}

/// <summary>Live-Messung im Prozess: echte Frame-Zeiten aus SteamVR, NVIDIA (NVML), CPU/GPU (PDH).</summary>
public sealed class Measurement
{
    public event Action<string> Status;
    public event Action<float[], double> FramesArrived;   // GPU-Zeit je neuem Frame, Budget in ms

    static double Pctl(List<double> v, double p)
    {
        if (v.Count == 0) return 0;
        var s = v.OrderBy(x => x).ToList();
        return Math.Round(s[Math.Min(s.Count - 1, (int)Math.Floor(p * (s.Count - 1)))], 2);
    }

    /// <summary>Sieht sich jeden verpassten Frame einzeln an: war die GPU-Zeit genau dieses Frames zu lang (GPU-Spitze),
    /// kam das Spiel zu spaet mit dem naechsten Frame (CPU-Haenger, z. B. Nachladen/Speicherbereinigung) oder keins von beidem?
    /// Ausserdem: verteilen sich die Aussetzer ueber die Messung oder ballen sie sich in wenigen Sekunden (Szenen-/Songwechsel)?</summary>
    static void AnalyzeMisses(MeasureResult m, List<FrameTiming> ft, double B)
    {
        static double App(FrameTiming f) => f.PreSubmitGpuMs + f.PostSubmitGpuMs;
        static double Tot(FrameTiming f) => App(f) + f.CompositorRenderGpuMs;
        m.GpuOverPct = Math.Round(100.0 * ft.Count(f => Tot(f) > 0.95 * B) / ft.Count, 2);
        m.GpuMax = Math.Round(ft.Max(App), 2);
        m.CpuIntervalP99 = Pctl(ft.Select(f => (double)f.ClientFrameIntervalMs).Where(x => x > 0).ToList(), 0.99);
        var perSecond = new Dictionary<int, int>(); double t0 = ft[0].SystemTimeInSeconds;
        for (int i = 0; i < ft.Count; i++)
        {
            var f = ft[i];
            bool miss = f.NumFramePresents > 1 || f.NumMisPresented > 0 || f.NumDroppedFrames > 0 || (f.ReprojectionFlags & 3) != 0;
            if (!miss) continue;
            m.MissFrames++;
            int sec = (int)(f.SystemTimeInSeconds - t0); perSecond[sec] = perSecond.GetValueOrDefault(sec) + 1;
            // Wird ein Frame mehrfach gezeigt, war meist der FOLGENDE zu spaet -> beide ansehen
            var n = i + 1 < ft.Count ? ft[i + 1] : f;
            double g = Math.Max(Tot(f), Tot(n)), c = Math.Max(f.ClientFrameIntervalMs, n.ClientFrameIntervalMs);
            if (g > 0.95 * B) m.MissGpuSpike++;
            else if (c > 1.25 * B) m.MissCpuSpike++;
            else m.MissOther++;
        }
        m.MissBursts = perSecond.Count;
        m.MissInTop3Bursts = perSecond.Values.OrderByDescending(x => x).Take(3).Sum();
    }

    public async Task<MeasureResult> Run(int seconds, int leadIn, int waitForGame, CancellationToken ct)
    {
        return await Task.Run(() => RunCore(seconds, leadIn, waitForGame, ct), ct);
    }

    MeasureResult RunCore(int seconds, int leadIn, int waitForGame, CancellationToken ct)
    {
        var m = new MeasureResult(); List<FrameTiming> ftKeep = null;
        if (!VrLink.Acquire(out var err)) throw new InvalidOperationException("Keine Verbindung zu SteamVR: " + err + " – läuft SteamVR?");
        try
        {
            Status?.Invoke("Warte auf ein laufendes VR-Spiel ...");
            uint pid = 0; var until = DateTime.Now.AddSeconds(waitForGame);
            do
            {
                ct.ThrowIfCancellationRequested();
                pid = OpenVR.SceneProcessId();
                if (pid != 0 && !OpenVR.SceneLoading()) break;
                Thread.Sleep(500);
            } while (DateTime.Now < until);
            if (pid != 0)
            {
                m.AppKey = OpenVR.AppKeyByPid(pid);
                try { m.Prozess = Process.GetProcessById((int)pid).ProcessName; } catch { m.Prozess = $"PID {pid}"; }
                AppLog.Ok($"Spiel erkannt: {m.Prozess} ({m.AppKey})");
            }
            else AppLog.Warn("Kein VR-Spiel erkannt – messe nur die SteamVR-Umgebung.");

            for (int i = leadIn; i > 0; i--) { ct.ThrowIfCancellationRequested(); Status?.Invoke($"Messung startet in {i} s – normal spielen ..."); Thread.Sleep(1000); }

            var frames = new Dictionary<uint, FrameTiming>();
            var nv = new List<Nvml.Sample>(); var cpu = new List<(double, double)>(); var gpuSum = new Dictionary<int, double>(); int samples = 0;
            using var pdh = new PdhCounters();
            var cs0 = OpenVR.GetCumulativeStats();
            var sw = Stopwatch.StartNew(); uint lastIdx = 0; bool ended = false; double budget = 1000.0 / 120;
            var slow = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < seconds)
            {
                if (ct.IsCancellationRequested) break;
                if (pid != 0 && OpenVR.SceneProcessId() != pid) { ended = true; break; }
                if (!OpenVR.SceneLoading())
                {
                    var batch = OpenVR.GetFrameTimings(128);
                    var fresh = new List<float>();
                    foreach (var f in batch)
                        if (f.FrameIndex > lastIdx && !frames.ContainsKey(f.FrameIndex)) { frames[f.FrameIndex] = f; fresh.Add(f.PreSubmitGpuMs + f.PostSubmitGpuMs); }
                    if (batch.Length > 0) lastIdx = Math.Max(lastIdx, batch[^1].FrameIndex);
                    if (fresh.Count > 0) FramesArrived?.Invoke(fresh.ToArray(), budget);
                }
                if (slow.ElapsedMilliseconds >= 1000)
                {
                    slow.Restart();
                    pdh.Collect();
                    foreach (var (k, v) in pdh.GpuByProcess()) gpuSum[k] = gpuSum.GetValueOrDefault(k) + v;
                    cpu.Add(pdh.Cpu());
                    var s = Nvml.Read(); if (s != null) nv.Add(s);
                    samples++;
                    Status?.Invoke($"Messe ... {(int)sw.Elapsed.TotalSeconds}/{seconds} s");
                }
                Thread.Sleep(100);
            }
            double elapsed = sw.Elapsed.TotalSeconds;
            var cs1 = OpenVR.GetCumulativeStats();
            m.SpielBeendet = ended; m.Messdauer = Math.Round(elapsed, 1);

            // ---- Einzelframes
            var ft = frames.Values.OrderBy(f => f.FrameIndex).ToList();
            m.Frames = ft.Count; ftKeep = ft;
            if (ft.Count >= 30)
            {
                var gpu = ft.Select(f => (double)(f.PreSubmitGpuMs + f.PostSubmitGpuMs)).Where(x => x > 0).ToList();
                m.GpuP50 = Pctl(gpu, 0.5); m.GpuP95 = Pctl(gpu, 0.95); m.GpuP99 = Pctl(gpu, 0.99);
                m.CompGpuAvg = Math.Round(ft.Average(f => f.CompositorRenderGpuMs), 2);
                m.CpuMiss = ft.Count(f => (f.ReprojectionFlags & OpenVR.ReasonCpu) != 0);
                m.GpuMiss = ft.Count(f => (f.ReprojectionFlags & OpenVR.ReasonGpu) != 0);
                m.MotionFrames = ft.Count(f => (f.ReprojectionFlags & OpenVR.Motion) != 0);
                double dur = ft[^1].SystemTimeInSeconds - ft[0].SystemTimeInSeconds;
                if (dur > 0) { m.DisplayHz = Math.Round(ft.Sum(f => (double)f.NumFramePresents) / dur, 1); m.AppFps = Math.Round((ft.Count - 1) / dur, 1); }
                m.MissRate = Math.Round(100.0 * ft.Count(f => (f.ReprojectionFlags & 3) != 0 || f.NumFramePresents > 1) / ft.Count, 2);
            }
            // ---- Lueckenlose SteamVR-Zaehler (genauer)
            if (pid != 0 && cs1.Pid == pid && cs0.Pid == pid && elapsed > 0)   // Zaehler sonst zurueckgesetzt -> Ueberlauf
            {
                long subs = cs1.NumFrameSubmits - cs0.NumFrameSubmits, pres = cs1.NumFramePresents - cs0.NumFramePresents;
                if (subs > 0)
                {
                    m.AppCpuAvg = Math.Round((cs1.SumApplicationCPUTimeMS - cs0.SumApplicationCPUTimeMS) / subs, 2);
                    m.AppGpuAvg = Math.Round((cs1.SumApplicationGPUTimeMS - cs0.SumApplicationGPUTimeMS) / subs, 2);
                    m.AppFps = Math.Round(subs / elapsed, 1);
                }
                if (pres > 0)
                {
                    m.DisplayHz = Math.Round(pres / elapsed, 1);
                    m.MissRate = Math.Round(100.0 * (cs1.NumReprojectedFrames - cs0.NumReprojectedFrames) / pres, 2);
                    m.Dropped = cs1.NumDroppedFrames - cs0.NumDroppedFrames;
                }
            }
            int hzNom = m.DisplayHz >= 105 ? 120 : m.DisplayHz >= 80 ? 90 : (int)Math.Max(60, Math.Round(m.DisplayHz));
            m.Budget = Math.Round(1000.0 / Math.Max(1, hzNom), 2);
            if (ft.Count >= 30) AnalyzeMisses(m, ft, 1000.0 / Math.Max(1, hzNom));

            // ---- Urteil nur mit Belegen
            if (m.Frames < 30) m.Limit = "unbekannt";
            else if (m.Messdauer < 15) m.Limit = "zu kurz";
            else
            {
                double B = m.Budget; bool gHi = m.GpuP95 >= 0.85 * B, cHi = m.AppCpuAvg >= 0.85 * B;
                int known = m.MissGpuSpike + m.MissCpuSpike;
                if (m.MissRate < 1 && !gHi && !cHi) m.Limit = "OK";
                else if (m.CpuMiss + m.GpuMiss > 0) m.Limit = m.GpuMiss > m.CpuMiss ? "GPU" : m.CpuMiss > m.GpuMiss ? "CPU" : gHi ? "GPU" : "CPU";
                else if (gHi) m.Limit = "GPU";
                else if (cHi) m.Limit = "CPU";
                // Schnitt passt, aber einzelne Frames reissen das Budget: Ursache aus den Einzelframes
                else if (m.MissFrames >= 5 && m.MissInTop3Bursts >= 0.6 * m.MissFrames) m.Limit = "Szenenwechsel";
                else if (known >= 0.5 * m.MissFrames && m.MissGpuSpike >= m.MissCpuSpike) m.Limit = "GPU-Spitzen";
                else if (known >= 0.5 * m.MissFrames) m.Limit = "CPU-Spitzen";
                else m.Limit = "Unklar";
            }

            // ---- NVIDIA / CPU / GPU-Nutzer
            if (nv.Count > 0)
            {
                m.NvUtil = Math.Round(nv.Average(x => x.Util)); m.NvClock = Math.Round(nv.Average(x => x.ClockMhz)); m.NvClockMax = nv[0].ClockMax;
                m.NvTempMax = nv.Max(x => x.Temp); m.NvPowerMax = Math.Round(nv.Max(x => x.PowerW)); m.NvPowerLimit = Math.Round(nv[0].PowerLimitW);
                m.NvVramMax = Math.Round(nv.Max(x => x.VramUsedMb)); m.NvVramTotal = Math.Round(nv[0].VramTotalMb);
                m.NvThrottlePct = (int)Math.Round(100.0 * nv.Count(x => x.Throttle) / nv.Count);
                m.NvPowerCapPct = (int)Math.Round(100.0 * nv.Count(x => x.PowerCap) / nv.Count);
                var s0 = nv[^1]; m.Pcie = $"Gen{s0.PcieGen} x{s0.PcieWidth} (max Gen{s0.PcieGenMax} x{s0.PcieWidthMax})";
                m.PcieOk = s0.PcieGen >= s0.PcieGenMax && s0.PcieWidth >= s0.PcieWidthMax;
            }
            if (cpu.Count > 0) { m.CpuAvg = Math.Round(cpu.Average(x => x.Item1)); m.CpuMaxKern = Math.Round(cpu.Average(x => x.Item2)); }
            m.GpuNutzer = gpuSum.Select(kv =>
            {
                string n; try { n = Process.GetProcessById(kv.Key).ProcessName; } catch { n = kv.Key == pid && m.Prozess != null ? m.Prozess : $"PID {kv.Key}"; }
                return new MeasureResult.GpuUser { Name = n, GPU = Math.Round(kv.Value / Math.Max(1, samples), 1) };
            }).Where(u => u.GPU >= 0.5).OrderByDescending(u => u.GPU).Take(10).ToList();
        }
        finally { VrLink.Release(); }

        // ---- Speichern
        try
        {
            Directory.CreateDirectory(Paths.Messungen);
            var safe = m.AppKey == null ? "ohne-spiel" : string.Concat(m.AppKey.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_'));
            m.Datei = Path.Combine(Paths.Messungen, $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss}_{safe}.json");
            File.WriteAllText(m.Datei, JsonSerializer.Serialize(m, new JsonSerializerOptions { WriteIndented = true }));
            if (ftKeep != null && m.MissFrames > 0)   // Einzelframes zum Nachpruefen
            {
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                var sb = new System.Text.StringBuilder("t;idx;presents;mispresented;dropped;flags;appGpu;compGpu;interval;submit;waitPoses;newPoses;newFrameReady" + Environment.NewLine);
                double t0 = ftKeep[0].SystemTimeInSeconds;
                foreach (var f in ftKeep)
                    sb.AppendLine(string.Join(";", (f.SystemTimeInSeconds - t0).ToString("F4", ci), f.FrameIndex, f.NumFramePresents, f.NumMisPresented, f.NumDroppedFrames, f.ReprojectionFlags,
                        (f.PreSubmitGpuMs + f.PostSubmitGpuMs).ToString("F2", ci), f.CompositorRenderGpuMs.ToString("F2", ci), f.ClientFrameIntervalMs.ToString("F2", ci),
                        f.SubmitFrameMs.ToString("F2", ci), f.WaitGetPosesCalledMs.ToString("F2", ci), f.NewPosesReadyMs.ToString("F2", ci), f.NewFrameReadyMs.ToString("F2", ci)));
                File.WriteAllText(Path.ChangeExtension(m.Datei, ".frames.csv"), sb.ToString());
            }
        }
        catch { }
        return m;
    }

    static readonly Dictionary<string, MeasureResult> _read = new();   // Messdateien aendern sich nicht

    public static List<MeasureResult> History()
    {
        if (!Directory.Exists(Paths.Messungen)) return new();
        var list = new List<MeasureResult>();
        foreach (var f in Directory.GetFiles(Paths.Messungen, "*.json").OrderByDescending(x => x))
        {
            try
            {
                if (!_read.TryGetValue(f, out var r)) { r = JsonSerializer.Deserialize<MeasureResult>(File.ReadAllText(f)); r.Datei = f; _read[f] = r; }
                list.Add(r);
            }
            catch { }
        }
        return list;
    }
}
