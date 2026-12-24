using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;

namespace FramePacer.Core;

/// <summary>Aufzeichnung des Eigenbau-Treibers waehrend des Controller-Tests: rohe Positionen und Sensorwerte je Controller.
/// Damit sieht man bei jedem Sprung, ob schon die Kamera-Ortung falsch lag oder ob sich der Controller wirklich bewegt hat.</summary>
public static class PoseLog
{
    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PSVR2-Master-Toolkit");

    public static bool On { get; private set; }

    /// <summary>Schaltet die Aufzeichnung im Treiber ein oder aus (wirkt nach spaetestens 0,5 s).</summary>
    public static void Enable(bool on)
    {
        On = on;
        try { VrConfig.SetLive("playstation_vr2_ex", "toolsPoseLog", JsonValue.Create(on)); }
        catch (InvalidOperationException ex) { AppLog.Warn("Aufzeichnung: " + ex.Message); }
    }

    public enum Cause { NotInDriver, CameraError, RealMotion, NoSensor }

    /// <param name="DriverCm">groesster Positionsschritt des Treibers um den Sprung</param>
    /// <param name="RequiredG">Beschleunigung, die dieser Schritt mindestens braeuchte (Ruhe zu Ruhe)</param>
    /// <param name="ImuG">staerkster Ausschlag des Beschleunigungssensors um den Sprung, in g (1 g = typischer Betrag der Aufzeichnung)</param>
    public sealed record Finding(DateTime Time, double AppCm, double DriverCm, double StepMs, double RequiredG, double ImuG, Cause Cause);

    public sealed record Side(int Samples, double Hz, int ImuSamples, int DriverSteps, IReadOnlyList<Finding> Findings);

    const double StepMeters = 0.08, WindowMs = 150;

    static double Ms(DateTime t) => new DateTimeOffset(t).ToUnixTimeMilliseconds();

    static List<double[]> Parse(IEnumerable<string> lines, int cols)
    {
        var rows = new List<double[]>();
        foreach (var l in lines)
        {
            var p = l.Split(';');
            if (p.Length < cols) continue;
            var r = new double[cols];
            bool ok = true;
            for (int i = 0; i < cols && ok; i++) ok = double.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out r[i]);
            if (ok) rows.Add(r);       // Kopfzeile faellt hier heraus
        }
        return rows;
    }

    /// <summary>Wertet die Aufzeichnung eines Controllers aus. <paramref name="jumps"/>: die in der App gemessenen Sprung-Ereignisse.</summary>
    public static Side Analyze(string device, DateTime from, DateTime to, IEnumerable<CtlEvent> jumps, IEnumerable<string> poseLines, IEnumerable<string> imuLines)
    {
        double t0 = Ms(from) - 1000, t1 = Ms(to) + 1000;
        // Pose: ms;timeOffset;result;valid;px;py;pz;vx;vy;vz   IMU: ms;ax;ay;az;gx;gy;gz
        var pose = Parse(poseLines, 10).Where(r => r[0] >= t0 && r[0] <= t1).ToList();
        var imu = Parse(imuLines, 7).Where(r => r[0] >= t0 && r[0] <= t1).ToList();
        double Mag(double[] r) => Math.Sqrt(r[1] * r[1] + r[2] * r[2] + r[3] * r[3]);
        double g = imu.Count == 0 ? 0 : imu.Select(Mag).OrderBy(x => x).ElementAt(imu.Count / 2);

        // Schritte zwischen zwei aufeinanderfolgenden gueltigen Positionen
        var steps = new List<(double ms, double dist, double dt)>();
        for (int i = 1; i < pose.Count; i++)
        {
            double[] a = pose[i - 1], b = pose[i];
            double dt = b[0] - a[0];
            if (a[3] != 1 || b[3] != 1 || dt <= 0 || dt > 100) continue;
            double dist = Math.Sqrt(Math.Pow(b[4] - a[4], 2) + Math.Pow(b[5] - a[5], 2) + Math.Pow(b[6] - a[6], 2));
            steps.Add((b[0], dist, dt));
        }
        int driverSteps = 0; double last = -1e9;
        foreach (var s in steps.Where(s => s.dist >= StepMeters)) { if (s.ms - last > 400) driverSteps++; last = s.ms; }

        var findings = new List<Finding>();
        foreach (var e in jumps.Where(e => !e.FromDriver && e.Device == device && e.Kind.StartsWith("Positionssprung")))
        {
            double t = Ms(e.Time);
            var near = steps.Where(s => Math.Abs(s.ms - t) <= WindowMs).ToList();
            var big = near.Count == 0 ? (ms: 0.0, dist: 0.0, dt: 0.0) : near.MaxBy(s => s.dist);
            double peak = g <= 0 ? 0 : imu.Where(r => r[0] >= t - 100 && r[0] <= t + 50).Select(r => Math.Abs(Mag(r) - g) / g).DefaultIfEmpty(0).Max();
            double need = big.dt > 0 ? 2 * big.dist / Math.Pow(big.dt / 1000, 2) / 9.81 : 0;
            var cause = big.dist < 0.05 ? Cause.NotInDriver : g <= 0 ? Cause.NoSensor : peak * 3 < need ? Cause.CameraError : Cause.RealMotion;
            double appCm = double.TryParse(new string(e.Detail.TakeWhile(char.IsDigit).ToArray()), out var cm) ? cm : 0;
            findings.Add(new Finding(e.Time, appCm, big.dist * 100, big.dt, need, peak, cause));
        }
        double span = pose.Count > 1 ? (pose[^1][0] - pose[0][0]) / 1000 : 0;
        return new Side(pose.Count, span > 0 ? pose.Count / span : 0, imu.Count, driverSteps, findings);
    }

    static IEnumerable<string> ReadLines(string name)
    {
        var lines = new List<string>();
        try
        {
            using var fs = new FileStream(Path.Combine(Dir, name), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var rd = new StreamReader(fs);
            while (rd.ReadLine() is { } l) lines.Add(l);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return lines;
    }

    /// <summary>Liest die Dateien des Treibers und wertet beide Controller aus.</summary>
    public static Dictionary<string, Side> Read(DateTime from, DateTime to, IReadOnlyList<CtlEvent> events) => new()
    {
        ["Links"] = Analyze("Links", from, to, events, ReadLines("psvr2_pose_L.csv"), ReadLines("psvr2_imu_L.csv")),
        ["Rechts"] = Analyze("Rechts", from, to, events, ReadLines("psvr2_pose_R.csv"), ReadLines("psvr2_imu_R.csv")),
    };

    public static string CauseText(Cause c) => c switch
    {
        Cause.CameraError => "Der Sensor meldet keine so starke Bewegung: Fehler der Kamera-Ortung, nicht der Hand.",
        Cause.RealMotion => "Der Sensor zeigt eine kräftige Bewegung: der Sprung kann echt sein (schnelle Handbewegung).",
        Cause.NoSensor => "Keine Sensordaten für diesen Zeitpunkt.",
        _ => "Im Treiber nicht sichtbar: die Position springt erst danach (SteamVR oder Messung).",
    };
}
