using System.Diagnostics;
using System.Windows;
using FramePacer.App.Controls;
using FramePacer.Core;

namespace FramePacer.App.Pages;

/// <summary>Gesamttest: ein Knopf – alle Pruefungen der App nacheinander, mit Anweisungen am Bildschirm, in der Brille
/// und per Sprache. Jede Pruefung wird eindeutig eingeordnet: in Ordnung / Software-Einstellung / Hardware / Umgebung,
/// mit Beleg. "Hardware" nur nach Gegenprobe.</summary>
public sealed class AllInOnePage : TestPage
{
    public override string Title => "Gesamttest";
    public override string Subtitle => "Ein Knopf: alle Prüfungen nacheinander – mit klarem Ergebnis, ob etwas defekt ist";
    public override string Icon => "";

    protected override List<Step> NewSteps() => new()
    {
        new() { Name = "PC & SteamVR", Desc = "SteamVR-Dienst, Windows, NVIDIA, Toolkit, Bluetooth" },
        new() { Name = "Brille", Desc = "Verbindung, Tracking, Eye-Tracking" },
        new() { Name = "Controller einschalten", Desc = "beide Controller verbunden, Akku" },
        new() { Name = "Kameras", Desc = "4 Bildbereiche, bei Auffälligkeit Gegenprobe" },
        new() { Name = "Controller-Verbindung", Desc = "Bluetooth und Tracking im Vergleich links/rechts" },
        new() { Name = "Leistung", Desc = "nur wenn ein Spiel läuft" },
    };

    protected override string Label => "Gesamttest";
    protected override string FilePrefix => "Gesamttest";
    protected override string CardNote => "Ein Durchlauf – am Ende steht eindeutig, ob etwas defekt ist und was zu tun ist.";
    protected override string[] Intro => new[]
    {
        "Prüft alles nacheinander: PC & SteamVR → Brille → Controller → Kameras (4 Bereiche) → Controller-Verbindung → Leistung (nur mit laufendem Spiel). Dauer ca. 3–4 Minuten.",
        "Was du gerade tun musst, steht hier groß, wird in der Brille eingeblendet und angesagt. Du brauchst: SteamVR läuft, Brille in Reichweite, beide Controller.",
    };
    protected override string StartTip => "Ändert nichts – liest nur Daten und misst";
    readonly ZoneMap _map = new() { Height = 260, Margin = new Thickness(0, 4, 0, 8) };
    protected override FrameworkElement[] Live => _map.Visibility == Visibility.Visible ? new FrameworkElement[] { _now, _todo, _state, _map } : base.Live;
    protected override void Reset() => _map.Visibility = Visibility.Collapsed;

    // ---------------------------------------------------------------- Anweisungen (Bildschirm, Brille, Sprache)
    void Tell(string now, string todo, string state = null, Level stateLevel = Level.Info, CameraZoneTest.Progress map = null, bool hud = false, string speak = null)
    {
        // nicht auf die Oberflaeche warten – die Messung laeuft im Hintergrund ungestoert weiter
        Dispatcher.BeginInvoke(() =>
        {
            _now.Text = now; _todo.Text = todo ?? ""; _state.Text = state ?? ""; _state.Foreground = Ui.LevelBrush(stateLevel);
            bool showMap = map != null;
            if ((_map.Visibility == Visibility.Visible) != showMap) { _map.Visibility = showMap ? Visibility.Visible : Visibility.Collapsed; Refresh(); }
            if (map != null) _map.Show(map);
            if (_overlay && _cts != null)   // nach Testende keine neue Tafel anlegen
            {
                if (hud) { _hud ??= new HeadsetOverlay(); _hud.Show(now, todo, state, stateLevel, map); }
                else _hud?.Hide();
            }
        });
        if (speak != null && _voice) Speech.Say(speak, true);
    }

    // ---------------------------------------------------------------- Ablauf
    protected override void RunCore(CancellationToken ct)
    {
        if (_voice) Speech.Say("Gesamttest startet. Ich sage dir bei jedem Schritt, was zu tun ist.", true);

        // ======== 1. PC & SteamVR
        SetStep(0, "läuft"); Tell("1/6  PC & SteamVR", "Läuft automatisch – nichts zu tun.");
        if (!SteamVr.Running)
        {
            AddF(0, new(Cat.NichtGeprueft, "SteamVR läuft nicht – ohne SteamVR können Brille und Controller nicht geprüft werden.", Tun: "SteamVR starten und den Gesamttest erneut starten."));
            SetStep(0, "fertig"); for (int i = 1; i < _steps.Count; i++) SetStep(i, "übersprungen");
            return;
        }
        if (SteamVr.NamespaceBroken)
        {
            AddF(0, new(Cat.Software, "SteamVR-Verbindungsdienst ist ausgefallen (bekannter SteamVR-Fehler).", "vrserver.txt: „CSharedResourceNamespaceServer shutting down“", "Unten links „SteamVR neu starten“ klicken, dann erneut testen."));
            SetStep(0, "fertig"); for (int i = 1; i < _steps.Count; i++) SetStep(i, "übersprungen");
            return;
        }
        AddF(0, new(Cat.Ok, "SteamVR läuft, Verbindungsdienst in Ordnung."));
        var win = new List<string>();
        if (!WindowsTweaks.GameDvrOff) win.Add("Game DVR an");
        if (!WindowsTweaks.GameModeOn) win.Add("Spielmodus aus");
        if (!WindowsTweaks.UsbSuspendOff) win.Add("USB-Energiesparen an (kann den Bluetooth-Adapter schlafen legen)");
        AddF(0, win.Count == 0 ? new(Cat.Ok, "Windows-Einstellungen optimal.") : new(Cat.Software, "Windows: " + string.Join(", ", win) + ".", Tun: "Seite „System“ → „Alle optimal setzen“."));
        var nv = Nvml.Read();
        if (nv == null) AddF(0, new(Cat.Hinweis, "NVIDIA-Treiberdaten nicht verfügbar."));
        else if (nv.Throttle) AddF(0, new(Cat.Hardware, $"Grafikkarte drosselt wegen Temperatur/Hardware ({nv.Temp} °C).", "NVIDIA-Treiber meldet Drosselungsgrund (thermisch/Hardware-Slowdown)", "Kühlung prüfen: Lüfter, Staub, Gehäuse-Luftstrom."));
        else AddF(0, new(Cat.Ok, $"Grafikkarte: {nv.Temp} °C, keine Drosselung, PCIe Gen{nv.PcieGen} x{nv.PcieWidth}."));
        var tk = ToolkitGuard.Check();
        AddF(0, tk.State switch
        {
            TkState.Eigenbau or TkState.Offiziell => new(Cat.Ok, tk.Text),
            TkState.ErsetztGleicheSony => new(Cat.Software, "Steam hat den Toolkit-Treiber durch Sonys Original ersetzt.", Tun: "Seite „System“ → „Gemoddeten Treiber wieder einsetzen“."),
            TkState.SonyNeu => new(Cat.Software, "Sony hat den Treiber aktualisiert – Toolkit passt nicht mehr.", Tun: "Auf ein passendes Toolkit-Update warten bzw. neu bauen."),
            TkState.FehltOrig => new(Cat.Software, tk.Text, Tun: "Installation reparieren (Anleitung im Ordner PSVR2-Toolkit-Eigenbau)."),
            _ => new(Cat.Hinweis, tk.Text),
        });
        var bt = ControllerCheck.BluetoothAdapters();
        AddF(0, bt.Count == 0 ? new(Cat.Hardware, "Kein Bluetooth-Adapter am PC gefunden – die Controller brauchen ihn.", "Windows meldet keinen angeschlossenen Bluetooth-Funkadapter", "Adapter einstecken/prüfen (Geräte-Manager).")
                              : new(Cat.Ok, "Bluetooth-Adapter: " + string.Join(", ", bt)));
        SetStep(0, "fertig");
        ct.ThrowIfCancellationRequested();

        // ======== 2. Brille
        SetStep(1, "läuft");
        Tell("2/6  Brille", "Brille aufsetzen.", "Warte auf die Brille …", Level.Warn, hud: true, speak: "Schritt zwei. Bitte die Brille aufsetzen.");
        bool worn = WaitFor(() => HmdWorn(), 90, ct, s => Tell("2/6  Brille", "Brille aufsetzen.", $"Warte auf die Brille … ({s} s)", Level.Warn, hud: true));
        if (!worn) AddF(1, new(Cat.NichtGeprueft, "Brille wurde nicht aufgesetzt (Näherungssensor) – Brillen-Tests übersprungen."));
        else
        {
            Tell("2/6  Brille", "Ruhig geradeaus schauen – 5 Sekunden.", "Messe …", Level.Info, hud: true, speak: "Danke. Bitte fünf Sekunden ruhig geradeaus schauen.");
            var (conn, trackPct) = MeasureHmd(5, ct);
            if (!conn) AddF(1, new(Cat.Hardware, "Brille nicht mit SteamVR verbunden.", "SteamVR meldet die Brille als getrennt", "Kabel, PC-Adapter und DisplayPort-Verbindung prüfen."));
            else if (trackPct < 90) AddF(1, new(Cat.Umgebung, $"Kopf-Tracking nur {trackPct:F0} % stabil.", "Die Brille verliert beim Stillhalten ihre Position", "Licht einschalten, nicht auf leere Wand/Decke schauen, Kameras vorne reinigen. Bleibt es bei gutem Licht: Kameras prüfen (Schritt 4)."));
            else AddF(1, new(Cat.Ok, $"Brille verbunden, Kopf-Tracking {trackPct:F0} % stabil."));
            var (l1, t1) = EyeCheck.SteamVrGaze();
            var (l2, t2) = EyeCheck.ToolkitGaze();
            bool tkOk = tk.State is TkState.Eigenbau or TkState.Offiziell;
            if (l1 == Level.Ok && l2 == Level.Ok) AddF(1, new(Cat.Ok, "Eye-Tracking: SteamVR meldet Blicksteuerung, Blickdaten kommen an."));
            else if (!tkOk) AddF(1, new(Cat.Software, "Eye-Tracking aus, weil das PSVR2 Toolkit nicht aktiv ist.", t1 + " / " + t2, "Toolkit wieder einsetzen (Seite „System“)."));
            else if (l2 != Level.Ok) AddF(1, new(Cat.Hardware, "Eye-Tracking: Toolkit läuft, aber es kommen keine Blickdaten.", t2, "Brille richtig aufsetzen und wiederholen. Bleibt es so: Augenkameras/Eye-Tracking-Hardware der Brille defekt."));
            else AddF(1, new(Cat.Software, "Eye-Tracking: Blickdaten kommen an, aber SteamVR meldet keine Blicksteuerung für Spiele.", t1, "SteamVR neu starten; bleibt es so, Toolkit neu einsetzen."));
        }
        SetStep(1, "fertig");
        ct.ThrowIfCancellationRequested();

        // ======== 3. Controller einschalten
        SetStep(2, "läuft");
        Tell("3/6  Controller", "Beide Controller einschalten (PS-Taste) und in die Hände nehmen.", "Warte auf die Controller …", Level.Warn, hud: true, speak: "Schritt drei. Bitte beide Controller einschalten und in die Hände nehmen.");
        WaitFor(() => ControllersConnected() >= 2, 60, ct, s => Tell("3/6  Controller", "Beide Controller einschalten (PS-Taste) und in die Hände nehmen.", $"Verbunden: {ControllersConnected()} von 2 … ({s} s)", Level.Warn, hud: true));
        var dev = DeviceMonitor.Poll();
        int connected = 0;
        foreach (var c in new[] { dev.Left, dev.Right })
        {
            if (c.State == DevState.Off) AddF(2, new(Cat.NichtGeprueft, $"{(c.Name == "Links" ? "Linker" : "Rechter")} Controller hat sich nicht verbunden.", "Keine Verbindung innerhalb von 60 s", "Laden, einschalten (PS-Taste). Verbindet er nie: in Windows neu koppeln. Klappt auch das nicht: Controller defekt."));
            else
            {
                connected++;
                int pct = c.HasBattery ? (int)Math.Round(c.Battery * 100) : -1;
                AddF(2, pct >= 0 && pct < 20 && !c.Charging
                    ? new(Cat.Hinweis, $"{(c.Name == "Links" ? "Linker" : "Rechter")} Controller verbunden, Akku nur {pct} % – kann Funk und Leuchtring schwächen.", Tun: "Vor dem Weitertesten laden.")
                    : new(Cat.Ok, $"{(c.Name == "Links" ? "Linker" : "Rechter")} Controller verbunden" + (pct >= 0 ? $", Akku {pct} %" : "") + "."));
            }
        }
        SetStep(2, "fertig");
        ct.ThrowIfCancellationRequested();

        // ======== 4. Kameras (mit Gegenprobe)
        if (connected == 0 || !worn) { AddF(3, new(Cat.NichtGeprueft, "Kamera-Test braucht aufgesetzte Brille und einen Controller.")); SetStep(3, "übersprungen"); }
        else
        {
            SetStep(3, "läuft");
            Tell("4/6  Kameras", "Einen Controller nehmen. Du wirst durch 5 Bereiche geführt.", null, Level.Info, hud: true, speak: "Schritt vier, Kameras.");
            Speech.Wait(4000);
            var cam = RunCamera(null, ct);
            var bad = BadCorners(cam);
            if (bad.Count == 1)
            {
                Tell("4/6  Kameras – Gegenprobe", $"Bereich „{bad[0]}“ war schwächer. Wird noch einmal gemessen.", null, Level.Warn, hud: true, speak: $"Der Bereich {bad[0]} war schwächer. Ich messe ihn noch einmal.");
                Speech.Wait(5000);
                var again = RunCamera(new[] { bad[0] }, ct);
                var z1 = cam.Zones.First(z => z.Name == bad[0]); var z2 = again.Zones.First(z => z.Name == bad[0]);
                var others = cam.Zones.Where(z => z.Name != "Mitte" && z.Name != bad[0] && z.Samples > 0).ToList();
                var (pctBad, jitBad, oPct, _) = CameraZoneTest.Compare(z2, others);
                bool confirmed = z2.Samples >= 300 && (pctBad || jitBad);
                if (confirmed) AddF(3, new(Cat.Hardware, $"Kamera „{bad[0]}“ der Brille trackt schlechter als die anderen drei.",
                    $"1. Messung {z1.TrackedPct:F0} %, Gegenprobe {z2.TrackedPct:F0} % (andere Ecken ~{oPct:F0} %), Unruhe {Fmt(z2.JitterMm)} mm",
                    "Diese Kamera vorne an der Brille reinigen und den Test wiederholen. Bleibt das Ergebnis: Kamera defekt (Service/Garantie)."));
                else AddF(3, new(Cat.Ok, $"Alle vier Kameras in Ordnung – „{bad[0]}“ war in der Gegenprobe normal (erste Messung war ein Ausreißer).",
                    $"1. Messung {z1.TrackedPct:F0} %, Gegenprobe {z2.TrackedPct:F0} %"));
            }
            else if (bad.Count > 1) AddF(3, new(Cat.Umgebung, "Mehrere Kamerabereiche schwächer – typisch für Licht/Umgebung, nicht für eine defekte Kamera.", string.Join(", ", bad), "Raum gleichmäßig beleuchten, keine Sonne/Spiegel/Lichterketten, Kameras reinigen, wiederholen."));
            else if (cam.Zones.Where(z => z.Name != "Mitte").Any(z => z.Samples < 300)) AddF(3, new(Cat.NichtGeprueft, "Kamera-Test unvollständig (Bereich nicht erreicht).", cam.Verdict));
            else AddF(3, new(Cat.Ok, "Alle vier Kameras tracken gleich gut.", string.Join(" · ", cam.Zones.Select(z => $"{z.Name} {z.TrackedPct:F0} %"))));
            SetStep(3, "fertig");
        }
        ct.ThrowIfCancellationRequested();

        // ======== 5. Controller-Verbindung (links/rechts im Vergleich)
        if (connected == 0) { AddF(4, new(Cat.NichtGeprueft, "Kein Controller verbunden.")); SetStep(4, "übersprungen"); }
        else
        {
            SetStep(4, "läuft");
            const int secs = 40;
            Tell("5/6  Controller-Verbindung", "Beide Controller ganz normal bewegen – wie beim Spielen. Vor dem Körper, im Blickfeld.", $"noch {secs} s", Level.Info, hud: true,
                speak: "Schritt fünf. Bewege beide Controller ganz normal, wie beim Spielen, vierzig Sekunden lang.");
            var chk = new ControllerCheck();
            chk.Live += (list, s, total) => Tell("5/6  Controller-Verbindung", "Beide Controller normal bewegen – wie beim Spielen, im Blickfeld.",
                $"noch {Math.Max(0, total - s)} s · " + string.Join(" · ", list.Select(c => $"{c.Name}: {c.StateText}")), Level.Info, hud: true);
            var r = chk.Run(secs, ct).GetAwaiter().GetResult();
            foreach (var f in JudgeControllers(r)) AddF(4, f);
            if (_voice) Speech.Say("Danke.", true);
            SetStep(4, "fertig");
        }
        ct.ThrowIfCancellationRequested();

        // ======== 6. Leistung (nur mit laufendem Spiel)
        uint pid = 0;
        if (VrLink.Acquire(out _)) { try { pid = FramePacer.OpenVR.SceneProcessId(); } catch { } finally { VrLink.Release(); } }
        if (pid == 0) { AddF(5, new(Cat.NichtGeprueft, "Kein Spiel läuft – Leistungsmessung übersprungen.", Tun: "Für die Leistung: Spiel starten und „Messung & Optimal“ nutzen oder den Gesamttest im Spiel wiederholen.")); SetStep(5, "übersprungen"); }
        else
        {
            SetStep(5, "läuft");
            Tell("6/6  Leistung", "Ganz normal weiterspielen – 40 Sekunden.", null, Level.Info, hud: false, speak: "Schritt sechs. Bitte ganz normal weiterspielen, vierzig Sekunden.");
            var m = new Measurement();
            m.Status += st => Tell("6/6  Leistung", "Ganz normal weiterspielen.", st, Level.Info, hud: false);
            var res = m.Run(40, 2, 5, ct).GetAwaiter().GetResult();
            var plan = Optimizer.Evaluate(res, VrConfig.Read());
            if (res.Limit == "OK") AddF(5, new(Cat.Ok, $"{res.Prozess}: läuft stabil mit {res.DisplayHz:F0} Hz ({res.MissRate:F1} % verpasste Frames)."));
            else if (res.Limit is "GPU" or "CPU") AddF(5, new(Cat.Software, $"{res.Prozess}: {(res.Limit == "GPU" ? "Grafikkarte" : "Prozessor")} schafft das Frame-Budget nicht ({res.MissRate:F1} % verpasst).",
                $"GPU-Zeit {res.GpuP95:F2} ms (Spitzen {res.GpuP99:F2}), CPU {res.AppCpuAvg:F2} ms, Budget {res.Budget:F2} ms", "„Messung & Optimal“ → „Optimal einstellen“ oder Grafik im Spiel senken. " + string.Join(" ", plan.Hints)));
            else if (res.Limit is "GPU-Spitzen" or "CPU-Spitzen") AddF(5, new(Cat.Software, $"{res.Prozess}: {MeasureResult.VerdictText(res.Limit)} ({res.MissRate:F1} % verpasst).",
                res.MissExplain(), string.Join(" ", plan.Reasons.Concat(plan.Hints))));
            else if (res.Limit == "Szenenwechsel") AddF(5, new(Cat.Hinweis, $"{res.Prozess}: {MeasureResult.VerdictText(res.Limit)}.", res.MissExplain(), "Beim Spielen meist nicht spürbar – keine Änderung nötig."));
            else AddF(5, new(Cat.Hinweis, $"{res.Prozess}: Messung nicht eindeutig ({MeasureResult.VerdictText(res.Limit)}).", res.MissExplain(), "Während der Fahrt / im Level messen, nicht im Menü."));
            if (res.NvThrottlePct >= 5) AddF(5, new(Cat.Hardware, "Grafikkarte drosselt unter Last (Temperatur/Hardware).", $"{res.NvThrottlePct} % der Messzeit gedrosselt, max {res.NvTempMax:F0} °C", "Kühlung prüfen."));
            SetStep(5, "fertig");
        }

        Tell("Fertig", "Brille kann abgesetzt werden. Das Ergebnis steht in der App.", null, Level.Ok, hud: true);
        var (lvl, text) = Overall(_steps.SelectMany(s => s.Findings).ToList());
        if (_voice) Speech.Say(lvl == Level.Bad ? "Gesamttest fertig. Achtung: ein Hardware-Problem wurde erkannt. Details stehen in der App." :
                               lvl == Level.Warn ? "Gesamttest fertig. Keine defekte Hardware gefunden. Es gibt Hinweise zu Einstellungen, siehe App." :
                               "Gesamttest fertig. Alles in Ordnung.", true);
        Thread.Sleep(2500);
    }

    // ---------------------------------------------------------------- Hilfen
    bool WaitFor(Func<bool> cond, int seconds, CancellationToken ct, Action<int> tick)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            ct.ThrowIfCancellationRequested();
            if (cond()) return true;
            tick((int)(seconds - sw.Elapsed.TotalSeconds));
            Thread.Sleep(500);
        }
        return cond();
    }

    static bool HmdWorn()
    {
        if (!VrLink.Acquire(out _)) return false;
        try { return FramePacer.OpenVR.SystemAvailable && FramePacer.OpenVR.ActivityLevel(0) is 1 or 2; } catch { return false; } finally { VrLink.Release(); }
    }

    static int ControllersConnected()
    {
        var s = DeviceMonitor.Poll();
        return (s.Left.State is DevState.Off or DevState.Standby ? 0 : 1) + (s.Right.State is DevState.Off or DevState.Standby ? 0 : 1);
    }

    static (bool connected, double trackedPct) MeasureHmd(int seconds, CancellationToken ct)
    {
        if (!VrLink.Acquire(out _)) return (false, 0);
        try
        {
            long n = 0, ok = 0; bool conn = false;
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < seconds)
            {
                ct.ThrowIfCancellationRequested();
                var p = FramePacer.OpenVR.GetPoses()[0];
                conn |= p.DeviceIsConnected != 0;
                n++; if (p.PoseIsValid != 0 && p.TrackingResult == FramePacer.OpenVR.TrackingOk) ok++;
                Thread.Sleep(10);
            }
            return (conn, n == 0 ? 0 : 100.0 * ok / n);
        }
        finally { VrLink.Release(); }
    }

    CameraTestResult RunCamera(IEnumerable<string> only, CancellationToken ct)
    {
        var test = new CameraZoneTest(only) { Quiet = !_voice };
        test.Changed += pr =>
        {
            if (!pr.Worn) { Tell("4/6  Kameras", "Brille aufsetzen – der Test wartet.", null, Level.Warn, null, hud: true); return; }
            var order = string.Join(" → ", test.ActiveSteps.Select((s, i) => i < pr.StepIdx ? s.Zone + " ✓" : i == pr.StepIdx ? "[" + s.Zone + "]" : s.Zone));
            Tell($"4/6  Kameras: {pr.Target.ToUpper()}  ({Math.Min(pr.Counted, pr.Need):F0}/{pr.Need:F0} s)", test.ActiveSteps[Math.Min(pr.StepIdx, test.ActiveSteps.Length - 1)].Instruction + "\n" + order,
                pr.Hint, pr.InZone ? Level.Ok : Level.Warn, pr, hud: true);
        };
        return test.Run(8, ct).GetAwaiter().GetResult();
    }

    static List<string> BadCorners(CameraTestResult r)
    {
        var corners = r.Zones.Where(z => z.Name != "Mitte" && z.Samples >= 300).ToList();
        var bad = new List<string>();
        if (corners.Count < 4) return bad;
        foreach (var z in corners)
        {
            var (pctBad, jitBad, _, _) = CameraZoneTest.Compare(z, corners.Where(x => x != z));
            if (pctBad || jitBad) bad.Add(z.Name);
        }
        return bad;
    }

    /// <summary>Vergleich links/rechts: betrifft es nur einen Controller, liegt es an diesem; betrifft es beide, an PC/Umgebung.</summary>
    internal static IEnumerable<Finding> JudgeControllers(ControllerResult r)
    {
        var cs = r.Controllers.Where(c => c.EverConnected).ToList();
        if (r.Seconds > 0 && r.PausedSeconds >= r.Seconds - 1) { yield return new(Cat.NichtGeprueft, "Brille war während des Tests abgesetzt – nichts gewertet."); yield break; }
        if (cs.Count == 0) { yield return new(Cat.NichtGeprueft, "Kein Controller war verbunden."); yield break; }
        string Nm(CtlStats c) => c.Name == "Links" ? "linke" : c.Name == "Rechts" ? "rechte" : c.Name;   // "der linke Controller"
        // Bluetooth
        var btBad = cs.Where(c => c.BtDropouts + c.Freezes > 0).ToList();
        if (btBad.Count == 0) yield return new(Cat.Ok, "Bluetooth: beide Controller ohne Abbruch (" + string.Join(", ", cs.Select(c => $"{c.Name} {c.ConnectedPct:F1} %")) + ").");
        else if (cs.Count == 2 && btBad.Count == 1)
        {
            var c = btBad[0]; bool low = !float.IsNaN(c.Battery) && c.Battery < 0.2f;
            yield return new(low ? Cat.Hinweis : Cat.Hardware, $"Bluetooth: nur der {Nm(c)} Controller bricht ab ({c.BtDropouts}×, längster {c.LongestBtMs:F0} ms).",
                $"Der andere Controller hatte am selben Adapter 0 Abbrüche{(low ? $"; Akku nur {c.Battery * 100:F0} %" : "")}",
                low ? "Erst voll laden und wiederholen." : "Controller-Funk defekt oder Kopplung gestört: in Windows neu koppeln, wiederholen. Bleibt es: Controller defekt.");
        }
        else yield return new(Cat.Umgebung, $"Bluetooth: beide Controller brechen ab ({string.Join(", ", btBad.Select(c => $"{c.Name} {c.BtDropouts}×"))}) – das liegt am PC-Bluetooth, nicht an den Controllern.",
            "Beide Controller gleich betroffen", "Bluetooth-Adapter per Verlängerung nach vorne mit freier Sicht, WLAN auf 5 GHz, andere Bluetooth-Geräte trennen. Bleibt es: Adapter tauschen.");
        // Tracking (Leuchtringe)
        if (cs.Count == 2)
        {
            var a = cs[0]; var b = cs[1];
            double diff = Math.Abs(a.TrackedPct - b.TrackedPct);
            var worse = a.TrackedPct < b.TrackedPct ? a : b;
            if (diff >= 5 && worse.TrackedPct < 95)
                yield return new(Cat.Hardware, $"Tracking: der {Nm(worse)} Controller wird deutlich schlechter erkannt ({worse.TrackedPct:F1} % gegenüber {(worse == a ? b : a).TrackedPct:F1} %).",
                    "Gleiche Brille, gleiche Kameras, gleicher Raum – nur dieser Controller ist schlechter", "Leuchtring reinigen, Akku laden, wiederholen. Bleibt es: Leuchtring/LEDs dieses Controllers defekt.");
            else if (a.TrackedPct < 90 && b.TrackedPct < 90)
                yield return new(Cat.Umgebung, $"Tracking: beide Controller oft verloren ({a.TrackedPct:F0} % / {b.TrackedPct:F0} %).", "Beide gleich betroffen", "Controller im Blickfeld halten, Licht verbessern; Kamera-Ergebnis (Schritt 4) beachten.");
            else yield return new(Cat.Ok, $"Tracking: {a.Name} {a.TrackedPct:F1} %, {b.Name} {b.TrackedPct:F1} % – beide gleich gut.");
        }
        else yield return cs[0].TrackedPct >= 95 ? new(Cat.Ok, $"Tracking {cs[0].Name}: {cs[0].TrackedPct:F1} %.") : new(Cat.Hinweis, $"Tracking {cs[0].Name}: {cs[0].TrackedPct:F1} % – nur ein Controller, kein Vergleich möglich.");
        if (r.SyncRestarts > 0) yield return new(Cat.Hinweis, $"LED-Sync des Toolkits hat {r.SyncRestarts}× neu eingeregelt" + (r.JumpsAfterSync > 0 ? $", {r.JumpsAfterSync} Sprünge kurz danach (Toolkit, keine Hardware)." : "."));
    }
}
