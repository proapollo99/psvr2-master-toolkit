using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using FramePacer.App.Controls;
using FramePacer.App.Pages;
using FramePacer.Core;

namespace FramePacer.App;

/// <summary>Stresstest aller neuen Funktionen: viele Wiederholungen, parallele Zugriffe, Rücknahme-Prüfung.
/// Aufruf: PSVR2-Master-Toolkit.exe --stress Ordner  → Ordner\stress.txt. Ändert nichts dauerhaft (alles wird zurückgesetzt).</summary>
public static class StressTest
{
    static StringBuilder _log;
    static int _ok, _fail;

    static int _lastHandles;
    static void Check(bool cond, string what, string detail = null)
    {
        if (cond) _ok++; else _fail++;
        int h = Process.GetCurrentProcess().HandleCount;
        _log.AppendLine($"{(cond ? "OK  " : "FEHL")}  {what}{(detail != null ? "  – " + detail : "")}   [Handles {h:+0;-0;0}: {h - _lastHandles:+0;-0;0}]");
        _lastHandles = h;
    }

    static void Try(string what, Action a)
    {
        var sw = Stopwatch.StartNew();
        try { a(); Check(true, what, $"{sw.ElapsedMilliseconds} ms"); }
        catch (Exception ex) { Check(false, what, ex.GetType().Name + ": " + ex.Message); }
    }

    public static async Task Run(MainWindow w, string dir)
    {
        Directory.CreateDirectory(dir);
        _log = new StringBuilder(); _ok = _fail = 0;
        var unhandled = new List<string>();
        DispatcherUnhandled(w, unhandled);
        _log.AppendLine($"Stresstest {DateTime.Now:dd.MM.yyyy HH:mm:ss} – SteamVR {(SteamVr.Running ? "läuft" : "aus")}");
        long mem0 = GC.GetTotalMemory(true); int h0 = Process.GetCurrentProcess().HandleCount; _lastHandles = h0;

        // 1. Seiten: 15 Runden durch alle Seiten
        var pages = new[] { typeof(OverviewPage), typeof(AllInOnePage), typeof(MeasurePage), typeof(SteamVrPage), typeof(GamesPage), typeof(ControllerPage), typeof(TuningPage), typeof(EyePage), typeof(HandPage), typeof(MixedRealityPage), typeof(SetupPage), typeof(HeadsetTestPage), typeof(FoveatedPage), typeof(SystemPage), typeof(BackupsPage), typeof(LogPage) };
        var sw = Stopwatch.StartNew(); int shown = 0;
        for (int r = 0; r < 15; r++)
            foreach (var t in pages)
            {
                try { typeof(MainWindow).GetMethod("Go")!.MakeGenericMethod(t).Invoke(w, null); shown++; }
                catch (Exception ex) { unhandled.Add(t.Name + ": " + (ex.InnerException?.Message ?? ex.Message)); }
                await Task.Delay(15);
            }
        Check(unhandled.Count == 0 && shown == 15 * pages.Length, $"Seitenwechsel {shown}× (13 Seiten × 15 Runden)", $"{sw.ElapsedMilliseconds} ms, Fehler: {string.Join(" | ", unhandled.Take(3))}");
        foreach (var t in pages)
        {
            typeof(MainWindow).GetMethod("Go")!.MakeGenericMethod(t).Invoke(w, null);
            await Task.Delay(60);
            var host = (FrameworkElement)w.FindName("PageHost");
            var text = Texts(host);
            Check(!text.Any(x => x.Contains("konnte nicht geladen werden")), $"Seite {t.Name} baut fehlerfrei auf", text.FirstOrDefault(x => x.Contains("konnte nicht")));
        }

        // 2. SteamVR-Verbindung parallel
        if (SteamVr.Running)
        {
            await Task.Run(() => Try("VrLink parallel: 8 Threads × 150 Verbinden/Abfragen/Trennen", () =>
            {
                var errs = new System.Collections.Concurrent.ConcurrentBag<string>();
                Parallel.For(0, 8, _ =>
                {
                    for (int i = 0; i < 150; i++)
                    {
                        if (!VrLink.Acquire(out var e)) { errs.Add(e); continue; }
                        try { FramePacer.OpenVR.GetPoses(); FramePacer.OpenVR.ActivityLevel(0); FramePacer.OpenVR.PropString(0, 1001); }
                        catch (Exception ex) { errs.Add(ex.Message); }
                        finally { VrLink.Release(); }
                    }
                });
                if (!errs.IsEmpty) throw new Exception(errs.Count + " Fehler, z. B. " + errs.First());
            }));
            await Task.Run(() => Try("Geräteabfrage (DeviceMonitor) 100×", () => { for (int i = 0; i < 100; i++) DeviceMonitor.Poll(); DeviceMonitor.Release(); }));
            await Task.Run(() => Try("Headset-Daten lesen 50×", () => { for (int i = 0; i < 50; i++) if (HmdProbe.ReadInfo() == null) throw new Exception("keine Daten"); }));
        }
        else Check(true, "SteamVR aus – Verbindungstests übersprungen");

        // 3. USB / Treiberprotokoll
        await Task.Run(() => Try("USB-Teilgeräte lesen 30×", () => { int n = 0; for (int i = 0; i < 30; i++) n = HmdProbe.UsbParts().Count(u => u.Present); _log.AppendLine($"      {n} Teilgeräte aktiv"); }));
        await Task.Run(() => Try("Treiberprotokoll: letzte Raten + IPD 5×, Mitlesen 100×", () =>
        {
            (HmdProbe.UsbRates r, int ipd) x = default;
            for (int i = 0; i < 5; i++) x = HmdProbe.ReadLatest();
            var t = new HmdProbe.Tail(); for (int i = 0; i < 100; i++) t.Poll();
            _log.AppendLine($"      Raten: {(x.r == null ? "–" : $"IMU {x.r.Imu}, Bild {x.r.Img}, Tracking {x.r.Trk}, LED {x.r.Led} ({x.r.Time:HH:mm})")}, IPD {x.ipd} mm");
        }));
        await Task.Run(() => Try("Sony-Einstellungen lesen 200×", () => { int v = 0; for (int i = 0; i < 200; i++) v = SonyConfig.VibrationStrength; _log.AppendLine($"      Controller-Vibration = {v}"); }));

        // 4. Toolkit-CAPI
        await Task.Run(() => Try("Toolkit-CAPI: 40× verbinden/trennen, Blickdaten, Kamerabild", () =>
        {
            int gaze = 0, img = 0, ok = 0;
            for (int i = 0; i < 40; i++)
            {
                if (!ToolkitApi.Acquire()) continue;
                ok++;
                try { if (ToolkitApi.ReadGaze(20) != null) gaze++; if (i % 10 == 0 && ToolkitApi.ReadEyeImage(50) != null) img++; ToolkitApi.Rumble(0); }
                finally { ToolkitApi.Release(); }
            }
            _log.AppendLine($"      verbunden {ok}/40, Blickdaten {gaze}, Kamerabilder {img}/4, Treiber aktiv: {(ToolkitApi.Acquire() ? ToolkitApi.DriverActive.ToString() : "–")}"); ToolkitApi.Release();
            if (ok == 0) throw new Exception("CAPI nie erreichbar: " + ToolkitApi.LastError);
        }));
        await Task.Run(() => Try("Toolkit-CAPI parallel (4 Threads × 25)", () =>
        {
            Parallel.For(0, 4, _ => { for (int i = 0; i < 25; i++) { if (ToolkitApi.Acquire()) { ToolkitApi.ReadGaze(5); ToolkitApi.Release(); } } });
        }));

        // 5. Einblendungen in der Brille (dürfen das Bild nicht einfrieren)
        if (SteamVr.Running)
        {
            var frames0 = FrameStats();
            try
            {
                var f = new FieldOverlay(); var hud = new HeadsetOverlay();
                var cols = new[] { Colors.White, Colors.Black, Colors.Red, Colors.Lime, Colors.Blue, Colors.Gray };
                var s2 = Stopwatch.StartNew();
                for (int i = 0; i < 60; i++)
                {
                    if (i % 3 == 0) f.ShowColor(cols[i % cols.Length], "Stresstest " + i);
                    else if (i % 3 == 1) f.ShowTarget(FieldOverlay.AngleToUv(i % 2 == 0 ? -18 : 18, 0), "Ziel " + i);
                    else f.ShowGrid($"Linsenabstand: {60 + i % 8} mm", "Gitter " + i);
                    hud.Show("Stresstest", $"Durchlauf {i}", "läuft", Level.Info);
                    await Task.Delay(50);
                }
                f.Dispose(); hud.Dispose();
                Check(f.LastError == null && hud.LastError == null, $"Einblendungen: 60× Testbild + 60× Anweisungstafel", $"{s2.ElapsedMilliseconds} ms, Fehler: {f.LastError ?? hud.LastError ?? "keine"}, Tafel-Übertragungen {hud.Pushes}");
            }
            catch (Exception ex) { Check(false, "Einblendungen", ex.Message); }
            var frames1 = FrameStats();
            if (frames0 != null && frames1 != null)
                Check(frames1.Value.maxMs < 40, "Bild in der Brille friert dabei nicht ein", $"längster Frame {frames1.Value.maxMs:F1} ms, verworfen {frames1.Value.dropped}");
        }

        // 6. Ausrichtung: ändern und exakt zurücknehmen
        if (SteamVr.Running)
        {
            await Task.Run(() =>
            {
                float[] before = null;
                if (VrLink.Acquire(out _)) try { if (FramePacer.OpenVR.ChaperoneSetupAvailable) { FramePacer.OpenVR.ChsRevert(); before = FramePacer.OpenVR.ChsGetStanding(); } } finally { VrLink.Release(); }
                Check(before != null, "Raumkalibrierung von SteamVR lesbar", before == null ? "IVRChaperoneSetup nicht verfügbar" : null);
                if (before == null) return;
                var (h0, y0, ok0) = Recenter.Status();
                _log.AppendLine($"      Kopf vorher: Höhe {h0 * 100:F1} cm, Richtung {y0:F1}°, getrackt {ok0}");
                if (!ok0) { Check(true, "Brille nicht getrackt (liegt/Standby) – Ausrichtungs-Tests mit Bewegung übersprungen"); }
                else
                {
                    bool a = Recenter.Height(1); var (h1, _, _) = Recenter.Status();
                    Check(a && Math.Abs((h1 - h0) * 100 - 1) < 0.3, "Höhe +1 cm wirkt", $"Änderung {(h1 - h0) * 100:F2} cm {Recenter.LastError}");
                    Recenter.UndoLast();
                    bool b = Recenter.Turn(15); var (_, y1, _) = Recenter.Status();
                    double dy = ((y1 - y0 + 540) % 360) - 180;
                    Check(b && Math.Abs(Math.Abs(dy) - 15) < 1.5, "Drehen 15° wirkt", $"Änderung {dy:F1}° {Recenter.LastError}");
                    _log.AppendLine($"      Vorzeichen: Turn(+15) ändert die Blickrichtung um {dy:+0.0;-0.0}°");
                    Recenter.UndoLast();
                    for (int i = 0; i < 5; i++) { Recenter.CenterHere(); Recenter.Tilt(0.5, -0.5); Recenter.Move(10, -10); }
                    while (Recenter.UndoCount > 0) Recenter.UndoLast();
                }
                float[] after = null;
                if (VrLink.Acquire(out _)) try { FramePacer.OpenVR.ChsRevert(); after = FramePacer.OpenVR.ChsGetStanding(); } finally { VrLink.Release(); }
                double diff = after == null ? 99 : before.Zip(after, (x, y) => Math.Abs(x - y)).Max();
                Check(diff < 1e-4, "Nach allen Änderungen exakt zurückgesetzt", $"größte Abweichung {diff:E1}");
            });
        }

        // 7. Feinabstimmungs-Werte schreiben und zurücknehmen
        if (SteamVr.Running)
            await Task.Run(() => Try("Feinabstimmung: 8 Werte setzen, lesen, zurücksetzen", () =>
            {
                var keys = new (string k, object v)[] { ("toolsPoseSmoothing", 35), ("toolsPosePitchDeg", 5), ("toolsStickDeadzone", 10), ("toolsStickCurve", 150), ("toolsStickMax", 60), ("toolsTriggerStart", 10), ("toolsTriggerEnd", 90), ("toolsFingerGain", 150), ("toolsFingerTracking", false) };
                VrConfig.Update("stresstest-setzen", c => { var x = VrConfig.Section(c, "playstation_vr2_ex", true); foreach (var (k, v) in keys) x[k] = v is bool bb ? System.Text.Json.Nodes.JsonValue.Create(bb) : System.Text.Json.Nodes.JsonValue.Create((int)v); });
                Thread.Sleep(800);
                var sec = VrConfig.Section(VrConfig.Read(), "playstation_vr2_ex");
                int okN = keys.Count(kv => kv.v is bool bv ? VrConfig.Bool(sec, kv.k) == bv : VrConfig.Num(sec, kv.k) == (int)kv.v);
                VrConfig.Update("stresstest-zuruecksetzen", c => { var x = VrConfig.Section(c, "playstation_vr2_ex"); if (x != null) foreach (var (k, _) in keys) x.Remove(k); });
                Thread.Sleep(800);
                var sec2 = VrConfig.Section(VrConfig.Read(), "playstation_vr2_ex");
                int left = keys.Count(kv => sec2?.ContainsKey(kv.k) == true);
                _log.AppendLine($"      gesetzt und gelesen: {okN}/8, nach Zurücksetzen übrig: {left}");
                if (okN != 8 || left != 0) throw new Exception("Werte nicht wie erwartet");
            }));

        // 8. Tastenkürzel
        Try("Tastenkürzel 10× anmelden/abmelden", () =>
        {
            w.DefineHotkeys();
            var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            for (int i = 0; i < 10; i++) { Hotkeys.Register(hwnd); Hotkeys.Unregister(); }
            _log.AppendLine($"      {Hotkeys.All.Count} Kürzel, belegt: {(Hotkeys.Failed.Count == 0 ? "keins" : string.Join(", ", Hotkeys.Failed))}");
            if (Hotkeys.All.Count < 15) throw new Exception("zu wenige Kürzel");
        });

        // 9. Speicher / Handles
        await Task.Delay(300);
        long mem1 = GC.GetTotalMemory(true); int h1 = Process.GetCurrentProcess().HandleCount;
        Check(mem1 - mem0 < 150_000_000, "Speicher bleibt im Rahmen", $"{mem0 / 1048576} → {mem1 / 1048576} MB");
        Check(h1 - h0 < 400, "Keine Handle-Lecks", $"{h0} → {h1} Handles");
        Check(unhandled.Count == 0, "Keine unbehandelten Fehler in der Oberfläche", string.Join(" | ", unhandled.Take(3)));

        _log.Insert(0, $"ERGEBNIS: {_ok} OK, {_fail} FEHLER{Environment.NewLine}{Environment.NewLine}");
        File.WriteAllText(Path.Combine(dir, "stress.txt"), _log.ToString(), Encoding.UTF8);
        AppLog.Info($"STRESSTEST: {_ok} OK, {_fail} Fehler");
    }

    static void DispatcherUnhandled(MainWindow w, List<string> sink) =>
        w.Dispatcher.UnhandledException += (_, e) => { sink.Add(e.Exception.Message); e.Handled = true; };

    static List<string> Texts(DependencyObject root)
    {
        var l = new List<string>();
        if (root == null) return l;
        if (root is System.Windows.Controls.TextBlock tb && tb.Text != null) l.Add(tb.Text);
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++) l.AddRange(Texts(VisualTreeHelper.GetChild(root, i)));
        return l;
    }

    static (double maxMs, long dropped)? FrameStats()
    {
        if (!VrLink.Acquire(out _)) return null;
        try
        {
            var ft = FramePacer.OpenVR.GetFrameTimings(128);
            if (ft.Length < 10) return null;
            double max = 0;
            for (int i = 1; i < ft.Length; i++) max = Math.Max(max, (ft[i].SystemTimeInSeconds - ft[i - 1].SystemTimeInSeconds) * 1000);
            return (max, ft.Sum(f => (long)f.NumDroppedFrames));
        }
        catch { return null; }
        finally { VrLink.Release(); }
    }
}
