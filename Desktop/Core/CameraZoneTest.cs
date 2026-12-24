using System.Diagnostics;
using System.Runtime.InteropServices;
using FramePacer;

namespace FramePacer.Core;

/// <summary>Ergebnis eines Bildbereichs (Kamera-Test).</summary>
public sealed class ZoneStats
{
    public string Name;
    public long Samples, Tracked;
    public int Losses;
    internal readonly List<double> Jitter = new();   // Unruhe je Messpunkt in mm (zweite Differenz der Position)
    public double TrackedPct => Samples == 0 ? double.NaN : 100.0 * Tracked / Samples;
    public double JitterMm => Jitter.Count < 20 ? double.NaN : Median(Jitter);
    public double Seconds;   // gesammelte Zeit in diesem Bereich (alle Controller)

    static double Median(List<double> v) { var s = v.OrderBy(x => x).ToList(); return s[s.Count / 2]; }
}

public sealed class CameraTestResult
{
    public List<ZoneStats> Zones = new();
    public string Verdict;
    public Level Level;
    public double PausedSeconds;
}

/// <summary>Kamera-Test nach Bildbereichen: Die PS VR2 hat vier Kameras an den Ecken der Front, jede deckt vor allem
/// ihren Bereich ab. Die Controller-Position wird relativ zur Brille einem Bereich zugeordnet (Mitte, oben/unten links/rechts)
/// und pro Bereich gemessen, wie zuverlaessig und ruhig das Tracking ist. Faellt genau ein Bereich ab, ist die
/// zugehoerige Kamera verdaechtig (verschmutzt, verdeckt oder defekt). Liest nur – aendert nichts.</summary>
public sealed class CameraZoneTest
{
    public static readonly string[] ZoneNames = { "Mitte", "Oben links", "Oben rechts", "Unten links", "Unten rechts" };
    public sealed record Step(string Zone, string Instruction);
    public static readonly Step[] Steps =
    {
        new("Mitte", "Controller gerade vor dich halten, Arm halb ausgestreckt – ruhig halten."),
        new("Oben links", "Controller nach OBEN LINKS halten, Arm schräg ausgestreckt, noch im Blickfeld – ruhig halten."),
        new("Oben rechts", "Controller nach OBEN RECHTS halten, Arm schräg ausgestreckt, noch im Blickfeld – ruhig halten."),
        new("Unten links", "Controller nach UNTEN LINKS halten, etwa Hüfthöhe, schräg vor dem Körper – ruhig halten."),
        new("Unten rechts", "Controller nach UNTEN RECHTS halten, etwa Hüfthöhe, schräg vor dem Körper – ruhig halten."),
    };

    /// <summary>Live-Stand fuer die grafische Anzeige.</summary>
    public sealed record CtlDot(string Name, double Az, double El, string Zone, bool Tracked);
    public sealed record Progress(int StepIdx, int Total, string Target, string Instruction, double Counted, double Need,
        bool InZone, string Hint, bool Worn, List<CtlDot> Controllers, HashSet<string> Done, HashSet<string> Skipped, bool Finished);

    readonly Step[] _steps;
    public Step[] ActiveSteps => _steps;
    /// <summary>onlyZones = nur diese Bereiche messen (Gegenprobe), sonst alle fuenf.</summary>
    public CameraZoneTest(IEnumerable<string> onlyZones = null)
    {
        var only = onlyZones?.ToHashSet();
        _steps = only == null ? Steps : Steps.Where(s => only.Contains(s.Zone)).ToArray();
    }
    public bool Quiet;   // keine Sprachansagen

    public event Action<Progress> Changed;
    public event Action<List<ZoneStats>> Live;

    void Say(string text, bool interrupt = false) { if (!Quiet) Speech.Say(text, interrupt); }
    static readonly Dictionary<string, string> Spoken = new()
    {
        ["Mitte"] = "Mitte. Controller gerade vor dich halten.",
        ["Oben links"] = "Oben links. Controller nach oben links halten.",
        ["Oben rechts"] = "Oben rechts. Controller nach oben rechts halten.",
        ["Unten links"] = "Unten links. Controller nach unten links halten, etwa Hüfthöhe.",
        ["Unten rechts"] = "Unten rechts. Controller nach unten rechts halten, etwa Hüfthöhe.",
    };

    /// <summary>Richtungshinweis vom aktuellen Punkt zum Zielbereich.</summary>
    public static string HintTo(string target, double az, double el, string zone)
    {
        if (zone == null) return "nach vorne ins Blickfeld";
        if (target == "Mitte") return Math.Abs(az) >= Math.Abs(el) ? (az < 0 ? "weiter nach rechts" : "weiter nach links") : (el > 0 ? "weiter nach unten" : "weiter nach oben");
        bool wantUp = target.StartsWith("Oben"), wantLeft = target.EndsWith("links");
        if (zone == "Mitte") return "weiter nach außen, " + (wantUp ? "oben " : "unten ") + (wantLeft ? "links" : "rechts");
        if (wantLeft && az >= 0) return "weiter nach links";
        if (!wantLeft && az < 0) return "weiter nach rechts";
        if (wantUp && el < 0) return "weiter nach oben";
        if (!wantUp && el >= 0) return "weiter nach unten";
        return "";
    }

    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);
    /// <summary>Ordnet eine Weltposition dem Bildbereich der Brille zu (OpenVR: vorne = -Z, rechts = +X, oben = +Y).</summary>
    public static string ZoneOf(in DevicePose h, float x, float y, float z, out double az, out double el)
    {
        double dx = x - h.X, dy = y - h.Y, dz = z - h.Z;
        double lx = h.M00 * dx + h.M10 * dy + h.M20 * dz;   // Rotation transponiert: Welt -> Brille
        double ly = h.M01 * dx + h.M11 * dy + h.M21 * dz;
        double lz = h.M02 * dx + h.M12 * dy + h.M22 * dz;
        az = Math.Atan2(lx, -lz) * 180 / Math.PI;
        el = Math.Atan2(ly, Math.Sqrt(lx * lx + lz * lz)) * 180 / Math.PI;
        if (-lz < 0.05) return null;                              // neben/hinter dem Kopf: keine Frontkamera zustaendig
        if (Math.Abs(az) < 15 && Math.Abs(el) < 15) return "Mitte";
        return (el >= 0 ? "Oben " : "Unten ") + (az < 0 ? "links" : "rechts");
    }

    public Task<CameraTestResult> Run(int secondsPerStep, CancellationToken ct) => Task.Run(() => RunCore(secondsPerStep, ct), ct);

    CameraTestResult RunCore(int secondsPerStep, CancellationToken ct)
    {
        var res = new CameraTestResult();
        var zones = ZoneNames.ToDictionary(n => n, n => new ZoneStats { Name = n });
        var done = new HashSet<string>(); var skipped = new HashSet<string>();
        if (!VrLink.Acquire(out var err)) throw new InvalidOperationException("Keine Verbindung zu SteamVR: " + err + " – läuft SteamVR?");
        timeBeginPeriod(1);
        try
        {
            if (!OpenVR.SystemAvailable) throw new InvalidOperationException("Diese SteamVR-Version liefert keine Gerätedaten.");
            var ctl = new List<(uint idx, string name)>();
            var last = new Dictionary<uint, (bool tracked, string zone, double x, double y, double z, double px, double py, double pz, int n)>();
            var sw = Stopwatch.StartNew();
            double nextScan = 0, nextWorn = 0, nextUi = 0, nextLive = 0, pausedMs = 0, lastT = 0;
            bool worn = true, wornSaid = false;
            int stepIdx = 0;
            double counted = 0, stepTime = 0, outSince = -1, lastHintT = -1e9;
            bool inPrev = false, half = false, five = false, firstIn = true;
            string lastHint = "";
            const double StepTimeout = 40;   // Bereich nicht gefunden -> ueberspringen
            if (_steps.Length == Steps.Length)
            {
                Say("Kamera-Test. Wir prüfen fünf Bereiche, je acht Sekunden: zuerst die Mitte, dann die vier Ecken. Die Zeit läuft nur, solange der Controller im richtigen Bereich ist.", true);
                Say("Los geht es mit der Mitte. Controller gerade vor dich halten.");
            }
            else { Say("Gegenprobe. Ich messe diesen Bereich noch einmal.", true); Say(Spoken[_steps[0].Zone]); }

            while (stepIdx < _steps.Length && !ct.IsCancellationRequested)
            {
                double t = sw.Elapsed.TotalMilliseconds, dt = t - lastT; lastT = t;
                if (t >= nextScan)
                {
                    ctl.Clear();
                    for (uint i = 0; i < OpenVR.MaxDevices; i++)
                    {
                        if (!OpenVR.IsRealController(i)) continue;
                        int role = OpenVR.ControllerRole(i); var model = OpenVR.PropString(i, 1001);
                        ctl.Add((i, role == 1 || (role != 2 && model.Contains("Left")) ? "Linker Controller" : "Rechter Controller"));
                    }
                    nextScan = t + 2000;
                }
                if (t >= nextWorn) { int act = OpenVR.DeviceClass(0) == 1 ? OpenVR.ActivityLevel(0) : 1; worn = act is 1 or 2; nextWorn = t + 200; }
                var target = _steps[stepIdx].Zone;
                if (!worn)
                {
                    if (!wornSaid) { Say("Bitte die Brille aufsetzen. Der Test wartet.", true); wornSaid = true; }
                    pausedMs += dt; last.Clear(); inPrev = false;
                    if (t >= nextUi) { Changed?.Invoke(new(stepIdx, _steps.Length, target, _steps[stepIdx].Instruction, counted, secondsPerStep, false, "Brille aufsetzen – Test wartet", false, new(), new(done), new(skipped), false)); nextUi = t + 100; }
                    Thread.Sleep(5); continue;
                }
                if (wornSaid) { wornSaid = false; Say(Spoken[target], true); }

                var poses = OpenVR.GetPoses();
                var h = poses[0];
                bool hmdOk = h.PoseIsValid != 0 && h.TrackingResult == OpenVR.TrackingOk;
                var dots = new List<CtlDot>();
                CtlDot inTarget = null, nearest = null;
                foreach (var (i, name) in ctl)
                {
                    var p = poses[i];
                    if (p.DeviceIsConnected == 0 || !hmdOk) { last.Remove(i); continue; }
                    bool tracked = p.PoseIsValid != 0 && p.TrackingResult == OpenVR.TrackingOk;
                    string zone = ZoneOf(h, p.X, p.Y, p.Z, out var az, out var el);
                    if (last.TryGetValue(i, out var prev) && !tracked && prev.zone != null) zone = prev.zone;   // Verlust zaehlt dort, wo er zuletzt war
                    var dot = new CtlDot(name, az, el, zone, tracked);
                    dots.Add(dot);
                    if (zone == target && tracked) inTarget ??= dot;
                    nearest ??= dot;
                    // Statistik je Bereich (alle Bereiche, auch ausserhalb des Ziels)
                    if (zone != null)
                    {
                        var zs = zones[zone];
                        zs.Samples++; zs.Seconds += dt / 1000.0 / Math.Max(1, ctl.Count);
                        if (tracked) zs.Tracked++;
                        if (prev.n > 0 || last.ContainsKey(i))
                        {
                            if (prev.tracked && !tracked) zs.Losses++;
                            if (tracked && prev.tracked && prev.n >= 1 && dt is > 0.5 and < 20)
                            {
                                double ax = p.X - 2 * prev.x + prev.px, ay = p.Y - 2 * prev.y + prev.py, aq = p.Z - 2 * prev.z + prev.pz;
                                zs.Jitter.Add(Math.Sqrt(ax * ax + ay * ay + aq * aq) * 1000);
                            }
                        }
                    }
                    last[i] = last.ContainsKey(i) ? (tracked, zone, p.X, p.Y, p.Z, prev.x, prev.y, prev.z, prev.n + 1) : (tracked, zone, p.X, p.Y, p.Z, p.X, p.Y, p.Z, 0);
                }

                // ---- Schrittsteuerung: nur Zeit im Zielbereich zaehlt
                stepTime += dt / 1000;
                bool inZone = inTarget != null;
                string hint;
                if (inZone)
                {
                    counted += dt / 1000; outSince = -1;
                    if (!inPrev) Say(firstIn ? $"{inTarget.Name} richtig. Halten." : "Richtig. Halten.", true);
                    firstIn = false;
                    hint = $"✓ {inTarget.Name} ist richtig – ruhig halten";
                    if (!half && counted >= secondsPerStep / 2.0) { half = true; if (secondsPerStep - counted > 5.5) Say("Halbzeit."); }
                    if (!five && secondsPerStep - counted <= 5 && secondsPerStep > 6) { five = true; Say("Noch fünf Sekunden."); }
                }
                else
                {
                    if (inPrev) outSince = t;
                    var d = dots.FirstOrDefault(x => x.Tracked) ?? nearest;
                    var dir = d == null ? "Controller einschalten und ins Blickfeld halten" : HintTo(target, d.Az, d.El, d.Zone);
                    hint = d == null ? dir : $"{d.Name} ist {(d.Zone == null ? "außerhalb des Blickfelds" : "in „" + d.Zone + "“")} – {dir}";
                    // Richtung ansagen: nach 1,2 s ausserhalb, hoechstens alle 3 s, nur bei neuer Richtung oder nach 6 s
                    bool longOut = outSince < 0 || t - outSince > 1200;
                    if (d != null && longOut && dir != "" && (dir != lastHint ? t - lastHintT > 3000 : t - lastHintT > 6000))
                    { Say(dir[0].ToString().ToUpper() + dir[1..] + ".", true); lastHint = dir; lastHintT = t; }
                }
                inPrev = inZone;

                bool next = false;
                if (counted >= secondsPerStep) { done.Add(target); next = true; Say("Fertig.", true); }
                else if (stepTime > StepTimeout) { skipped.Add(target); next = true; Say("Bereich nicht gefunden, übersprungen.", true); }
                if (next)
                {
                    stepIdx++; counted = 0; stepTime = 0; inPrev = false; half = five = false; firstIn = true; lastHint = ""; lastHintT = -1e9; outSince = -1;
                    if (stepIdx < _steps.Length) Say(Spoken[_steps[stepIdx].Zone]);
                }
                if (t >= nextUi || next)
                {
                    int si = Math.Min(stepIdx, _steps.Length - 1);
                    Changed?.Invoke(new(si, _steps.Length, _steps[si].Zone, _steps[si].Instruction, next ? 0 : counted, secondsPerStep, inZone, hint, true, dots, new(done), new(skipped), stepIdx >= _steps.Length));
                    nextUi = t + 100;
                }
                if (t >= nextLive) { Live?.Invoke(zones.Values.ToList()); nextLive = t + 250; }
                Thread.Sleep(3);
            }
            res.PausedSeconds = pausedMs / 1000;
            if (!ct.IsCancellationRequested) Say("Kamera-Test fertig. Das Ergebnis steht in der App.");
        }
        finally { timeEndPeriod(1); VrLink.Release(); }

        res.Zones = ZoneNames.Select(n => zones[n]).ToList();
        Judge(res);
        return res;
    }
    /// <summary>Faellt ein Bereich gegenueber den anderen ab (Tracking oder Unruhe)?</summary>
    internal static (bool pctBad, bool jitBad, double othersPct, double othersJit) Compare(ZoneStats z, IEnumerable<ZoneStats> others)
    {
        var o = others.ToList();
        var oj = o.Select(x => x.JitterMm).Where(v => !double.IsNaN(v)).ToList();
        double pct = o.Count > 0 ? o.Average(x => x.TrackedPct) : 100, jit = oj.Count > 0 ? oj.Average() : double.NaN;
        return (z.TrackedPct < pct - 5 && z.TrackedPct < 95,
                !double.IsNaN(z.JitterMm) && !double.IsNaN(jit) && z.JitterMm > 2.5 * jit && z.JitterMm > 0.5,
                pct, jit);
    }

    /// <summary>Vergleicht die vier Eck-Bereiche untereinander: faellt genau einer klar ab, ist seine Kamera verdaechtig.</summary>
    static void Judge(CameraTestResult r)
    {
        var corners = r.Zones.Where(z => z.Name != "Mitte").ToList();
        var measured = corners.Where(z => z.Samples >= 300).ToList();   // ~1 s Daten Minimum
        if (measured.Count < 4)
        {
            var missing = corners.Where(z => z.Samples < 300).Select(z => z.Name);
            r.Level = Level.Warn;
            r.Verdict = "Zu wenig Daten in: " + string.Join(", ", missing) + ". Controller dort länger und weiter außen halten und den Test wiederholen.";
            return;
        }
        var bad = new List<string>();
        foreach (var z in measured)
        {
            var (pctBad, jitBad, othersPct, othersJit) = Compare(z, measured.Where(o => o != z));
            if (pctBad || jitBad) bad.Add(z.Name + (pctBad ? $" (Tracking {z.TrackedPct:F0} % statt ~{othersPct:F0} %)" : "") + (jitBad ? $" (Unruhe {z.JitterMm:F2} mm statt ~{othersJit:F2} mm)" : ""));
        }
        if (bad.Count == 0)
        {
            r.Level = Level.Ok;
            r.Verdict = "Alle vier Kamerabereiche verhalten sich gleich – kein Hinweis auf eine defekte oder verschmutzte Kamera.";
        }
        else if (bad.Count == 1)
        {
            r.Level = Level.Bad;
            r.Verdict = "Auffällig: " + bad[0] + ". Die Kamera in dieser Ecke der Brille prüfen: reinigen, nichts davor, Test wiederholen. Bleibt es so, kann die Kamera defekt sein.";
        }
        else
        {
            r.Level = Level.Warn;
            r.Verdict = "Mehrere Bereiche schwächer: " + string.Join("; ", bad) + ". Das deutet eher auf Licht/Umgebung als auf eine einzelne defekte Kamera.";
        }
    }
}
