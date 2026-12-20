using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FramePacer.App.Controls;
using FramePacer.Core;

namespace FramePacer.App.Pages;

/// <summary>Feinabstimmung der Controller (Zitterfilter, Handwinkel, Sticks, Trigger, Finger) und Vibration (Controller, Brille).
/// Die Controller-Werte liegen im Abschnitt „playstation_vr2_ex“ und wirken live im Eigenbau-Toolkit-Treiber.</summary>
public sealed class TuningPage : PageBase
{
    public override string Title => "Feinabstimmung";
    public override string Subtitle => "Controller-Empfindlichkeit, Handzittern, Finger und Vibration";
    public override string Icon => "";

    const string Sec = "playstation_vr2_ex";
    static int _rumbleHz = 20;
    static Task<bool?> _unlockedProbe;

    /// <summary>Freigeschaltete Brille (Jailbreak)? Erkennbar am Augenkamera-Bild, das nur dann ankommt. null = nicht feststellbar.</summary>
    static bool? ProbeUnlocked()
    {
        if (!SteamVr.Running || !ToolkitApi.Acquire()) return null;
        try { return ToolkitApi.DriverActive ? ToolkitApi.ReadEyeImage(500) != null : null; }
        finally { ToolkitApi.Release(); }
    }
    static bool _rumbleOn;

    public override void OnShown()
    {
        // Ergebnis „nicht feststellbar“ beim naechsten Oeffnen neu pruefen (z. B. SteamVR inzwischen gestartet)
        if (_unlockedProbe is { IsCompleted: true } t && (!t.IsCompletedSuccessfully || t.Result == null)) _unlockedProbe = null;
        base.OnShown();
    }

    protected override void Build()
    {
        JsonObject s = null;
        try { s = VrConfig.Section(VrConfig.Read(), Sec); } catch { }
        int I(string k, int d) => (int)Math.Round(VrConfig.Num(s, k) ?? d);
        bool Bo(string k, bool d) => VrConfig.Bool(s, k) ?? d;

        // ---- Treiber-Stand
        var st = new StackPanel();
        var tk = ToolkitGuard.Check();
        bool tuning = DriverHasTuning();
        if (tk.State == TkState.Eigenbau && tuning)
            st.Children.Add(Ui.Status(Level.Ok, "Eigenbau-Toolkit mit Feinabstimmung ist aktiv – Änderungen wirken sofort, auch mitten im Spiel."));
        else if (tk.State == TkState.Eigenbau)
            st.Children.Add(Ui.Status(Level.Warn, "Der installierte Eigenbau-Treiber ist eine ältere Version ohne Feinabstimmung. Neue Version einsetzen (SteamVR startet dabei neu), dann wirken die Werte."));
        else
            st.Children.Add(Ui.Status(Level.Warn, "Die Werte für Bewegung, Sticks, Trigger und Finger wirken nur mit dem Eigenbau-Toolkit-Treiber. Installiert ist: " + tk.Text));
        if (!(tk.State == TkState.Eigenbau && tuning) && File.Exists(ToolkitGuard.EigenbauDll))
            st.Children.Add(Ui.Buttons(Ui.Btn("Eigenbau mit Feinabstimmung einsetzen", async (b, _) => await Ui.Guard(async () =>
            {
                if (!Ui.Confirm("Den Eigenbau-Treiber jetzt einsetzen? Der aktuelle Treiber wird gesichert, SteamVR startet neu (ein laufendes Spiel wird beendet).")) return;
                await ToolkitGuard.Reinstall(); Refresh();
            }, b as Button), true)));
        st.Children.Add(Ui.Status(Level.Info, "Alle Werte sind am Anfang neutral – dann verhält sich alles genau wie mit dem Original-Toolkit. Jede Änderung wird vorher gesichert."));
        Add(Ui.Card("Treiber", st));

        // ---- Bewegung / Laserpointer
        var mv = new StackPanel();
        mv.Children.Add(Ui.Row("Zitterfilter", Ui.Tune(0, 100, I("toolsPoseSmoothing", 0), 1, v => v < 0.5 ? "aus" : $"{v:F0} %", v => Set("toolsPoseSmoothing", (int)v, 0, "zitterfilter"), 0),
            "Gleicht kleines Handzittern aus (20 % ≈ ein Fünftel, 75 % ≈ zwei Drittel weniger Zittern). Verfälscht nichts: Tasten, Sticks und Trigger werden nicht angefasst, die Hand weicht höchstens 0,6–3 mm bzw. 0,15–0,8° ab und nur, solange sie fast still ist. Bei echter Bewegung folgt sie sofort, beim Stillhalten läuft sie exakt auf die echte Position zurück."));
        mv.Children.Add(Ui.Row("Sprungfilter", Ui.Tune(0, 200, I("toolsJumpHold", 0), 10, v => v < 5 ? "aus" : $"{v:F0} ms", v => Set("toolsJumpHold", (int)v, 0, "sprungfilter"), 0),
            "Fängt plötzliche Sprünge ab, die nicht zu den Bewegungssensoren passen. Echte Schläge und Schwünge werden nicht verzögert. Der Wert ist die Zeit, in der ein Sprung zurückspringen darf, bevor die neue Position weich übernommen wird (empfohlen: 100 ms)."));
        mv.Children.Add(Ui.Row("Handwinkel", Ui.Tune(-45, 45, I("toolsPosePitchDeg", 0), 1, v => $"{v:+0;−0;0}°", v => Set("toolsPosePitchDeg", (int)v, 0, "handwinkel"), 0),
            "Neigt Hand, Waffe und Laserpointer gegenüber dem Controller. Plus = zeigt weiter nach oben. Hilft, wenn der Zeiger beim natürlichen Halten zu tief oder zu hoch zielt."));
        Add(Ui.Card("Bewegung & Laserpointer", mv));

        // ---- Sticks
        var sk = new StackPanel();
        sk.Children.Add(Ui.Row("Totzone", Ui.Tune(0, 50, I("toolsStickDeadzone", 0), 1, v => v < 0.5 ? "aus" : $"{v:F0} %", v => Set("toolsStickDeadzone", (int)v, 0, "stick-totzone"), 0),
            "So weit muss der Stick ausgelenkt sein, bevor sich etwas tut. Höher = kein ungewolltes Wandern/Drehen."));
        sk.Children.Add(Ui.Row("Kennlinie", Ui.Tune(50, 300, I("toolsStickCurve", 100), 5, v => Math.Abs(v - 100) < 1 ? "linear" : v < 100 ? $"schnell {v / 100:F2}" : $"fein {v / 100:F2}", v => Set("toolsStickCurve", (int)v, 100, "stick-kennlinie"), 100),
            "Rechts (fein) = kleine Auslenkungen bewegen sehr genau, volle Geschwindigkeit erst am Rand. Links (schnell) = reagiert schon bei kleinen Bewegungen kräftig. 1,00 = linear wie original."));
        Add(Ui.Card("Analog-Sticks", sk));

        // ---- Trigger
        var tr = new StackPanel();
        tr.Children.Add(Ui.Row("Weg beginnt bei", Ui.Tune(0, 60, I("toolsTriggerStart", 0), 1, v => $"{v:F0} %", v => Set("toolsTriggerStart", (int)v, 0, "trigger-beginn"), 0),
            "Erst ab hier zählt der Trigger. Höher = leichtes Antippen löst nicht versehentlich aus."));
        tr.Children.Add(Ui.Row("Voll gedrückt bei", Ui.Tune(40, 100, I("toolsTriggerEnd", 100), 1, v => $"{v:F0} %", v => Set("toolsTriggerEnd", (int)v, 100, "trigger-ende"), 100),
            "Hier gilt der Trigger schon als ganz durchgedrückt. Niedriger = Schuss/Greifen löst früher aus, weniger Kraft nötig. Liegt mindestens 10 % über dem Beginn (sonst passt der Treiber es an)."));
        Add(Ui.Card("Trigger L2 / R2", tr));

        // ---- Finger
        var fg = new StackPanel();
        bool fOn = Bo("toolsFingerTracking", true);
        fg.Children.Add(Ui.Row("Fingerbewegung", Ui.Switch(fOn ? "an" : "aus", fOn, v => SetBool("toolsFingerTracking", v, true, "fingerbewegung")),
            "Aus = die virtuelle Hand bleibt ruhig offen, die Finger zucken nicht mehr mit. Tasten funktionieren weiterhin normal."));
        fg.Children.Add(Ui.Row("Finger-Empfindlichkeit", Ui.Tune(25, 400, I("toolsFingerGain", 100), 5, v => $"{v:F0} %", v => Set("toolsFingerGain", (int)v, 100, "finger-empfindlichkeit"), 100),
            "Wie stark die Annäherungs-Sensoren an L1/L2/R1/R2 reagieren (Finger knapp über der Taste). Höher = Finger werden früher als gekrümmt erkannt. Die Berührung der Tasten selbst ist ein fester Sensor und nicht einstellbar."));
        Add(Ui.Card("Finger & Hand", fg));

        // ---- Vibration
        var vb = new StackPanel();
        int vs = SonyConfig.VibrationStrength;
        vb.Children.Add(Ui.Row("Controller-Vibration", Seg("cvib", new (string, object)[] { ("Aus", 0), ("Schwach", 1), ("Mittel", 2), ("Stark (Standard)", 3) }, vs, v => _ = Ui.Guard(async () =>
        {
            await Task.Run(() => SonyConfig.Set("Controller", "VibrationStrength", (int)v));
            AppLog.Ok($"Controller-Vibration auf „{new[] { "Aus", "Schwach", "Mittel", "Stark" }[(int)v]}“ gestellt – wirkt nach einem SteamVR-Neustart.");
            Refresh();
        })), "Gleiche Einstellung wie im Menü „PS VR2-Einstellungen“ – Sonys Treiber kennt nur diese vier Stufen, stufenlos geht hier nicht. Wirkt nach einem Neustart von SteamVR."));
        bool enh = Bo("useEnhancedHaptics", true);
        vb.Children.Add(Ui.Row("Erweiterte Haptik (Toolkit)", Ui.Switch(enh ? "an" : "aus", enh, v => { SetBool("useEnhancedHaptics", v, true, "erweiterte-haptik"); TestSoon(); }),
            "Aus = Sonys Original-Vibration (dumpfer und kräftiger). An = Vibration des Toolkits mit einstellbarer Tonhöhe. Wirkt sofort (mit dem aktuellen Eigenbau-Treiber)."));
        if (enh) vb.Children.Add(Ui.Row("Tonhöhe des Brummens", Ui.Tune(25, 150, I("toolsHapticPitch", 100), 5, v => $"{v:F0} %", v => { _pitch = (int)v; TestSoon(); }, 100, needApply: false),
            "Niedriger = tiefer und dumpfer, höher = heller. 100 % = wie vom Spiel vorgegeben. Die Controller vibrieren beim Verstellen kurz mit."));
        vb.Children.Add(Ui.Row("Vibration testen", Ui.Btn("Testen", (_, _) => TestSoon()),
            "Beide Controller vibrieren kurz mit der aktuellen Einstellung. SteamVR muss laufen, die Controller müssen an sein. Die Stufe „Controller-Vibration“ oben wirkt erst nach einem SteamVR-Neustart."));
        vb.Children.Add(Ui.Buttons(Ui.Btn("SteamVR jetzt neu starten", async (b, _) => await Ui.Guard(async () =>
        {
            if (!Ui.Confirm("SteamVR jetzt neu starten? Ein laufendes Spiel wird beendet.")) return;
            await SteamVr.Restart(); Refresh();
        }, b as Button))));

        vb.Children.Add(new TextBlock { Text = "Vibration der Brille", Style = Ui.S("H2"), Margin = new Thickness(0, 14, 0, 6) });
        if (_unlockedProbe == null) { _unlockedProbe = Task.Run(ProbeUnlocked); _unlockedProbe.ContinueWith(_ => Dispatcher.BeginInvoke(Refresh)); }
        bool? unlocked = _unlockedProbe.IsCompletedSuccessfully ? _unlockedProbe.Result : null;
        vb.Children.Add(Ui.Status(unlocked == true ? Level.Ok : Level.Warn, unlocked switch
        {
            true => "Deine Brille ist freigeschaltet (Jailbreak) – die Vibration der Brille funktioniert.",
            false => "Deine Brille hat Sonys Original-Firmware: Die Vibration der Brille ist dann gesperrt. Der Befehl wird angenommen, aber die Brille vibriert nicht – laut PSVR2 Toolkit geht das nur mit „Jailbreak“ (veränderte Brillen-Firmware, mit Risiko). Das ist kein Defekt; Spiele am PC nutzen die Brillen-Vibration ohnehin nicht.",
            _ => _unlockedProbe.IsCompleted ? "Ob die Brille die Vibration unterstützt, lässt sich nur mit laufendem SteamVR und Toolkit prüfen." : "Prüfe, ob die Brille die Vibration unterstützt …",
        }));
        vb.Children.Add(Ui.Row("Stärke (Frequenz)", Ui.Tune(10, 25, _rumbleHz, 1, v => $"{v:F0} Hz", v =>
        {
            _rumbleHz = (int)v;
            if (_rumbleOn) ToolkitApi.Rumble(_rumbleHz);
        }, 20), "10 Hz = sanft, 25 Hz = kräftig (die Brille kann nur 10–25 Hz)."));
        vb.Children.Add(Ui.Row("Dauerhaft an", Ui.Switch(_rumbleOn ? "an" : "aus", _rumbleOn, v =>
        {
            if (v)
            {
                if (!ToolkitApi.Acquire()) { AppLog.Warn("Brillen-Vibration: " + ToolkitApi.LastError); Refresh(); return; }
                int r = ToolkitApi.Rumble(_rumbleHz);
                if (r != 0) { ToolkitApi.Release(); AppLog.Warn(r == -1 ? "Brillen-Vibration: Toolkit-Treiber läuft nicht (SteamVR an? Toolkit installiert?)." : $"Brillen-Vibration abgelehnt ({r})."); Refresh(); return; }
                _rumbleOn = true; AppLog.Ok($"Brillen-Vibration an ({_rumbleHz} Hz).");
            }
            else StopRumble();
            Refresh();
        }), "Spiele am PC steuern die Vibration der Brille nicht selbst – hier kannst du sie von Hand ein- und ausschalten."));
        vb.Children.Add(Ui.Buttons(Ui.Btn("2 Sekunden testen", async (b, _) => await Ui.Guard(async () =>
        {
            if (_rumbleOn) return;
            if (!ToolkitApi.Acquire()) { AppLog.Warn("Brillen-Vibration: " + ToolkitApi.LastError); return; }
            try
            {
                int r = ToolkitApi.Rumble(_rumbleHz);
                if (r != 0) { AppLog.Warn(r == -1 ? "Brillen-Vibration: Toolkit-Treiber läuft nicht." : $"Brillen-Vibration abgelehnt ({r})."); return; }
                await Task.Delay(2000);
                ToolkitApi.Rumble(0);
                AppLog.Ok("Brillen-Vibration getestet.");
            }
            finally { ToolkitApi.Release(); }
        }, b as Button))));
        Add(Ui.Card("Vibration", vb));

        // ---- Grenzen
        var no = new StackPanel();
        no.Children.Add(Ui.Status(Level.Info, "Links/Rechts tauschen: Die Sense-Controller sind je Hand geformt (Tasten, Leuchtring, Halteform). Für Linkshänder bitte die Einstellung im jeweiligen Spiel nutzen – dort werden Waffe/Werkzeug richtig auf die andere Hand gelegt."));
        no.Children.Add(Ui.Status(Level.Info, "Hand-Tracking ohne Controller: Weder Sonys PC-Treiber noch das Toolkit können das. Die Kameras der Brille liefern dafür keine Handerkennung – das wäre ein eigenes, sehr großes Projekt mit Bilderkennung."));
        Add(Ui.Card("Nicht möglich", no));

        // ---- Zuruecksetzen
        Add(Ui.Buttons(Ui.Btn("Alles auf Standard zurücksetzen", async (b, _) => await Ui.Guard(async () =>
        {
            if (!Ui.Confirm("Alle Werte dieser Seite (außer Controller-Vibration) auf Standard zurücksetzen?")) return;
            await Task.Run(() => VrConfig.Update("feinabstimmung-standard", c =>
            {
                var x = VrConfig.Section(c, Sec);
                if (x == null) return;
                foreach (var k in new[] { "toolsPoseSmoothing", "toolsJumpHold", "toolsPosePitchDeg", "toolsStickDeadzone", "toolsStickCurve", "toolsTriggerStart", "toolsTriggerEnd", "toolsFingerGain", "toolsFingerTracking", "toolsHapticPitch", "useEnhancedHaptics" })
                    x.Remove(k);
            }));
            AppLog.Ok("Feinabstimmung auf Standard zurückgesetzt.");
            Refresh();
        }, b as Button))));
    }

    /// <summary>Segmentwahl, die auch einen eigenen (nicht aufgefuehrten) Wert anzeigt.</summary>
    static StackPanel Seg(string group, (string, object)[] opts, int current, Action<object> changed)
    {
        var list = opts.ToList();
        if (!list.Any(o => (int)o.Item2 == current)) list.Add(($"eigener Wert ({current})", current));
        return Ui.Segments(group, list, current, changed);
    }

    // Testimpuls und Tonhoehe gebuendelt senden: hoechstens alle 0,4 s, immer mit dem neuesten Reglerwert
    DispatcherTimer _testTimer;
    int? _pitch;

    void TestSoon()
    {
        if (_testTimer == null)
        {
            _testTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _testTimer.Tick += async (_, _) =>
            {
                _testTimer.Stop();
                int? pitch = _pitch; _pitch = null;
                await Ui.Guard(() => Task.Run(() =>
                {
                    if (!SteamVr.Running)
                    {
                        if (pitch is int p) VrConfig.Update($"brumm-tonhoehe-{p}", c => VrConfig.Section(c, Sec, true)["toolsHapticPitch"] = p);
                        else AppLog.Warn("Vibration testen: Dafür muss SteamVR laufen.");
                        return;
                    }
                    if (pitch is int live) VrConfig.SetLive(Sec, "toolsHapticPitch", live);
                    VrConfig.SetLive(Sec, "toolsHapticTest", (int)(Environment.TickCount64 & 0x3FFFFFFF));
                }));
            };
        }
        if (!_testTimer.IsEnabled) _testTimer.Start();
    }

    void Set(string key, int value, int def, string reason) => _ = Ui.Guard(async () =>
    {
        await Task.Run(() => VrConfig.Update($"{reason}-{value}", c =>
        {
            var x = VrConfig.Section(c, Sec, true);
            if (value == def) x.Remove(key); else x[key] = value;
        }));
        AppLog.Ok($"Feinabstimmung: {reason} = {value}.");
        Refresh();
    });

    void SetBool(string key, bool value, bool def, string reason) => _ = Ui.Guard(async () =>
    {
        await Task.Run(() => VrConfig.Update($"{reason}-{(value ? "an" : "aus")}", c =>
        {
            var x = VrConfig.Section(c, Sec, true);
            if (value == def) x.Remove(key); else x[key] = value;
        }));
        AppLog.Ok($"Feinabstimmung: {reason} {(value ? "an" : "aus")}.");
        Refresh();
    });

    /// <summary>Hat der gerade laufende Treiber die Feinabstimmung? (steht in seiner Startmeldung in vrserver.txt)</summary>
    public static bool DriverHasTuning()
    {
        try
        {
            var f = Path.Combine(SteamVr.SteamPath, "logs", "vrserver.txt");
            if (!File.Exists(f)) return false;
            using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(fs);
            return r.ReadToEnd().Contains("Eigenbau PSVR2-Tools, Feinabstimmung");
        }
        catch { return false; }
    }

    // ---------------------------------------------------------------- fuer Tastenkuerzel (ohne Seite, mit Sprachansage)
    static readonly int[] SmoothLevels = { 0, 15, 35, 55, 75 };
    static readonly string[] SmoothNames = { "aus", "leicht", "mittel", "stark", "sehr stark" };

    public static void CycleSmoothing()
    {
        int cur = 0;
        try { cur = (int)Math.Round(VrConfig.Num(VrConfig.Section(VrConfig.Read(), Sec), "toolsPoseSmoothing") ?? 0); } catch { }
        int i = (Array.IndexOf(SmoothLevels, cur) + 1) % SmoothLevels.Length;
        int v = SmoothLevels[i];
        VrConfig.Update($"zitterfilter-{v}", c => { var x = VrConfig.Section(c, Sec, true); if (v == 0) x.Remove("toolsPoseSmoothing"); else x["toolsPoseSmoothing"] = v; });
        Speech.Say("Zitterfilter " + SmoothNames[i], true);
        AppLog.Ok("Zitterfilter: " + SmoothNames[i]);
    }

    public static void ToggleFingers()
    {
        bool on = true;
        try { on = VrConfig.Bool(VrConfig.Section(VrConfig.Read(), Sec), "toolsFingerTracking") ?? true; } catch { }
        bool nv = !on;
        VrConfig.Update($"fingerbewegung-{(nv ? "an" : "aus")}", c => { var x = VrConfig.Section(c, Sec, true); if (nv) x.Remove("toolsFingerTracking"); else x["toolsFingerTracking"] = false; });
        Speech.Say("Fingerbewegung " + (nv ? "an" : "aus"), true);
        AppLog.Ok("Fingerbewegung " + (nv ? "an" : "aus"));
    }

    public static void ToggleRumble()
    {
        if (_rumbleOn) { StopRumble(); Speech.Say("Brillen-Vibration aus", true); return; }
        if (!ToolkitApi.Acquire()) { Speech.Say("Toolkit nicht erreichbar", true); return; }
        if (ToolkitApi.Rumble(_rumbleHz) != 0) { ToolkitApi.Release(); Speech.Say("Brillen-Vibration nicht möglich", true); return; }
        _rumbleOn = true; Speech.Say("Brillen-Vibration an", true); AppLog.Ok($"Brillen-Vibration an ({_rumbleHz} Hz).");
    }

    public static void StopRumble()
    {
        if (!_rumbleOn) return;
        _rumbleOn = false;
        ToolkitApi.Rumble(0);
        ToolkitApi.Release();
        AppLog.Info("Brillen-Vibration aus.");
    }
}
