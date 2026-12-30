using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FramePacer.App.Controls;
using FramePacer.Core;

namespace FramePacer.App.Pages;

/// <summary>Controller-Einstellungen: Zitterfilter, Handwinkel, Sticks, Trigger, Fingersensoren, Vibration.
/// Die Controller-Werte liegen im Abschnitt „playstation_vr2_ex“ und wirken live im Eigenbau-Toolkit-Treiber.</summary>
public sealed class TuningPage : PageBase
{
    public TuningPage()
    {
        Unloaded += (_, _) => DiscardDraft(); // Seite verlassen ohne Übernehmen
        Application.Current.Exit += (_, _) => DiscardDraft();
    }

    public override string Title => "Controller & Vibration";
    public override string Subtitle => "Handzittern, Sticks, Trigger, Fingersensoren und Vibration der Sense-Controller";
    public override string Icon => "";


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
        if (tk.State == TkState.Offiziell)
            st.Children.Add(Ui.Status(Level.Info, "Original-Toolkit aktiv: Ausgegraute Einstellungen gibt es nur mit dem gemoddeten Treiber. Umschalten auf der Seite „System“."));
        else if (tk.State == TkState.Eigenbau && tuning)
            st.Children.Add(Ui.Status(Level.Ok, "Gemoddeter Treiber mit erweiterten Einstellungen ist aktiv – Änderungen wirken sofort, auch mitten im Spiel."));
        else if (tk.State == TkState.Eigenbau)
            st.Children.Add(Ui.Status(Level.Warn, "Der installierte gemoddete Treiber ist eine ältere Version ohne die erweiterten Einstellungen. Neue Version einsetzen (SteamVR startet dabei neu), dann wirken die Werte."));
        else
            st.Children.Add(Ui.Status(Level.Warn, "Die Werte für Bewegung, Sticks, Trigger und Finger wirken nur mit dem gemoddeten Treiber. Installiert ist: " + tk.Text));
        if (tk.State != TkState.Offiziell && !(tk.State == TkState.Eigenbau && tuning) && File.Exists(ToolkitGuard.EigenbauDll))
            st.Children.Add(Ui.Buttons(Ui.Btn("Neuen gemoddeten Treiber einsetzen", async (b, _) => await Ui.Guard(async () =>
            {
                if (!Ui.Confirm("Den gemoddeten Treiber jetzt einsetzen? Der aktuelle Treiber wird gesichert, SteamVR startet neu (ein laufendes Spiel wird beendet).")) return;
                await ToolkitGuard.Reinstall(); Refresh();
            }, b as Button), true)));
        st.Children.Add(Ui.Status(Level.Info, "Alle Werte sind am Anfang neutral – dann verhält sich alles genau wie mit dem Original-Toolkit. Jede Änderung wird vorher gesichert."));
        Add(Ui.Card("Treiber", st));

        // ---- Bewegung / Laserpointer
        var mv = new StackPanel();
        mv.Children.Add(Ui.Row("Zitterfilter", Ui.Tune(0, 100, I("toolsPoseSmoothing", 0), 1, v => v < 0.5 ? "aus" : $"{v:F0} %", v => Set("toolsPoseSmoothing", (int)v, 0, "zitterfilter"), 0),
            "Gleicht kleines Handzittern aus (20 % ≈ ein Fünftel, 75 % ≈ zwei Drittel weniger Zittern). Verfälscht nichts: Tasten, Sticks und Trigger werden nicht angefasst, die Hand weicht höchstens 0,6–3 mm bzw. 0,15–0,8° ab und nur, solange sie fast still ist. Bei echter Bewegung folgt sie sofort, beim Stillhalten läuft sie exakt auf die echte Position zurück."));
        var ledTune = (StackPanel)Ui.Tune(-3, 10, I("toolsLedExtra", 1), 1, v => v == 0 ? "Toolkit" : $"{(v > 0 ? "+" : "−")}{Ui.N(Math.Abs(v) * 0.105, 2)} ms", v => Set("toolsLedExtra", (int)v, 1, "leuchtdauer"), 1);
        var ledWarn = Ui.Status(Level.Warn, "Risikobereich: kürzer als beim Toolkit. Die Kameras können die Ringe verpassen, dann gibt es Aussetzer oder Sprünge. Bei Problemen wieder höher stellen.");
        var ledSlider = (Slider)ledTune.Children[0];
        void LedWarn() => ledWarn.Visibility = ledSlider.Value < -0.5 ? Visibility.Visible : Visibility.Collapsed;
        ledSlider.ValueChanged += (_, _) => LedWarn();
        LedWarn();
        mv.Children.Add(Ui.Row("Leuchtdauer der Ringe", ledTune,
            "Zeit je Blitz im Vergleich zum Toolkit. Standard: +0,10 ms. Ab +0,32 ms leuchten die Ringe eingeschwungen so lang wie bei Sony. Länger kostet Akku. Kürzer als −0,32 ms geht nicht. Wirkt beim nächsten Einregeln, sicher nach einem SteamVR-Neustart."));
        mv.Children.Add(ledWarn);
        bool jgOn = Bo("toolsJumpGuard", false);
        mv.Children.Add(Ui.Row("Sprungwächter", Ui.Switch(jgOn ? "an" : "aus", jgOn, v => SetBool("toolsJumpGuard", v, false, "sprungwaechter")),
            "Fängt Positionssprünge der Kamera-Ortung ab (ab 5 cm), wenn der Beschleunigungssensor im Controller dabei ruhig bleibt. Echte, auch schnelle Bewegung läuft unverändert durch. Die Hand bleibt auf ihrer Bahn und gleicht sich nach etwa 0,1–0,5 s weich an die neue Position an, sie hängt also nie dauerhaft falsch. Standard: aus."));
        mv.Children.Add(Ui.Row("Handwinkel", Ui.Tune(-45, 45, I("toolsPosePitchDeg", 0), 1, v => $"{v:+0;−0;0}°", v => Set("toolsPosePitchDeg", (int)v, 0, "handwinkel"), 0),
            "Neigt Hand, Waffe und Laserpointer gegenüber dem Controller. Plus = zeigt weiter nach oben. Hilft, wenn der Zeiger beim natürlichen Halten zu tief oder zu hoch zielt."));
        Add(Ui.Card("Bewegung & Laserpointer", OwnOnly(mv)));

        // ---- Sticks
        var sk = new StackPanel();
        sk.Children.Add(Ui.Row("Totzone", Ui.Tune(0, 50, I("toolsStickDeadzone", 0), 1, v => v < 0.5 ? "aus" : $"{v:F0} %", v => Set("toolsStickDeadzone", (int)v, 0, "stick-totzone"), 0),
            "So weit muss der Stick ausgelenkt sein, bevor sich etwas tut. Höher = kein ungewolltes Wandern/Drehen."));
        sk.Children.Add(Ui.Row("Höchsttempo", Ui.Tune(20, 100, I("toolsStickMax", 100), 5, v => $"{v:F0} %", v => Set("toolsStickMax", (int)v, 100, "stick-hoechsttempo"), 100),
            "So viel meldet der Stick bei vollem Anschlag. Niedriger = Drehen und Laufen werden langsamer, auch in SteamVR-Menüs. Manche Spiele haben eine eigene Totzone oder unterscheiden Gehen und Rennen nach dem Ausschlag: Passiert bei kleinen Werten nichts mehr, wieder höher stellen. 100 % = wie original."));
        if (I("toolsStickMax", 100) < 100 && !DriverHasStickMax())
            sk.Children.Add(Ui.Status(Level.Warn, "Das Höchsttempo wirkt erst mit dem neuen gemoddeten Treiber (oben einsetzen und SteamVR neu starten)."));
        sk.Children.Add(Ui.Row("Kennlinie", Ui.Tune(50, 300, I("toolsStickCurve", 100), 5, v => Math.Abs(v - 100) < 1 ? "linear" : v < 100 ? $"schnell {v / 100:F2}" : $"fein {v / 100:F2}", v => Set("toolsStickCurve", (int)v, 100, "stick-kennlinie"), 100),
            "Rechts (fein) = kleine Auslenkungen bewegen sehr genau, volle Geschwindigkeit erst am Rand. Links (schnell) = reagiert schon bei kleinen Bewegungen kräftig. 1,00 = linear wie original."));
        Add(Ui.Card("Analog-Sticks", OwnOnly(sk)));

        // ---- Trigger
        var tr = new StackPanel();
        tr.Children.Add(Ui.Row("Weg beginnt bei", Ui.Tune(0, 60, I("toolsTriggerStart", 0), 1, v => $"{v:F0} %", v => Set("toolsTriggerStart", (int)v, 0, "trigger-beginn"), 0),
            "Erst ab hier zählt der Trigger. Höher = leichtes Antippen löst nicht versehentlich aus."));
        tr.Children.Add(Ui.Row("Voll gedrückt bei", Ui.Tune(40, 100, I("toolsTriggerEnd", 100), 1, v => $"{v:F0} %", v => Set("toolsTriggerEnd", (int)v, 100, "trigger-ende"), 100),
            "Hier gilt der Trigger schon als ganz durchgedrückt. Niedriger = Schuss/Greifen löst früher aus, weniger Kraft nötig. Liegt mindestens 10 % über dem Beginn (sonst passt der Treiber es an)."));
        Add(Ui.Card("Trigger L2 / R2", OwnOnly(tr)));

        // ---- Finger
        var fg = new StackPanel();
        bool fOn = Bo("toolsFingerTracking", true);
        fg.Children.Add(Ui.Row("Fingerbewegung", Ui.Switch(fOn ? "an" : "aus", fOn, v => SetBool("toolsFingerTracking", v, true, "fingerbewegung")),
            "Aus = die virtuelle Hand bleibt ruhig offen, die Finger zucken nicht mehr mit. Tasten funktionieren weiterhin normal."));
        fg.Children.Add(Ui.Row("Finger-Empfindlichkeit", Ui.Tune(25, 400, I("toolsFingerGain", 100), 5, v => $"{v:F0} %", v => Set("toolsFingerGain", (int)v, 100, "finger-empfindlichkeit"), 100),
            "Wie stark die Annäherungs-Sensoren an L1/L2/R1/R2 reagieren (Finger knapp über der Taste). Höher = Finger werden früher als gekrümmt erkannt. Die Berührung der Tasten selbst ist ein fester Sensor und nicht einstellbar."));
        Add(Ui.Card("Fingersensoren der Controller", OwnOnly(fg)));

        // ---- Vibration
        var vb = new StackPanel();
        // Aenderungen sind sofort spuerbar (Vorschau), gespeichert wird erst mit "Uebernehmen"
        Button apply = null, discard = null;
        void Draft(string key, JsonNode v)
        {
            if (!_saved.ContainsKey(key))
            {
                // Lesen kann scheitern, waehrend SteamVR die Datei schreibt: dann diese Bewegung auslassen
                try { _saved[key] = VrConfig.Section(VrConfig.Read(), Sec)?[key]?.DeepClone(); }
                catch (InvalidOperationException ex) { AppLog.Warn(ex.Message); return; }
            }
            _draft[key] = v;
            apply.IsEnabled = discard.IsEnabled = true;
            TestSoon();
        }
        int Val(string key) => _draft.TryGetValue(key, out var v) ? v.GetValue<int>() : I(key, 100);
        vb.Children.Add(OwnOnly(Ui.Row("Vibrationsstärke", Ui.Tune(0, 200, Val("toolsHapticStrength"), 10, v => $"{v:F0} %", v => Draft("toolsHapticStrength", (int)v), 100, needApply: false),
            "100 % = wie bisher, 0 % = aus. Mit „Erweiterte Haptik“ ist ab etwa 160 % das Maximum erreicht. Die Stufe im Menü „PS VR2-Einstellungen“ gilt zusätzlich.")));
        bool enh = _draft.TryGetValue("useEnhancedHaptics", out var draftEnh) ? draftEnh.GetValue<bool>() : Bo("useEnhancedHaptics", true);
        vb.Children.Add(Ui.Row("Erweiterte Haptik (Toolkit)", Ui.Switch(enh ? "an" : "aus", enh, v => { Draft("useEnhancedHaptics", v); Refresh(); }),
            "Aus = Sonys Original-Vibration (dumpfer und kräftiger). An = Vibration des Toolkits mit einstellbarer Tonhöhe."));
        if (enh) vb.Children.Add(OwnOnly(Ui.Row("Tonhöhe des Brummens", Ui.Tune(25, 150, Val("toolsHapticPitch"), 5, v => $"{v:F0} %", v => Draft("toolsHapticPitch", (int)v), 100, needApply: false),
            "Niedriger = tiefer und dumpfer, höher = heller. 100 % = wie vom Spiel vorgegeben.")));
        vb.Children.Add(OwnOnly(Ui.Row("Vibration testen", Ui.Btn("Testen", (_, _) => TestSoon()),
            "Beide Controller vibrieren kurz mit der aktuellen Einstellung. SteamVR muss laufen, die Controller müssen an sein.")));
        apply = Ui.Btn("Übernehmen", async (_, _) => await Ui.Guard(async () =>
        {
            var values = _draft.ToDictionary(x => x.Key, x => x.Value.DeepClone());
            _testTimer?.Stop();
            await Task.Run(() => VrConfig.Update("vibration", c =>
            {
                var x = VrConfig.Section(c, Sec, true);
                foreach (var (key, value) in values)
                    if (value.ToJsonString() == (key == "useEnhancedHaptics" ? "true" : "100")) x.Remove(key); else x[key] = value;
            }));
            _draft.Clear(); _saved.Clear();
            AppLog.Ok("Vibration übernommen.");
            Refresh();
        }, apply), true);
        discard = Ui.Btn("Verwerfen", (_, _) => { DiscardDraft(); Refresh(); });
        apply.IsEnabled = discard.IsEnabled = _draft.Count > 0;
        vb.Children.Add(Ui.Row("Änderungen speichern", Ui.Buttons(apply, discard),
            "Du spürst jede Änderung sofort. Gespeichert wird sie erst mit „Übernehmen“; beim Verlassen der Seite ohne Übernehmen gilt wieder der alte Stand."));
        vb.Children.Add(Ui.Buttons(Ui.Btn("SteamVR jetzt neu starten", async (b, _) => await Ui.Guard(async () =>
        {
            if (!Ui.Confirm("SteamVR jetzt neu starten? Ein laufendes Spiel wird beendet.")) return;
            await SteamVr.Restart(); Refresh();
        }, b as Button))));

        Add(Ui.Card("Vibration", vb));

        // ---- Grenzen
        var no = new StackPanel();
        no.Children.Add(Ui.Status(Level.Info, "Links/Rechts tauschen: Die Sense-Controller sind je Hand geformt (Tasten, Leuchtring, Halteform). Für Linkshänder bitte die Einstellung im jeweiligen Spiel nutzen – dort werden Waffe/Werkzeug richtig auf die andere Hand gelegt."));
        Add(Ui.Card("Nicht möglich", no));

        // ---- Zuruecksetzen
        Add(Ui.Buttons(Ui.Btn("Alles auf Standard zurücksetzen", async (b, _) => await Ui.Guard(async () =>
        {
            if (!Ui.Confirm("Alle Werte dieser Seite (außer Controller-Vibration) auf Standard zurücksetzen?")) return;
            await Task.Run(() => VrConfig.Update("erweitert-standard", c =>
            {
                var x = VrConfig.Section(c, Sec);
                if (x == null) return;
                foreach (var k in new[] { "toolsPoseSmoothing", "toolsLedExtra", "toolsPosePitchDeg", "toolsStickDeadzone", "toolsStickCurve", "toolsStickMax", "toolsTriggerStart", "toolsTriggerEnd", "toolsFingerGain", "toolsFingerTracking", "toolsJumpGuard", "toolsHapticPitch", "toolsHapticStrength", "useEnhancedHaptics" })
                    x.Remove(k);
            }));
            _draft.Clear(); _saved.Clear();
            AppLog.Ok("Controller & Vibration auf Standard zurückgesetzt.");
            Refresh();
        }, b as Button))));
    }

    // Vorschau und Testimpuls gebuendelt senden: hoechstens alle 0,4 s, immer mit dem neuesten Stand
    DispatcherTimer _testTimer;
    static readonly Dictionary<string, JsonNode> _draft = new(), _saved = new();

    void TestSoon()
    {
        if (_testTimer == null)
        {
            _testTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _testTimer.Tick += async (_, _) =>
            {
                _testTimer.Stop();
                var preview = _draft.ToDictionary(x => x.Key, x => x.Value.DeepClone());
                await Ui.Guard(() => Task.Run(() =>
                {
                    if (!SteamVr.Running) { AppLog.Warn("Vibration spüren: Dafür muss SteamVR laufen."); return; }
                    foreach (var (key, value) in preview) VrConfig.SetLive(Sec, key, value);
                    VrConfig.SetLive(Sec, "toolsHapticTest", (int)(Environment.TickCount64 & 0x3FFFFFFF));
                }));
            };
        }
        if (!_testTimer.IsEnabled) _testTimer.Start();
    }

    /// <summary>Nicht uebernommene Vorschau zuruecknehmen.</summary>
    void DiscardDraft()
    {
        _testTimer?.Stop();
        if (_draft.Count == 0) return;
        // Je Wert einzeln: scheitert einer (z. B. Vorschau noch nie gesendet), werden die uebrigen trotzdem zurueckgesetzt
        if (SteamVr.Running)
            foreach (var key in _draft.Keys)
                try { VrConfig.SetLive(Sec, key, _saved.GetValueOrDefault(key)?.DeepClone()); }
                catch (Exception ex) { AppLog.Warn($"Vorschau „{key}“ nicht zurückgesetzt: {ex.Message}"); }
        _draft.Clear(); _saved.Clear();
    }

    static bool DriverHasStickMax() => DriverLogContains("Eigenbau PSVR2-Tools, Feinabstimmung 2");

    /// <summary>Hat der gerade laufende Treiber die Feinabstimmung? (steht in seiner Startmeldung in vrserver.txt)</summary>
    public static bool DriverHasTuning() => DriverLogContains("Eigenbau PSVR2-Tools, Feinabstimmung");

    static bool DriverLogContains(string text)
    {
        try
        {
            var f = Path.Combine(SteamVr.SteamPath, "logs", "vrserver.txt");
            if (!File.Exists(f)) return false;
            // Startmeldung steht vorn: zeilenweise und beim ersten Treffer aufhoeren
            using var r = new StreamReader(SteamVr.OpenShared(f));
            while (r.ReadLine() is { } l) if (l.Contains(text)) return true;
            return false;
        }
        catch { return false; }
    }

    // ---------------------------------------------------------------- fuer Tastenkuerzel (ohne Seite, mit Sprachansage)
    static readonly int[] SmoothLevels = { 0, 15, 35, 55, 75 };
    static readonly string[] SmoothNames = { "aus", "leicht", "mittel", "stark", "sehr stark" };

    static bool SayOwnOnly()
    {
        if (!ToolkitGuard.Official) return false;
        Speech.Say("Nur mit dem gemoddeten Treiber", true);
        return true;
    }

    public static void CycleSmoothing()
    {
        if (SayOwnOnly()) return;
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
        if (SayOwnOnly()) return;
        bool on = true;
        try { on = VrConfig.Bool(VrConfig.Section(VrConfig.Read(), Sec), "toolsFingerTracking") ?? true; } catch { }
        bool nv = !on;
        VrConfig.Update($"fingerbewegung-{(nv ? "an" : "aus")}", c => { var x = VrConfig.Section(c, Sec, true); if (nv) x.Remove("toolsFingerTracking"); else x["toolsFingerTracking"] = false; });
        Speech.Say("Fingerbewegung " + (nv ? "an" : "aus"), true);
        AppLog.Ok("Fingerbewegung " + (nv ? "an" : "aus"));
    }

}
