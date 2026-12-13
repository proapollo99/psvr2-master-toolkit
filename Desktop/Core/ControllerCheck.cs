using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using FramePacer;

namespace FramePacer.Core;

/// <summary>Ein Ereignis der Controller-Pruefung (live gemessen oder aus dem PSVR2-Treiberprotokoll).</summary>
public sealed record CtlEvent(DateTime Time, string Device, string Kind, string Detail, Level Level, bool FromDriver, DateTime? Start = null)
{
    public string TimeText => Time.ToString("HH:mm:ss.fff");
}

/// <summary>Zustand und Statistik eines Controllers waehrend der Pruefung.</summary>
public sealed class CtlStats
{
    public string Name = "Controller";       // "Links" / "Rechts"
    public uint Index;
    public string Model = "", Serial = "";
    public float Battery = float.NaN;       // 0..1
    public bool Charging, Connected, PoseValid, EverConnected;
    public int TrackingResult;
    public long Samples, ConnectedSamples, TrackedSamples;
    public int BtDropouts, TrackLosses, Freezes, Jumps;
    public double LongestBtMs, LongestTrackMs, LongestFreezeMs, BtDownMs, TrackDownMs;
    // laufende Ausfaelle
    internal double BtStart = -1, TrackStart = -1, FreezeStart = -1;
    internal bool FreezeLogged;
    internal float LX = float.NaN, LY, LZ, LM00, LM01, LM02;
    internal double LastT, TrackBackT = -1e9, LastJumpT = -1e9;

    public bool Tracked => Connected && PoseValid && TrackingResult == OpenVR.TrackingOk;
    public double ConnectedPct => Samples == 0 ? 0 : 100.0 * ConnectedSamples / Samples;
    public double TrackedPct => Samples == 0 ? 0 : 100.0 * TrackedSamples / Samples;
    public string StateText => !EverConnected ? "aus / nicht verbunden" : !Connected ? "Verbindung weg" : !PoseValid ? "keine Position" : ControllerCheck.TrackingName(TrackingResult);
}

public sealed class ControllerResult
{
    public double Seconds;
    public List<CtlStats> Controllers = new();
    public List<CtlEvent> Events = new();
    public int DriverLost, DriverBoot, DriverDisconnects, DriverJumps, HmdLost;
    public double PausedSeconds;   // Zeit, in der die Brille abgesetzt war (nicht gewertet)
    public int SyncRestarts, SyncStable;   // LED-Sync des Toolkits: Neu-Einregelungen / erreichte stabile Phase
    public int JumpsTotal, JumpsAfterSync;  // gewertete Spruenge, davon bis 5 s nach einer Sync-Neuregelung
}

/// <summary>Prueft beide Verbindungen der PSVR2-Sense-Controller:
/// Bluetooth (Tasten + Bewegungssensor zum PC) und Kamera-Tracking der Brille (Position).
/// Liest nur – aendert nichts und greift nicht ins Spiel ein.</summary>
public sealed class ControllerCheck
{
    public event Action<List<CtlStats>, int, int> Live;   // Controller, Sekunde, Gesamtdauer
    public event Action<CtlEvent> EventFound;

    const int PropModel = 1001, PropSerial = 1002, PropCharging = 1011, PropBattery = 1012;
    const double MinOutageMs = 15, FreezeMs = 60, JumpMeters = 0.12;

    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);

    public static string TrackingName(int r) => r switch
    {
        200 => "Tracking OK",
        201 => "außer Reichweite der Kameras",
        300 => "nur Drehung (Position verloren)",
        100 => "kalibriert",
        101 => "kalibriert, außer Reichweite",
        1 => "nicht initialisiert",
        _ => $"Status {r}",
    };

    public Task<ControllerResult> Run(int seconds, CancellationToken ct) => Task.Run(() => RunCore(seconds, ct), ct);

    ControllerResult RunCore(int seconds, CancellationToken ct)
    {
        var res = new ControllerResult();
        if (!VrLink.Acquire(out var err)) throw new InvalidOperationException("Keine Verbindung zu SteamVR: " + err + " – läuft SteamVR?");
        timeBeginPeriod(1);
        try
        {
            if (!OpenVR.SystemAvailable) throw new InvalidOperationException("Diese SteamVR-Version liefert keine Gerätedaten (IVRSystem_026 fehlt).");
            var ctl = new Dictionary<uint, CtlStats>();
            var log = new DriverLogTail();
            var sw = Stopwatch.StartNew();
            double nextScan = 0, nextLive = 0, nextLog = 0, nextBat = 0;
            void Ev(CtlEvent e) { res.Events.Add(e); EventFound?.Invoke(e); }
            var pauses = new List<(DateTime from, DateTime? to)>();
            var driverBuf = new List<CtlEvent>();   // erst am Ende werten (Treiber meldet Verluste am Anfang, live erst am Ende)
            bool worn = true; double nextWorn = 0, pauseStartT = 0;

            while (sw.Elapsed.TotalSeconds < seconds && !ct.IsCancellationRequested)
            {
                double t = sw.Elapsed.TotalMilliseconds;
                if (t >= nextScan) { Discover(ctl); nextScan = t + 2000; }
                if (t >= nextBat)
                {
                    foreach (var c in ctl.Values) { c.Battery = OpenVR.PropFloat(c.Index, PropBattery); c.Charging = OpenVR.PropBool(c.Index, PropCharging); }
                    nextBat = t + 5000;
                }

                if (t >= nextWorn)
                {
                    // Brille auf dem Kopf? (Naeherungssensor -> Aktivitaet 1/2). Abgesetzt = Messung pausieren.
                    int act = OpenVR.DeviceClass(0) == 1 ? OpenVR.ActivityLevel(0) : 1;
                    bool now = act is 1 or 2;
                    if (now != worn)
                    {
                        worn = now;
                        if (!worn) { pauses.Add((DateTime.Now, null)); pauseStartT = t; Ev(new(DateTime.Now, "Brille", "abgesetzt", "Messung pausiert, bis die Brille wieder auf ist", Level.Info, false)); }
                        else { pauses[^1] = (pauses[^1].from, DateTime.Now); res.PausedSeconds += (t - pauseStartT) / 1000; Ev(new(DateTime.Now, "Brille", "wieder aufgesetzt", "Messung läuft weiter", Level.Info, false)); }
                    }
                    nextWorn = t + 200;
                }

                var poses = OpenVR.GetPoses();
                foreach (var c in ctl.Values)
                {
                    var p = poses[c.Index];
                    if (!worn)
                    {
                        // abgesetzt: nichts werten, laufende Ausfaelle verwerfen, nach dem Aufsetzen kurz einschwingen lassen
                        c.BtStart = c.TrackStart = c.FreezeStart = -1; c.TrackBackT = t;
                        c.Connected = p.DeviceIsConnected != 0; c.PoseValid = p.PoseIsValid != 0; c.TrackingResult = p.TrackingResult;
                        c.LX = p.X; c.LY = p.Y; c.LZ = p.Z; c.LM00 = p.M00; c.LM01 = p.M01; c.LM02 = p.M02; c.LastT = t;
                        continue;
                    }
                    c.Connected = p.DeviceIsConnected != 0;
                    if (c.Connected || c.EverConnected) c.Samples++; c.PoseValid = p.PoseIsValid != 0; c.TrackingResult = p.TrackingResult;
                    if (c.Connected) { c.ConnectedSamples++; c.EverConnected = true; }
                    if (c.Tracked) c.TrackedSamples++;
                    double dt = c.LastT > 0 ? t - c.LastT : 0;
                    c.LastT = t;

                    // ---- Bluetooth-Verbindung
                    if (!c.Connected && c.EverConnected && c.BtStart < 0) c.BtStart = t;
                    if (c.Connected && c.BtStart >= 0)
                    {
                        double d = t - c.BtStart; c.BtStart = -1; c.BtDownMs += d;
                        if (d >= MinOutageMs) { c.BtDropouts++; c.LongestBtMs = Math.Max(c.LongestBtMs, d); Ev(new(DateTime.Now, c.Name, "Verbindung unterbrochen", $"{d:F0} ms ohne Verbindung (Bluetooth)", Level.Bad, false, DateTime.Now.AddMilliseconds(-d))); }
                    }
                    // ---- Kamera-Tracking (nur wenn verbunden)
                    bool trackBad = c.Connected && !c.Tracked;
                    if (trackBad && c.TrackStart < 0) c.TrackStart = t;
                    if (!trackBad && c.TrackStart >= 0)
                    {
                        double d = t - c.TrackStart; c.TrackStart = -1; c.TrackDownMs += d; c.TrackBackT = t;
                        if (d >= MinOutageMs) { c.TrackLosses++; c.LongestTrackMs = Math.Max(c.LongestTrackMs, d); Ev(new(DateTime.Now, c.Name, "Tracking verloren", $"{d:F0} ms ohne Position", Level.Warn, false, DateTime.Now.AddMilliseconds(-d))); }
                    }
                    // ---- Eingefroren: Pose exakt gleich, obwohl verbunden
                    bool same = c.Tracked && p.X == c.LX && p.Y == c.LY && p.Z == c.LZ && p.M00 == c.LM00 && p.M01 == c.LM01 && p.M02 == c.LM02;
                    if (same && c.FreezeStart < 0) { c.FreezeStart = t; c.FreezeLogged = false; }
                    if (same && !c.FreezeLogged && t - c.FreezeStart >= FreezeMs) { c.FreezeLogged = true; c.Freezes++; }
                    if (!same && c.FreezeStart >= 0)
                    {
                        double d = t - c.FreezeStart; c.FreezeStart = -1;
                        if (c.FreezeLogged) { c.LongestFreezeMs = Math.Max(c.LongestFreezeMs, d); Ev(new(DateTime.Now, c.Name, "Bewegung eingefroren", $"{d:F0} ms keine neuen Daten", Level.Bad, false)); }
                    }
                    // ---- Sprung: unrealistisch grosser Positionswechsel zwischen zwei Abfragen
                    if (!float.IsNaN(c.LX) && c.Tracked && c.TrackStart < 0 && t - c.TrackBackT > 300 && dt > 0 && dt <= 25)
                    {
                        double dx = p.X - c.LX, dy = p.Y - c.LY, dz = p.Z - c.LZ, dist = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                        if (dist >= JumpMeters)
                        {
                            if (t - c.LastJumpT > 400) { c.Jumps++; Ev(new(DateTime.Now, c.Name, "Positionssprung", $"{dist * 100:F0} cm in {dt:F0} ms", Level.Warn, false)); }
                            c.LastJumpT = t;
                        }
                    }
                    c.LX = p.X; c.LY = p.Y; c.LZ = p.Z; c.LM00 = p.M00; c.LM01 = p.M01; c.LM02 = p.M02;
                }

                if (t >= nextLog) { foreach (var e in log.Read()) { driverBuf.Add(e); EventFound?.Invoke(e); } nextLog = t + 1000; }
                if (t >= nextLive) { Live?.Invoke(ctl.Values.OrderBy(c => c.Name).ToList(), (int)(t / 1000), seconds); nextLive = t + 250; }
                Thread.Sleep(2);
            }

            // offene Ausfaelle abschliessen
            double end = sw.Elapsed.TotalMilliseconds;
            foreach (var c in ctl.Values)
            {
                if (c.BtStart >= 0) { double d = end - c.BtStart; c.BtDownMs += d; c.BtDropouts++; c.LongestBtMs = Math.Max(c.LongestBtMs, d); }
                if (c.TrackStart >= 0) { double d = end - c.TrackStart; c.TrackDownMs += d; c.TrackLosses++; c.LongestTrackMs = Math.Max(c.LongestTrackMs, d); }
            }
            driverBuf.AddRange(log.Read());
            foreach (var e in driverBuf) res.Events.Add(Judge(res, e, pauses));
            if (!worn && pauses.Count > 0) res.PausedSeconds += (end - pauseStartT) / 1000;
            res.Seconds = Math.Round(sw.Elapsed.TotalSeconds, 1);
            res.Controllers = ctl.Values.OrderBy(c => c.Name).ToList();
            Finish(res);
            return res;
        }
        finally { timeEndPeriod(1); VrLink.Release(); }
    }

    /// <summary>Ereignisse sortieren und Spruenge mit dem Abstand zur letzten LED-Sync-Neuregelung versehen.</summary>
    static void Finish(ControllerResult res)
    {
            res.Events = res.Events.OrderBy(e => e.Time).ToList();
            var syncs = res.Events.Where(e => e.Kind.StartsWith("LED-Sync regelt")).Select(e => e.Time).ToList();
            for (int i = 0; i < res.Events.Count; i++)
            {
                var e = res.Events[i];
                if (Cat(e.Kind) != "jump" || e.Device == "Brille") continue;
                bool counted = e.Level != Level.Info;
                var last = syncs.Where(s => s <= e.Time).DefaultIfEmpty(DateTime.MinValue).Max();
                double ago = last == DateTime.MinValue ? double.NaN : (e.Time - last).TotalSeconds;
                if (counted) { res.JumpsTotal++; if (ago <= 5) res.JumpsAfterSync++; }
                if (!double.IsNaN(ago) && ago <= 10) res.Events[i] = e with { Detail = e.Detail + $" – {ago:F1} s nach LED-Sync-Neuregelung" };
            }
    }

    /// <summary>Test/Auswertung: ein vorhandenes vrserver-Protokoll komplett auswerten (nur Treibermeldungen).</summary>
    public static ControllerResult AnalyzeLog(string file)
    {
        var res = new ControllerResult();
        foreach (var e in new DriverLogTail(file, true).Read()) res.Events.Add(Judge(res, e, new()));
        Finish(res);
        return res;
    }

    static string Cat(string kind) => kind.StartsWith("Positionssprung") ? "jump" : kind.StartsWith("Tracking verloren") ? "lost" : kind.StartsWith("Bluetooth getrennt") || kind.StartsWith("Verbindung unterbrochen") ? "bt" : kind;

    /// <summary>Treibermeldung einordnen: nur zaehlen, wenn sie nicht schon live erfasst wurde und die Brille aufgesetzt war.</summary>
    static CtlEvent Judge(ControllerResult r, CtlEvent e, List<(DateTime from, DateTime? to)> pauses)
    {
        if (e.Device != "Brille")
        {
            // beim Absetzen (bis 3 s davor) und waehrend die Brille abgesetzt ist: nicht werten
            if (pauses.Any(p => e.Time >= p.from.AddSeconds(-3) && e.Time <= (p.to ?? DateTime.MaxValue)))
                return e with { Level = Level.Info, Detail = e.Detail + " – beim Absetzen, nicht gewertet" };
            var cat = Cat(e.Kind);
            // Treiber meldet einen Sprung oft mehrfach in Folge: innerhalb 0,5 s nur einmal werten
            if (cat == "jump" && e.FromDriver && r.Events.Any(x => x.FromDriver && x.Level != Level.Info && Cat(x.Kind) == "jump" && Math.Abs((e.Time - x.Time).TotalSeconds) <= 0.5))
                return e with { Level = Level.Info, Detail = e.Detail + " – gehört zum Sprung davor" };
            if (cat is "jump" or "lost" or "bt" && r.Events.Any(x => !x.FromDriver && x.Device == e.Device && Cat(x.Kind) == cat
                    && e.Time >= (x.Start ?? x.Time).AddSeconds(-1.5) && e.Time <= x.Time.AddSeconds(1.5)))
                return e with { Level = Level.Info, Detail = e.Detail + " – gleiches Ereignis wie die Live-Messung" };
        }
        Count(r, e);
        return e;
    }

    static void Count(ControllerResult r, CtlEvent e)
    {
        if (e.Device == "Brille") { if (e.Kind.StartsWith("Tracking")) r.HmdLost++; return; }
        if (e.Kind.StartsWith("Tracking verloren")) r.DriverLost++;
        else if (e.Kind.StartsWith("Tracking wieder")) r.DriverBoot++;
        else if (e.Kind.StartsWith("Bluetooth getrennt")) r.DriverDisconnects++;
        else if (e.Kind.StartsWith("Positionssprung")) r.DriverJumps++;
        else if (e.Kind.StartsWith("LED-Sync regelt")) r.SyncRestarts++;
        else if (e.Kind.StartsWith("LED-Sync eingeregelt")) r.SyncStable++;
    }

    static void Discover(Dictionary<uint, CtlStats> ctl)
    {
        for (uint i = 0; i < OpenVR.MaxDevices; i++)
        {
            if (OpenVR.DeviceClass(i) != OpenVR.ClassController) continue;
            if (ctl.ContainsKey(i)) continue;
            int role = OpenVR.ControllerRole(i);
            var model = OpenVR.PropString(i, PropModel);
            var name = role == 1 || model.Contains("Left") ? "Links" : role == 2 || model.Contains("Right") ? "Rechts" : $"Controller {i}";
            // gleiche Seite unter neuem Index (nach Neuverbindung): alte Statistik weiterfuehren
            var old = ctl.FirstOrDefault(kv => kv.Value.Name == name);
            var c = old.Value ?? new CtlStats { Name = name };
            if (old.Value != null) ctl.Remove(old.Key);
            c.Index = i; c.Model = OpenVR.PropString(i, PropModel); c.Serial = OpenVR.PropString(i, PropSerial);
            c.Battery = OpenVR.PropFloat(i, PropBattery); c.Charging = OpenVR.PropBool(i, PropCharging);
            ctl[i] = c;
        }
    }

    // ------------------------------------------------------------------ Treiberprotokoll
    /// <summary>Liest neue Zeilen aus vrserver.txt und erkennt Meldungen des PSVR2-Treibers.</summary>
    sealed class DriverLogTail
    {
        readonly string _file;
        long _pos;
        static readonly Regex Track = new(@"playstation_vr2: \[(CONT_L|CONT_R|HMD)\] (Lost|Boot|Jump) at", RegexOptions.Compiled);
        static readonly Regex Conn = new(@"playstation_vr2: .*VrController\((L|R)\) (Connected|Disconnected)\. \(busType: (\w+)\)", RegexOptions.Compiled);
        static readonly Regex Kalman = new(@"playstation_vr2: .*Reset kalman filter", RegexOptions.Compiled);
        static readonly Regex Sync = new(@"playstation_vr2: SET_SYNC_PHASE: phase=(\d)", RegexOptions.Compiled);
        int _lastPhase = -1;
        static readonly Regex Stamp = new(@"^\w{3} (\w{3} \d+ \d{4} \d\d:\d\d:\d\d\.\d{3})", RegexOptions.Compiled);

        public DriverLogTail(string file = null, bool fromStart = false)
        {
            _file = file ?? Path.Combine(SteamVr.SteamPath, "logs", "vrserver.txt");
            try { _pos = fromStart ? 0 : new FileInfo(_file).Length; } catch { _pos = 0; }
        }

        public List<CtlEvent> Read()
        {
            var list = new List<CtlEvent>();
            try
            {
                using var fs = new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length < _pos) _pos = 0;              // SteamVR neu gestartet -> neue Datei
                fs.Position = _pos;
                using var sr = new StreamReader(fs, Encoding.UTF8);
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    var time = DateTime.Now;
                    var s = Stamp.Match(line);
                    if (s.Success && DateTime.TryParseExact(s.Groups[1].Value, "MMM d yyyy HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var pt)) time = pt;
                    var m = Track.Match(line);
                    if (m.Success)
                    {
                        string dev = m.Groups[1].Value switch { "CONT_L" => "Links", "CONT_R" => "Rechts", _ => "Brille" };
                        list.Add(m.Groups[2].Value switch
                        {
                            "Lost" => new CtlEvent(time, dev, "Tracking verloren (Treiber)", dev == "Brille" ? "Brille hat ihre Position verloren" : "Kameras der Brille sehen den Controller nicht mehr", Level.Warn, true),
                            "Boot" => new CtlEvent(time, dev, "Tracking wieder da (Treiber)", "Position neu gefunden", Level.Info, true),
                            _ => new CtlEvent(time, dev, "Positionssprung (Treiber)", "Position wurde sprunghaft korrigiert", Level.Warn, true),
                        });
                        continue;
                    }
                    m = Conn.Match(line);
                    if (m.Success)
                    {
                        string dev = m.Groups[1].Value == "L" ? "Links" : "Rechts";
                        bool on = m.Groups[2].Value == "Connected";
                        list.Add(new CtlEvent(time, dev, on ? "Bluetooth verbunden (Treiber)" : "Bluetooth getrennt (Treiber)", $"Verbindung über {m.Groups[3].Value}", on ? Level.Ok : Level.Bad, true));
                        continue;
                    }
                    m = Sync.Match(line);
                    if (m.Success)
                    {
                        int ph = int.Parse(m.Groups[1].Value);
                        // phase=1 = Sync beginnt von vorn; Wiederholungen derselben Phase nur einmal melden
                        if (ph == 1 && _lastPhase != 1) list.Add(new CtlEvent(time, "Beide", "LED-Sync regelt neu (Toolkit)", "Synchronisierung der Leuchtringe mit den Kameras beginnt von vorn", Level.Info, true));
                        else if (ph == 4 && _lastPhase != 4) list.Add(new CtlEvent(time, "Beide", "LED-Sync eingeregelt (Toolkit)", "Synchronisierung hat ihren stabilen Zustand erreicht", Level.Ok, true));
                        _lastPhase = ph;
                        continue;
                    }
                    if (Kalman.IsMatch(line)) list.Add(new CtlEvent(time, "Beide", "Tracking zurückgesetzt (Treiber)", "Kopfposition sprang – Controller-Filter neu gestartet", Level.Warn, true));
                }
                _pos = fs.Length;
            }
            catch { }
            return list;
        }
    }

    // ------------------------------------------------------------------ Bluetooth-Adapter
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);
    static bool Present(string instanceId) => CM_Locate_DevNodeW(out _, instanceId, 0) == 0;   // 0 = CR_SUCCESS, nur angeschlossene Geraete

    /// <summary>Name(n) der angeschlossenen Bluetooth-Funkadapter (USB-Geraete mit Treiber BTHUSB).</summary>
    public static List<string> BluetoothAdapters()
    {
        var list = new List<string>();
        try
        {
            using var usb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
            if (usb == null) return list;
            foreach (var vid in usb.GetSubKeyNames())
            {
                using var vk = usb.OpenSubKey(vid);
                if (vk == null) continue;
                foreach (var inst in vk.GetSubKeyNames())
                {
                    using var ik = vk.OpenSubKey(inst);
                    if (ik?.GetValue("Service") as string is not { } svc || !svc.Equals("BTHUSB", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!Present($@"USB\{vid}\{inst}")) continue;
                    var name = (ik.GetValue("FriendlyName") ?? ik.GetValue("DeviceDesc")) as string ?? vid;
                    int semi = name.LastIndexOf(';'); if (semi >= 0) name = name[(semi + 1)..];
                    list.Add(name.Trim());
                }
            }
        }
        catch { }
        return list.Distinct().ToList();
    }
}
