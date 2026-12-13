using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FramePacer.App.Controls;
using FramePacer.Core;
using static FramePacer.App.Pages.AllInOnePage;

namespace FramePacer.App.Pages;

/// <summary>Headset-Test: prueft alles, was sich an der PS VR2 am PC pruefen laesst – Anschluss (USB/Treiber), Sensoren (Kamera-/IMU-Raten,
/// Naeherungssensor, IPD-Rad), Display und Bildausgabe, Vibration, Eye-Tracking (beide Augenkameras) und Kopf-Tracking.
/// Gefuehrt mit Anweisungen am Bildschirm, in der Brille und per Sprache; am Ende eindeutig: Hardware / Software / Umgebung.</summary>
public sealed class HeadsetTestPage : PageBase
{
    public override string Title => "Headset-Test";
    public override string Subtitle => "Alles an der Brille prüfen: Anschluss, Sensoren, Display, Vibration, Eye-Tracking, Tracking";
    public override string Icon => "";

    sealed class Step { public string Name, Desc; public string State = "offen"; public List<Finding> Findings = new(); }
    sealed class Question { public int Step; public string Text; public string[] Options; public int Answer = -1; public Action<int> Resolve; }

    List<Step> _steps = NewSteps();
    static List<Step> NewSteps() => new()
    {
        new() { Name = "Anschluss & Sensoren", Desc = "USB-Teilgeräte, Treiber, Kamera- und Bewegungssensor-Raten" },
        new() { Name = "Annäherungssensor & Ruhelage", Desc = "Absetzen/Aufsetzen erkannt, Ruhe-Messung auf dem Tisch" },
        new() { Name = "Display & Bildausgabe", Desc = "Farbflächen für Pixelfehler, gleichmäßige Bildrate" },
        new() { Name = "Linsenabstand (IPD-Rad)", Desc = "Rad-Sensor, Schärfe" },
        new() { Name = "Vibration der Brille", Desc = "Vibrationsmotor" },
        new() { Name = "Eye-Tracking", Desc = "beide Augenkameras, Blickrichtung, Lidschlag" },
        new() { Name = "Kopf-Tracking", Desc = "Kameras der Brille beim Umsehen" },
        new() { Name = "Deine Beobachtungen", Desc = "kurze Fragen am Ende" },
    };

    CancellationTokenSource _cts;
    bool _done;
    // Sprachansagen / Anweisungen in der Brille: gemeinsam fuer Gesamttest und Headset-Test, bleiben nach Neustart erhalten
    static bool _voice { get => AppSettings.Current.TestVoice; set { AppSettings.Current.TestVoice = value; AppSettings.Current.Save(); } }
    static bool _overlay { get => AppSettings.Current.TestOverlay; set { AppSettings.Current.TestOverlay = value; AppSettings.Current.Save(); } }
    string _report, _eyePng;
    readonly List<Question> _questions = new();
    TaskCompletionSource<bool> _answered;
    readonly TextBlock _now = new() { FontSize = 22, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _todo = new() { FontSize = 16, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    readonly TextBlock _state = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 8) };
    HeadsetOverlay _hud;
    FieldOverlay _field;
    HmdProbe.Tail _tail;
    BitmapSource _eyeImage;
    bool _unlocked;   // Brille freigeschaltet (Jailbreak): Vibration und Kamerabilder verfuegbar

    static void Detach(FrameworkElement e) { if (e.Parent is Panel p) p.Children.Remove(e); }

    // ================================================================ Oberflaeche
    protected override void Build()
    {
        bool busy = _cts != null;
        Detach(_now); Detach(_todo); Detach(_state);

        var start = new StackPanel();
        if (!busy)
        {
            start.Children.Add(Ui.Status(Level.Info, "Prüft alles, was sich an der PS VR2 am PC prüfen lässt – nacheinander, mit Anweisung in der Brille und per Sprache. Dauer ca. 4 Minuten."));
            start.Children.Add(Ui.Status(Level.Info, "Du brauchst: SteamVR läuft, die Brille in der Hand, einen Tisch zum Ablegen. Controller sind nicht nötig. Ändert nichts – liest nur Daten und misst."));
            start.Children.Add(Ui.Row("Sprachansagen", Ui.Switch(_voice ? "an" : "aus", _voice, v => { _voice = v; Refresh(); })));
            start.Children.Add(Ui.Row("Anweisungen in der Brille", Ui.Switch(_overlay ? "an" : "aus", _overlay, v => { _overlay = v; Refresh(); })));
            start.Children.Add(Ui.Buttons(Ui.Btn("Headset-Test starten", async (_, _) => await Run(), true)));
        }
        else
        {
            start.Children.Add(_now); start.Children.Add(_todo); start.Children.Add(_state);
            start.Children.Add(Ui.Buttons(Ui.Btn("Abbrechen", (_, _) => { _cts?.Cancel(); _answered?.TrySetResult(false); })));
        }
        Add(Ui.Card(busy ? "Jetzt" : "Headset-Test", start, busy ? null : "Ein Durchlauf – am Ende steht eindeutig, ob an der Brille etwas defekt ist."));

        // ---- Fragen (am Ende, Brille abgesetzt)
        if (busy && _answered != null && !_answered.Task.IsCompleted && _questions.Count > 0)
        {
            var q = new StackPanel();
            q.Children.Add(Ui.Status(Level.Warn, "Fast fertig: Brille absetzen und diese Fragen beantworten – dann wird ausgewertet."));
            for (int i = 0; i < _questions.Count; i++)
            {
                var qu = _questions[i];
                q.Children.Add(new TextBlock { Text = qu.Text, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 4) });
                q.Children.Add(Ui.Segments("hq" + i, qu.Options.Select((o, k) => (o, (object)k)), qu.Answer >= 0 ? qu.Answer : null, v => { qu.Answer = (int)v; Refresh(); }));
            }
            var btn = Ui.Btn("Auswerten", (_, _) => _answered?.TrySetResult(true), true);
            btn.IsEnabled = _questions.All(x => x.Answer >= 0);
            q.Children.Add(Ui.Buttons(btn));
            Add(Ui.Card("Deine Beobachtungen", q));
        }

        // ---- Fortschritt / Befunde
        var list = new StackPanel();
        foreach (var s in _steps)
        {
            var lvl = s.State == "läuft" ? Level.Warn : s.State == "übersprungen" ? Level.Info : s.Findings.Count == 0 ? Level.Info : LevelOf(Worst(s.Findings));
            var head = $"{Glyph(s)}  {s.Name}" + (s.State == "offen" ? "  – " + s.Desc : s.State == "läuft" ? "  – läuft …" : "");
            list.Children.Add(new TextBlock { Text = head, Style = Ui.S("H2"), FontSize = 15, Margin = new Thickness(0, 8, 0, 4), Foreground = Ui.LevelBrush(lvl == Level.Info && s.State != "offen" ? Level.Ok : lvl) });
            foreach (var f in s.Findings)
            {
                list.Children.Add(Ui.Status(LevelOf(f.Cat), $"{CatText(f.Cat)}: {f.Text}"));
                if (f.Beleg != null) list.Children.Add(Ui.Status(Level.Info, "    Beleg: " + f.Beleg));
                if (f.Tun != null) list.Children.Add(Ui.Status(Level.Info, "    Zu tun: " + f.Tun));
            }
        }
        Add(Ui.Card("Prüfungen", list));

        // ---- Augenkamera-Bild
        if (_eyeImage != null)
        {
            var sp = new StackPanel();
            sp.Children.Add(new Image { Source = _eyeImage, Height = 200, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left });
            sp.Children.Add(Ui.Status(Level.Info, "So sehen die Infrarot-Kameras deine Augen (eine Bildhälfte je Auge). Beide Hälften sollten ein Auge mit Pupille zeigen."));
            Add(Ui.Card("Augenkameras", sp));
        }

        // ---- Gesamturteil
        if (_done && !busy)
        {
            var all = _steps.SelectMany(s => s.Findings).ToList();
            var sp = new StackPanel();
            var (lvl, text) = Overall(all);
            if (lvl == Level.Bad) text = text.Replace("HARDWARE-DEFEKT ERKANNT", "HARDWARE-DEFEKT AN DER BRILLE");
            sp.Children.Add(new TextBlock { Text = text, FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = Ui.LevelBrush(lvl), Margin = new Thickness(0, 0, 0, 10) });
            foreach (var c in new[] { Cat.Hardware, Cat.Software, Cat.Umgebung })
            {
                var fs = all.Where(f => f.Cat == c).ToList();
                if (fs.Count == 0) continue;
                sp.Children.Add(new TextBlock { Text = CatText(c), Style = Ui.S("H2"), Margin = new Thickness(0, 6, 0, 4) });
                foreach (var f in fs) sp.Children.Add(Ui.Status(LevelOf(c), f.Text + (f.Tun != null ? " → " + f.Tun : "")));
            }
            if (_report != null)
                sp.Children.Add(Ui.Buttons(Ui.Btn("Bericht öffnen", (_, _) => Process.Start(new ProcessStartInfo(_report) { UseShellExecute = true })),
                                           Ui.Btn("Ordner öffnen", (_, _) => Process.Start(new ProcessStartInfo(Path.GetDirectoryName(_report)) { UseShellExecute = true }))));
            Add(Ui.Card("Ergebnis", sp));
        }
    }

    static string Glyph(Step s) => s.State switch
    {
        "läuft" => "⏳", "übersprungen" => "⏭", "offen" => "○",
        _ => Worst(s.Findings) switch { Cat.Hardware => "🔧", Cat.Software => "⚙", Cat.Umgebung => "💡", _ => "✓" },
    };

    // ================================================================ Anweisungen
    void Tell(string now, string todo, string state = null, Level lvl = Level.Info, bool hud = false, string speak = null)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _now.Text = now; _todo.Text = todo ?? ""; _state.Text = state ?? ""; _state.Foreground = Ui.LevelBrush(lvl);
            if (_overlay)
            {
                if (hud) { _field?.Hide(); _hud ??= new HeadsetOverlay(); _hud.Show(now, todo, state, lvl); }
                else _hud?.Hide();
            }
        });
        if (speak != null && _voice) Speech.Say(speak, true);
    }

    /// <summary>Grosse Bildflaeche in der Brille zeigen (blendet die Anweisungstafel aus).</summary>
    void Field(Action<FieldOverlay> show) => Dispatcher.Invoke(() =>
    {
        _hud?.Hide();
        _field ??= new FieldOverlay();
        show(_field);
    });
    void FieldOff() => Dispatcher.Invoke(() => _field?.Hide());

    void SetStep(int i, string state) => Dispatcher.Invoke(() => { _steps[i].State = state; Refresh(); });
    void AddF(int i, Finding f) => Dispatcher.Invoke(() => { _steps[i].Findings.Add(f); Refresh(); });
    void Ask(int step, string text, string[] options, Action<int> resolve) => _questions.Add(new Question { Step = step, Text = text, Options = options, Resolve = resolve });

    void Wait(double seconds, CancellationToken ct, Action<double> tick = null)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < seconds) { ct.ThrowIfCancellationRequested(); tick?.Invoke(seconds - sw.Elapsed.TotalSeconds); Thread.Sleep(100); }
    }

    // ================================================================ Ablauf
    async Task Run()
    {
        _steps = NewSteps(); _done = false; _report = null; _eyePng = null; _eyeImage = null; _questions.Clear(); _answered = null; _unlocked = false;
        _cts = new CancellationTokenSource();
        Refresh();
        var ct = _cts.Token;
        try { await Task.Run(() => RunCore(ct), ct); }
        catch (OperationCanceledException) { AppLog.Info("Headset-Test abgebrochen."); }
        catch (Exception ex) { AppLog.Bad("Headset-Test: " + ex.Message); MessageBox.Show(ex.Message, "PSVR2 Master Toolkit", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally
        {
            try { ToolkitApi.Rumble(0); } catch { }
            _hud?.Dispose(); _hud = null; _field?.Dispose(); _field = null;
            _cts.Dispose(); _cts = null; _done = true; _answered = null;
            try { _report = WriteReport(); } catch (Exception ex) { AppLog.Warn("Bericht nicht gespeichert: " + ex.Message); }
            var (lvl, text) = Overall(_steps.SelectMany(s => s.Findings).ToList());
            AppLog.Add(lvl, "Headset-Test: " + text);
            Refresh();
        }
    }

    void RunCore(CancellationToken ct)
    {
        if (_voice) Speech.Say("Headset-Test startet. Ich sage dir bei jedem Schritt, was zu tun ist.", true);

        // ======== 0. Anschluss & Sensoren
        SetStep(0, "läuft"); Tell("1/8  Anschluss & Sensoren", "Läuft automatisch – nichts zu tun. Brille noch nicht aufsetzen.");
        var usb = HmdProbe.UsbParts();
        var usbPresent = usb.Where(u => u.Present).ToList();
        var usbProblem = usbPresent.Where(u => u.Problem != 0).ToList();
        if (usb.Count == 0 || usbPresent.Count == 0)
            AddF(0, new(Cat.Hardware, "Die Brille ist in Windows nicht per USB angeschlossen.", "Kein USB-Teilgerät „PS VR2“ (VID 054C/PID 0CDE) vorhanden",
                "PC-Adapter: Netzteil an, USB-Kabel am PC (USB 3, direkt am Mainboard), Brillenkabel fest eingesteckt. Bleibt es: Kabel/Adapter defekt."));
        else if (usbProblem.Count > 0)
            AddF(0, new(Cat.Software, $"{usbProblem.Count} USB-Teilgerät(e) der Brille mit Treiberproblem: {string.Join(", ", usbProblem.Select(u => $"{u.Name} (Code {u.Problem})"))}.",
                "Windows-Geräte-Manager meldet ein Problem", "Brille am PC-Adapter ab- und wieder anstecken; bleibt es: PS VR2-App über Steam „Dateien überprüfen“."));
        else if (usbPresent.Count < 12)
            AddF(0, new(Cat.Hinweis, $"Nur {usbPresent.Count} von 13 USB-Teilgeräten der Brille aktiv.", string.Join(", ", usbPresent.Select(u => u.Name)), "Brille ab- und wieder anstecken, dann Test wiederholen."));
        else AddF(0, new(Cat.Ok, $"USB-Anschluss in Ordnung: alle {usbPresent.Count} Teilgeräte der Brille (Steuerung, Status, Audio, Daten 1–9) ohne Fehler."));
        if (usbPresent.Any(u => u.Name.Contains("Audio")))
            AddF(0, new(Cat.Ok, "Audio-Teil der Brille (Kopfhöreranschluss/Mikrofon) ist in Windows angemeldet."));

        if (!SteamVr.Running || SteamVr.NamespaceBroken)
        {
            AddF(0, new(Cat.NichtGeprueft, SteamVr.Running ? "SteamVR-Verbindungsdienst hängt." : "SteamVR läuft nicht – die übrigen Prüfungen brauchen SteamVR.",
                Tun: SteamVr.Running ? "Unten links „SteamVR neu starten“, dann erneut testen." : "SteamVR starten und den Test erneut starten."));
            SetStep(0, "fertig"); for (int i = 1; i < _steps.Count; i++) SetStep(i, "übersprungen");
            return;
        }
        var info = HmdProbe.ReadInfo();
        if (info == null || !info.Connected)
        {
            AddF(0, new(usbPresent.Count > 0 ? Cat.Software : Cat.Hardware, "SteamVR sieht die Brille nicht.",
                usbPresent.Count > 0 ? "Windows sieht die Brille per USB, SteamVR aber nicht" : "Weder Windows noch SteamVR sehen die Brille",
                usbPresent.Count > 0 ? "SteamVR neu starten; bleibt es: PS VR2-App prüfen (Toolkit-Seite „System“)." : "Kabel und PC-Adapter prüfen (DisplayPort und USB)."));
            SetStep(0, "fertig"); for (int i = 1; i < _steps.Count; i++) SetStep(i, "übersprungen");
            return;
        }
        AddF(0, new(Cat.Ok, $"Brille verbunden: {info.Model}, Seriennr. {info.Serial}, Firmware {info.Firmware}, Bildrate {info.DisplayHz:F0} Hz" + (string.IsNullOrEmpty(info.DriverVersion) ? "." : $", Treiber {info.DriverVersion}.")));

        var testStart = DateTime.Now;
        var (_, ipdNow) = HmdProbe.ReadLatest();

        var tk = ToolkitGuard.Check();
        bool capi = tk.State is TkState.Eigenbau or TkState.Offiziell && ToolkitApi.Acquire();
        bool capiActive = capi && ToolkitApi.DriverActive;
        if (!capiActive) AddF(0, new(Cat.Hinweis, "PSVR2 Toolkit nicht aktiv – Vibration und Eye-Tracking können nicht geprüft werden.", tk.Text + (ToolkitApi.LastError != null ? " / " + ToolkitApi.LastError : ""), "Toolkit einsetzen (Seite „System“), dann wiederholen."));
        else
        {
            // Mit Sonys Original-Firmware sind Brillen-Vibration, Durchsicht-Kamerabild und Augenkamera-Bild gesperrt
            // (laut PSVR2 Toolkit nur mit „Jailbreak“). Erkennbar daran, dass kein Augenkamera-Bild ankommt.
            _unlocked = ToolkitApi.ReadEyeImage(400) != null;
            AddF(0, _unlocked
                ? new(Cat.Ok, "Brille ist freigeschaltet (Jailbreak): Vibration der Brille und Kamerabilder sind verfügbar.")
                : new(Cat.Ok, "Brille mit Sonys Original-Firmware (kein Jailbreak). Vibration der Brille, Durchsicht-Kamerabild und Augenkamera-Bild sind dann gesperrt – das ist normal und kein Defekt."));
        }
        SetStep(0, "fertig");

        _tail = new HmdProbe.Tail();
        try
        {
            ProximityAndRest(ct);
            DisplayStep(info, ct);
            IpdStep(ipdNow, ct);
            if (capiActive) VibrationStep(ct); else { AddF(4, new(Cat.NichtGeprueft, "Vibration nicht geprüft – Toolkit nicht aktiv.")); SetStep(4, "übersprungen"); }
            if (capiActive) EyeStep(ct); else { AddF(5, new(Cat.NichtGeprueft, "Eye-Tracking nicht geprüft – Toolkit nicht aktiv.")); SetStep(5, "übersprungen"); }
            HeadTrackingStep(ct);
        }
        finally { if (capi) ToolkitApi.Release(); }
        Rates(testStart);

        // ======== 7. Fragen
        FieldOff();
        SetStep(7, "läuft");
        if (_questions.Count > 0)
        {
            Tell("8/8  Deine Beobachtungen", "Brille absetzen und am Bildschirm die Fragen beantworten.", null, Level.Warn, hud: true,
                speak: "Fertig mit den Messungen. Bitte setz die Brille ab und beantworte am Bildschirm noch ein paar kurze Fragen.");
            _answered = new TaskCompletionSource<bool>();
            Dispatcher.Invoke(Refresh);
            if (!_answered.Task.GetAwaiter().GetResult()) throw new OperationCanceledException();
            foreach (var q in _questions) q.Resolve(q.Answer);
        }
        AddF(7, new(Cat.Ok, _questions.Count == 0 ? "Keine Fragen nötig." : $"{_questions.Count} Antwort(en) ausgewertet."));
        SetStep(7, "fertig");
        var (lvl, _) = Overall(_steps.SelectMany(s => s.Findings).ToList());
        if (_voice) Speech.Say(lvl == Level.Bad ? "Headset-Test fertig. Achtung: An der Brille wurde ein Hardware-Problem gefunden. Details stehen in der App." :
                               lvl == Level.Warn ? "Headset-Test fertig. Keine defekte Hardware gefunden, es gibt Hinweise. Siehe App." : "Headset-Test fertig. Die Brille ist in Ordnung.", true);
    }

    /// <summary>Kamera- und Sensor-Raten: nur Meldungen aus der Testzeit (Brille aufgesetzt) – direkt nach einem
    /// SteamVR-Start oder im Standby meldet der Treiber 0, das waere ein Fehlalarm.</summary>
    void Rates(DateTime since)
    {
        var (rates, _) = HmdProbe.ReadLatest(since);
        if (rates == null)
        {
            AddF(0, new(Cat.NichtGeprueft, "Kamera-/Sensor-Raten wurden während des Tests nicht gemeldet (der Treiber meldet sie einmal pro Minute).", Tun: "Test etwas länger laufen lassen bzw. wiederholen."));
            return;
        }
        string beleg = $"Bewegungssensor {rates.Imu}/s, Kamerabilder {rates.Img}/s, Tracking {rates.Trk}/s, LED-Erkennung {rates.Led}/s (Soll: ca. 2000 / 60 / 60 / 60), gemeldet {rates.Time:HH:mm:ss}";
        if (rates.Imu < 500) AddF(0, new(Cat.Hardware, "Bewegungssensor (IMU) der Brille liefert kaum Daten.", beleg, "Brille ab-/anstecken, SteamVR neu starten. Bleibt es: Sensor defekt (Service)."));
        else if (rates.Trk < 50 || rates.Led < 50) AddF(0, new(Cat.Umgebung, "Tracking-Kameras der Brille liefern zu wenige Bilder.", beleg,
            "USB-Port wechseln (USB 3, direkt am Mainboard, kein Hub/Frontanschluss). Bleibt es an allen Ports: Kabel/Adapter oder Kameras prüfen lassen."));
        else AddF(0, new(Cat.Ok, "Tracking-Kameras und Bewegungssensor liefern volle Rate.", beleg +
            (rates.Img < 50 ? " · der Kamerabild-Strom (Durchsicht/Raumansicht) läuft nur mit Jailbreak – ohne ist ~1/s normal" : "")));
    }

    // ---------------------------------------------------------------- 1. Annaeherungssensor & Ruhelage
    static int Activity() { if (!VrLink.Acquire(out _)) return -1; try { return FramePacer.OpenVR.ActivityLevel(0); } catch { return -1; } finally { VrLink.Release(); } }

    void ProximityAndRest(CancellationToken ct)
    {
        SetStep(1, "läuft");
        Tell("2/8  Brille ablegen", "Brille abnehmen und ruhig auf den Tisch legen – die Kameras vorne zeigen in den Raum. Nicht mehr berühren.", "Warte, bis die Brille abgelegt ist …", Level.Warn,
            speak: "Schritt zwei. Bitte nimm die Brille ab und leg sie ruhig auf den Tisch, die Kameras vorne zeigen in den Raum. Dann nicht mehr berühren.");
        _tail.Reset();
        bool off = false; var sw = Stopwatch.StartNew(); double offFor = 0;
        while (sw.Elapsed.TotalSeconds < 45 && !off)
        {
            ct.ThrowIfCancellationRequested();
            _tail.Poll();
            int a = Activity();
            offFor = a is 0 or 3 or 4 ? offFor + 0.2 : 0;
            off = _tail.Proximity.Any(p => p.to == 0) || offFor >= 1.5;
            Tell("2/8  Brille ablegen", "Brille abnehmen und ruhig auf den Tisch legen – Kameras zeigen in den Raum.", $"Warte, bis die Brille abgelegt ist … ({45 - (int)sw.Elapsed.TotalSeconds} s)", Level.Warn);
            Thread.Sleep(200);
        }
        if (off) AddF(1, new(Cat.Ok, "Annäherungssensor: Absetzen erkannt."));
        else Ask(1, "Hast du die Brille im Schritt „Brille ablegen“ wirklich abgesetzt und hingelegt?", new[] { "Ja", "Nein / zu spät" },
            a => AddF(1, a == 0 ? new(Cat.Hardware, "Annäherungssensor erkennt das Absetzen nicht.", "Brille lag ab, aber der Treiber meldete weiter „aufgesetzt“", "Sensor innen zwischen den Linsen reinigen und Test wiederholen. Bleibt es: Sensor defekt (Service).")
                               : new(Cat.NichtGeprueft, "Absetzen nicht geprüft.")));

        // Ruhe-Messung
        Tell("2/8  Ruhe-Messung", "Brille liegen lassen, nicht berühren – 10 Sekunden.", "Messe …", Level.Info, speak: off ? "Gut. Jetzt zehn Sekunden nicht berühren." : null);
        Wait(2, ct);
        var pos = new List<(double x, double y, double z, double fx, double fy, double fz)>(); int n = 0;
        var swr = Stopwatch.StartNew();
        if (VrLink.Acquire(out _))
            try
            {
                while (swr.Elapsed.TotalSeconds < 8)
                {
                    ct.ThrowIfCancellationRequested();
                    var p = FramePacer.OpenVR.GetPoses()[0]; n++;
                    if (p.PoseIsValid != 0 && p.TrackingResult == FramePacer.OpenVR.TrackingOk) pos.Add((p.X, p.Y, p.Z, -p.M02, -p.M12, -p.M22));
                    if (n % 20 == 0) Tell("2/8  Ruhe-Messung", "Brille liegen lassen, nicht berühren.", $"noch {8 - (int)swr.Elapsed.TotalSeconds} s");
                    Thread.Sleep(10);
                }
            }
            finally { VrLink.Release(); }
        double validPct = n == 0 ? 0 : 100.0 * pos.Count / n;
        if (pos.Count < 200) AddF(1, new(Cat.NichtGeprueft, $"Ruhe-Messung nicht möglich – die Brille hatte auf dem Tisch kaum Tracking ({validPct:F0} %).", Tun: "Brille so hinlegen, dass die Kameras frei in den beleuchteten Raum sehen, und wiederholen."));
        else
        {
            double mx = pos.Average(q => q.x), my = pos.Average(q => q.y), mz = pos.Average(q => q.z);
            double jit = Math.Sqrt(pos.Average(q => (q.x - mx) * (q.x - mx) + (q.y - my) * (q.y - my) + (q.z - mz) * (q.z - mz))) * 1000;
            double fx = pos.Average(q => q.fx), fy = pos.Average(q => q.fy), fz = pos.Average(q => q.fz), fl = Math.Sqrt(fx * fx + fy * fy + fz * fz);
            double ang = Math.Sqrt(pos.Average(q => { double d = (q.fx * fx + q.fy * fy + q.fz * fz) / fl; return Math.Pow(Math.Acos(Math.Clamp(d, -1, 1)) * 180 / Math.PI, 2); }));
            string beleg = $"Positionsunruhe {jit:F2} mm, Drehunruhe {ang:F3}°, Tracking {validPct:F0} %";
            if (jit <= 0.5 && ang <= 0.05) AddF(1, new(Cat.Ok, "Ruhelage: Brille liegt ruhig – Bewegungssensor und Kameras rauschen nicht.", beleg));
            else if (jit <= 2) AddF(1, new(Cat.Hinweis, "Ruhelage: leichte Unruhe – meist Licht/Umgebung.", beleg, "Raum gleichmäßig beleuchten, Kameras vorne reinigen."));
            else AddF(1, new(Cat.Umgebung, "Ruhelage: Brille „wackelt“ im Liegen deutlich.", beleg, "Licht verbessern, keine Spiegel/glänzenden Flächen, Kameras reinigen. Bleibt es bei gutem Licht: Kamera-Test (Seite Controller) machen."));
        }

        // Wieder aufsetzen
        _tail.Reset();
        Tell("2/8  Brille aufsetzen", "Brille jetzt wieder aufsetzen.", "Warte auf die Brille …", Level.Warn, hud: true, speak: "Danke. Setz die Brille jetzt wieder auf.");
        bool on = false; sw.Restart();
        while (sw.Elapsed.TotalSeconds < 60 && !on)
        {
            ct.ThrowIfCancellationRequested();
            _tail.Poll();
            on = _tail.Proximity.Any(p => p.to == 1) || Activity() == 1;
            Tell("2/8  Brille aufsetzen", "Brille jetzt wieder aufsetzen.", $"Warte auf die Brille … ({60 - (int)sw.Elapsed.TotalSeconds} s)", Level.Warn, hud: true);
            Thread.Sleep(250);
        }
        if (on) AddF(1, new(Cat.Ok, "Annäherungssensor: Aufsetzen erkannt."));
        else Ask(1, "Hast du die Brille im Schritt „Brille aufsetzen“ wieder aufgesetzt?", new[] { "Ja", "Nein / zu spät" },
            a => AddF(1, a == 0 ? new(Cat.Hardware, "Annäherungssensor erkennt das Aufsetzen nicht.", "Brille war auf, aber der Treiber meldete „abgesetzt“", "Sensor innen zwischen den Linsen reinigen, wiederholen. Bleibt es: Sensor defekt (Service).")
                               : new(Cat.NichtGeprueft, "Aufsetzen nicht geprüft.")));
        Wait(1.5, ct);
        SetStep(1, "fertig");
    }

    // ---------------------------------------------------------------- 2. Display & Bildausgabe
    void DisplayStep(HmdProbe.Info info, CancellationToken ct)
    {
        SetStep(2, "läuft");
        Tell("3/8  Display", "Du siehst gleich große Farbflächen. Suche helle oder dunkle Punkte, Flecken und Streifen. Schließe dazwischen abwechselnd ein Auge.", null, Level.Info,
            speak: "Schritt drei, Display. Du siehst gleich Farbflächen. Achte auf helle oder dunkle Punkte, Flecken oder Streifen. Schließe zwischendurch abwechselnd ein Auge und vergleiche.");
        Speech.Wait(9000);
        var colors = new (string name, Color c, string hint)[]
        {
            ("Weiß", Colors.White, "Weiß: dunkle Punkte oder Flecken?"),
            ("Schwarz", Colors.Black, "Schwarz: leuchtende Punkte?"),
            ("Rot", Color.FromRgb(255, 0, 0), "Rot: Punkte oder Streifen?"),
            ("Grün", Color.FromRgb(0, 255, 0), "Grün: Punkte oder Streifen?"),
            ("Blau", Color.FromRgb(0, 0, 255), "Blau: Punkte oder Streifen?"),
            ("Grau", Color.FromRgb(40, 40, 40), "Dunkelgrau: Wolken, Streifen, ein Auge anders?"),
        };
        var frames = new Dictionary<uint, FramePacer.FrameTiming>();
        bool vr = VrLink.Acquire(out _);
        try
        {
            foreach (var (name, c, hint) in colors)
            {
                Field(f => f.ShowColor(c, hint));
                Tell($"3/8  Display: {name}", hint + " Abwechselnd ein Auge schließen.");
                if (_voice) Speech.Say(name, true);
                var sw = Stopwatch.StartNew();
                while (sw.Elapsed.TotalSeconds < 5)
                {
                    ct.ThrowIfCancellationRequested();
                    if (vr) try { foreach (var t in FramePacer.OpenVR.GetFrameTimings(64)) frames[t.FrameIndex] = t; } catch { }
                    Thread.Sleep(250);
                }
            }
        }
        finally { if (vr) VrLink.Release(); }
        FieldOff();

        var ft = frames.Values.OrderBy(f => f.FrameIndex).ToList();
        if (ft.Count < 100) AddF(2, new(Cat.NichtGeprueft, "Bildausgabe nicht gemessen (SteamVR lieferte keine Bildzeiten)."));
        else
        {
            double dur = ft[^1].SystemTimeInSeconds - ft[0].SystemTimeInSeconds;
            double hz = dur > 0 ? ft.Sum(f => (double)f.NumFramePresents) / dur : 0;
            long dropped = ft.Sum(f => (long)f.NumDroppedFrames);
            int late = ft.Count(f => f.NumMisPresented > 0);
            string beleg = $"{hz:F1} Hz gemessen (Brille meldet {info.DisplayHz:F0} Hz), {dropped} verworfene, {late} verspätete Bilder in {dur:F0} s";
            bool hzOk = info.DisplayHz <= 0 || Math.Abs(hz - info.DisplayHz) <= 2;
            if (hzOk && dropped == 0 && late <= ft.Count / 200) AddF(2, new(Cat.Ok, "Bildausgabe an die Brille gleichmäßig.", beleg));
            else if (!hzOk) AddF(2, new(Cat.Software, "Die Brille läuft nicht mit ihrer eingestellten Bildrate.", beleg, "SteamVR neu starten; Bildrate unter „SteamVR & Brille“ prüfen."));
            else AddF(2, new(Cat.Hinweis, "Einzelne Aussetzer in der Bildausgabe – ohne Spiel meist Grafikkarte/Windows im Hintergrund.", beleg, "Andere Programme schließen, Test wiederholen."));
        }
        Ask(2, "Display: Ist dir bei den Farbflächen etwas aufgefallen?",
            new[] { "Nein, alles gleichmäßig", "Einzelne Punkte (Pixelfehler)", "Deutliche Flecken oder Streifen", "Ein Auge sah anders aus (Farbe/Helligkeit)", "Konnte ich nicht erkennen" },
            a => AddF(2, a switch
            {
                0 => new(Cat.Ok, "Display: keine Pixelfehler, Flecken oder Unterschiede gesehen."),
                1 => new(Cat.Hardware, "Display: Pixelfehler gesehen.", "Eigene Beobachtung bei den Farbflächen", "Linsen reinigen (Staub sieht ähnlich aus) und Test wiederholen. Bleibt der Punkt an derselben Stelle: Pixelfehler – bei Garantie reklamieren."),
                2 => new(Cat.Hardware, "Display: deutliche Flecken oder Streifen gesehen.", "Eigene Beobachtung bei den Farbflächen", "Leichte Wolken in Dunkelgrau sind bei OLED normal. Deutliche Streifen/Flecken in allen Farben: Display defekt (Service)."),
                3 => new(Cat.Hardware, "Display: ein Auge zeigt Farbe/Helligkeit anders.", "Eigene Beobachtung beim Augen-Vergleich", "Linsen reinigen, wiederholen. Bleibt es: eines der beiden Displays weicht ab (Service)."),
                _ => new(Cat.NichtGeprueft, "Display-Sichtprüfung nicht beurteilt."),
            }));
        SetStep(2, "fertig");
    }

    // ---------------------------------------------------------------- 3. IPD-Rad
    void IpdStep(int ipdStart, CancellationToken ct)
    {
        SetStep(3, "läuft");
        _tail.Reset();
        string Big(int v) => v > 0 ? $"Linsenabstand: {v} mm" : "Linsenabstand: –";
        int cur = ipdStart;
        Field(f => f.ShowGrid(Big(cur), "Rad oben links an der Brille: langsam ganz in eine Richtung, dann ganz in die andere, dann zurück auf scharf."));
        Tell("4/8  Linsenabstand", "Dreh das Rad oben links an der Brille langsam bis zum einen Ende, dann zum anderen Ende und dann zurück, bis die Schrift scharf ist.", null, Level.Info,
            speak: "Schritt vier, Linsenabstand. Dreh das Rad oben links an der Brille langsam ganz in eine Richtung, dann ganz in die andere, und dann zurück, bis die Schrift scharf ist.");
        int min = int.MaxValue, max = int.MinValue; var sw = Stopwatch.StartNew(); double still = 0; int last = cur;
        while (sw.Elapsed.TotalSeconds < 30)
        {
            ct.ThrowIfCancellationRequested();
            _tail.Poll();
            foreach (var v in _tail.Ipd) { min = Math.Min(min, v); max = Math.Max(max, v); cur = v; }
            _tail.Ipd.Clear();
            still = cur == last ? still + 0.25 : 0; last = cur;
            int c2 = cur;
            Field(f => f.ShowGrid(Big(c2), max - min >= 6 ? "Gut! Jetzt zurück auf deinen Wert, bis die Schrift scharf ist." : "Rad langsam ganz in eine Richtung, dann in die andere drehen."));
            Tell("4/8  Linsenabstand", "Rad oben links drehen: ganz hin, ganz her, zurück auf scharf.", $"{Big(cur)} · bisher {(max >= min ? $"{min}–{max} mm" : "keine Änderung")} · noch {30 - (int)sw.Elapsed.TotalSeconds} s");
            if (max - min >= 6 && still >= 3 && sw.Elapsed.TotalSeconds > 8) break;
            Thread.Sleep(250);
        }
        FieldOff();
        if (max >= min && max - min >= 2) AddF(3, new(Cat.Ok, $"IPD-Rad: Sensor meldet die Drehung ({min}–{max} mm), jetzt eingestellt: {cur} mm."));
        else Ask(3, "Hast du im Schritt „Linsenabstand“ am Rad oben links an der Brille gedreht?", new[] { "Ja, deutlich", "Nein / zu wenig" },
            a => AddF(3, a == 0 ? new(Cat.Hardware, "IPD-Rad: Die Brille meldet keine Änderung des Linsenabstands.", "Rad wurde gedreht, Treiber meldet keinen neuen Wert", "Test wiederholen. Bleibt es: Rad-Sensor/Mechanik defekt (Service).")
                               : new(Cat.NichtGeprueft, "IPD-Rad nicht geprüft.")));
        Ask(3, "Konntest du die feine Schrift in der Mitte des Gitters scharf lesen?", new[] { "Ja", "Erst nach Drehen am Rad", "Nein, nie richtig scharf" },
            a => AddF(3, a == 2 ? new(Cat.Hinweis, "Bild wurde nicht richtig scharf.", "Eigene Beobachtung", "Linsen mit Mikrofasertuch reinigen, Brille tiefer/höher setzen (Kopfband), Abstand zum Auge mit dem Knopf oben verstellen. Brillenträger: Sehhilfe passt evtl. nicht.")
                               : new(Cat.Ok, "Bild wird scharf.")));
        SetStep(3, "fertig");
    }

    // ---------------------------------------------------------------- 4. Vibration
    void VibrationStep(CancellationToken ct)
    {
        SetStep(4, "läuft");
        Tell("5/8  Vibration", "Gleich vibriert die Brille zweimal kurz: erst kräftig, dann sanft." + (_unlocked ? "" : " (Ohne Jailbreak vibriert sie nicht – das ist normal.)"), null, Level.Info, hud: true,
            speak: "Schritt fünf. Gleich vibriert die Brille zweimal kurz, erst kräftig, dann sanft." + (_unlocked ? "" : " Ohne Jailbreak bleibt sie still, das ist normal."));
        Speech.Wait(6000); Wait(0.5, ct);
        int r1 = ToolkitApi.Rumble(25); Wait(1.5, ct); ToolkitApi.Rumble(0); Wait(1.2, ct);
        int r2 = ToolkitApi.Rumble(12); Wait(1.5, ct); ToolkitApi.Rumble(0);
        if (r1 != 0 || r2 != 0) AddF(4, new(Cat.Software, "Der Treiber hat den Vibrationsbefehl abgelehnt.", $"Antwort {r1}/{r2}", "SteamVR neu starten, Toolkit prüfen (Seite „System“)."));
        else Ask(4, "Hast du die Brille im Schritt „Vibration“ vibrieren gespürt?", new[] { "Ja, beide Male", "Nur einmal (die kräftige)", "Nein, gar nicht" },
            a => AddF(4, a switch
            {
                0 => new(Cat.Ok, "Vibrationsmotor der Brille funktioniert (kräftig und sanft)."),
                1 => new(Cat.Hinweis, "Vibration der Brille nur kräftig spürbar.", "Sanfte Stufe nicht gespürt", "Normal, wenn die sanfte Stufe sehr leicht ist – kein Defekt."),
                _ => _unlocked
                    ? new(Cat.Hardware, "Vibrationsmotor der Brille reagiert nicht, obwohl die Brille freigeschaltet ist.", "Befehl wurde vom Treiber angenommen, aber nichts gespürt", "Test wiederholen (Brille fest auf dem Kopf). Bleibt es: Vibrationsmotor defekt (Service).")
                    : new(Cat.Hinweis, "Brille vibriert nicht – normal mit Sonys Original-Firmware (Vibration nur mit Jailbreak laut PSVR2 Toolkit).", "Befehl wurde angenommen, die Original-Firmware führt ihn aber nicht aus", "Kein Defekt. Am PC nutzen Spiele die Brillen-Vibration ohnehin nicht."),
            }));
        SetStep(4, "fertig");
    }

    // ---------------------------------------------------------------- 5. Eye-Tracking
    void EyeStep(CancellationToken ct)
    {
        SetStep(5, "läuft");
        Tell("6/8  Eye-Tracking", "Schau immer genau auf den blauen Punkt. Kopf dabei still halten – nur mit den Augen folgen.", null, Level.Info,
            speak: "Schritt sechs, Eye-Tracking. Schau immer genau auf den blauen Punkt. Halte den Kopf still, nur die Augen bewegen.");
        Speech.Wait(7000);
        var phases = new (string name, double az, double el, bool closed, string say)[]
        {
            ("Mitte", 0, 0, false, "Mitte"), ("Links", -18, 0, false, "Links"), ("Rechts", 18, 0, false, "Rechts"),
            ("Oben", 0, 14, false, "Oben"), ("Unten", 0, -14, false, "Unten"), ("Augen zu", 0, 0, true, "Jetzt beide Augen schließen"),
        };
        var samples = new List<(int ph, ToolkitApi.Gaze g)>();
        byte[] img = null;
        for (int i = 0; i < phases.Length; i++)
        {
            var ph = phases[i];
            var uv = FieldOverlay.AngleToUv(ph.az, ph.el);
            Field(f => f.ShowTarget(uv, ph.closed ? "Augen schließen, bis du den Ton hörst …" : $"Schau auf den Punkt: {ph.name}", ph.closed));
            Tell($"6/8  Eye-Tracking: {ph.name}", ph.closed ? "Beide Augen schließen." : "Auf den blauen Punkt schauen, Kopf still.");
            if (_voice) Speech.Say(ph.say, true);
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < (ph.closed ? 4 : 3))
            {
                ct.ThrowIfCancellationRequested();
                var g = ToolkitApi.ReadGaze(30);
                if (g != null && sw.Elapsed.TotalSeconds >= 1.2) samples.Add((i, g));
                if (i == 0 && img == null && sw.Elapsed.TotalSeconds > 2) img = ToolkitApi.ReadEyeImage(200);
            }
        }
        if (_voice) Speech.Say("Augen auf. Danke.", true);
        FieldOff();
        EvaluateEyes(phases.Select(p => p.name).ToArray(), samples, img);
        SetStep(5, "fertig");
    }

    void EvaluateEyes(string[] names, List<(int ph, ToolkitApi.Gaze g)> s, byte[] img)
    {
        // Augenkamera-Bild
        double meanL = 0, sdL = 0, meanR = 0, sdR = 0;
        if (img != null)
        {
            (double m, double sd) Half(int x0)
            {
                long sum = 0, sq = 0, n = 0;
                for (int y = 0; y < ToolkitApi.EyeImageH; y++) for (int x = x0; x < x0 + ToolkitApi.EyeImageW / 2; x++) { int v = img[y * ToolkitApi.EyeImageW + x]; sum += v; sq += v * v; n++; }
                double m = (double)sum / n; return (m, Math.Sqrt(Math.Max(0, (double)sq / n - m * m)));
            }
            (meanL, sdL) = Half(0); (meanR, sdR) = Half(ToolkitApi.EyeImageW / 2);
            Dispatcher.Invoke(() =>
            {
                var bmp = BitmapSource.Create(ToolkitApi.EyeImageW, ToolkitApi.EyeImageH, 96, 96, PixelFormats.Gray8, null, img, ToolkitApi.EyeImageW);
                bmp.Freeze(); _eyeImage = bmp;
                try
                {
                    var dir = Path.Combine(Paths.Root, "Berichte"); Directory.CreateDirectory(dir);
                    _eyePng = Path.Combine(dir, $"Headsettest_{DateTime.Now:yyyy-MM-dd_HH-mm}_Augenkameras.png");
                    using var fs = File.Create(_eyePng); var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp)); enc.Save(fs);
                }
                catch { _eyePng = null; }
                Refresh();
            });
        }
        string imgBeleg = img == null ? "Augenkamera-Bild nur mit Jailbreak verfügbar" : $"Kamerabild Hälfte 1: Helligkeit {meanL:F0}, Kontrast {sdL:F0} · Hälfte 2: Helligkeit {meanR:F0}, Kontrast {sdR:F0}";
        bool imgDark = img != null && meanL < 6 && meanR < 6;

        if (s.Count < 20)
        {
            bool disabled = false;
            try { disabled = VrConfig.Bool(VrConfig.Section(VrConfig.Read(), "playstation_vr2_ex"), "disableGaze") == true; } catch { }
            AddF(5, disabled ? new(Cat.Software, "Eye-Tracking ist im Toolkit ausgeschaltet (disableGaze).", Tun: "Einstellung „disableGaze“ entfernen, SteamVR neu starten.")
                             : new(Cat.Hardware, "Eye-Tracking liefert keine Blickdaten.", $"{s.Count} Messwerte in 18 s · {imgBeleg}", "Brille ab-/anstecken, SteamVR neu starten, wiederholen. Bleibt es: Eye-Tracking der Brille defekt (Service)."));
            return;
        }
        var open = s.Where(x => names[x.ph] != "Augen zu").Select(x => x.g).ToList();
        double vL = 100.0 * open.Count(g => g.Left.DirValid) / Math.Max(1, open.Count);
        double vR = 100.0 * open.Count(g => g.Right.DirValid) / Math.Max(1, open.Count);
        double pL = Avg(open.Where(g => g.Left.PupilValid).Select(g => (double)g.Left.PupilMm)), pR = Avg(open.Where(g => g.Right.PupilValid).Select(g => (double)g.Right.PupilMm));
        string beleg = $"erkannt: linkes Auge {vL:F0} %, rechtes Auge {vR:F0} % · Pupille {Fmt(pL)} / {Fmt(pR)} mm · {imgBeleg}";

        if (vL < 30 && vR < 30)
        {
            AddF(5, imgDark ? new(Cat.Hardware, "Augenkameras liefern kein Bild (beide schwarz).", beleg, "Brille ab-/anstecken, SteamVR neu starten, wiederholen. Bleibt es: Augenkameras/Infrarot-Beleuchtung defekt (Service).")
                            : new(Cat.Umgebung, "Augen werden kaum erkannt – Kameras liefern Bild, finden aber die Pupillen nicht.", beleg, "Brille mittig und gerade aufsetzen, Linsenabstand passend, Linsen innen reinigen. Mit Sehhilfe: ohne versuchen. Dann wiederholen."));
            return;
        }
        if (vL < 30 || vR < 30)
        {
            string bad = vL < 30 ? "linke" : "rechte";
            AddF(5, new(Cat.Hardware, $"Eye-Tracking: Das {bad} Auge wird nicht erkannt, das andere schon.", beleg,
                $"Linse innen auf der {(vL < 30 ? "linken" : "rechten")} Seite reinigen, Brille mittig aufsetzen, wiederholen. Bleibt es: Augenkamera dieser Seite defekt (Service)."));
        }
        // Folgt der Blick? (Richtungsunterschiede, unabhaengig vom Vorzeichen)
        double M(string ph, Func<ToolkitApi.Gaze, bool> ok, Func<ToolkitApi.Gaze, double> v) => Avg(s.Where(x => names[x.ph] == ph && ok(x.g)).Select(x => v(x.g)));
        double dxC = Math.Abs(M("Rechts", g => g.CombValid, g => g.Cx) - M("Links", g => g.CombValid, g => g.Cx));
        double dyC = Math.Abs(M("Oben", g => g.CombValid, g => g.Cy) - M("Unten", g => g.CombValid, g => g.Cy));
        double dxL = Math.Abs(M("Rechts", g => g.Left.DirValid, g => g.Left.Dx) - M("Links", g => g.Left.DirValid, g => g.Left.Dx));
        double dxR = Math.Abs(M("Rechts", g => g.Right.DirValid, g => g.Right.Dx) - M("Links", g => g.Right.DirValid, g => g.Right.Dx));
        string follow = $"Blickwechsel links↔rechts {Fmt(dxC)} (links {Fmt(dxL)}, rechts {Fmt(dxR)}), oben↔unten {Fmt(dyC)} – erwartet je ca. 0,3–0,6";
        if (vL >= 30 && vR >= 30)
        {
            if (!double.IsNaN(dxC) && dxC >= 0.12 && !double.IsNaN(dyC) && dyC >= 0.08) AddF(5, new(Cat.Ok, "Eye-Tracking: beide Augen erkannt, der Blick folgt den Punkten.", beleg + " · " + follow));
            else if (!double.IsNaN(dxL) && !double.IsNaN(dxR) && Math.Min(dxL, dxR) < 0.05 && Math.Max(dxL, dxR) >= 0.12)
                AddF(5, new(Cat.Hardware, $"Eye-Tracking: Das {(dxL < dxR ? "linke" : "rechte")} Auge folgt dem Blick nicht, das andere schon.", beleg + " · " + follow, "Linse innen reinigen, Brille mittig aufsetzen, wiederholen. Bleibt es: Augenkamera dieser Seite defekt."));
            else AddF(5, new(Cat.Umgebung, "Eye-Tracking: Augen erkannt, aber die Blickrichtung folgt den Punkten nur schwach.", beleg + " · " + follow,
                "Kopf still halten und nur mit den Augen folgen; Brille mittig, Linsenabstand passend. Wiederholen."));
        }
        // Lidschlag
        var closed = s.Where(x => names[x.ph] == "Augen zu").Select(x => x.g).ToList();
        if (closed.Count > 10)
        {
            double cL = 100.0 * closed.Count(g => (g.Left.BlinkValid && g.Left.Blink) || !g.Left.DirValid) / closed.Count;
            double cR = 100.0 * closed.Count(g => (g.Right.BlinkValid && g.Right.Blink) || !g.Right.DirValid) / closed.Count;
            AddF(5, cL >= 50 && cR >= 50 ? new(Cat.Ok, $"Lidschlag erkannt (geschlossen: links {cL:F0} %, rechts {cR:F0} %).")
                                         : new(Cat.Hinweis, $"Geschlossene Augen nur teilweise erkannt (links {cL:F0} %, rechts {cR:F0} %).", Tun: "Augen wirklich ganz schließen und wiederholen."));
        }
        var (lv, gz) = EyeCheck.SteamVrGaze();
        AddF(5, lv == Level.Ok ? new(Cat.Ok, "SteamVR meldet Blicksteuerung für Spiele (Foveated Rendering möglich).") : new(Cat.Software, "SteamVR meldet keine Blicksteuerung für Spiele.", gz, "SteamVR neu starten; bleibt es: Toolkit neu einsetzen."));
    }

    // ---------------------------------------------------------------- 6. Kopf-Tracking
    void HeadTrackingStep(CancellationToken ct)
    {
        SetStep(6, "läuft");
        _tail.Reset();
        const int secs = 20;
        Tell("7/8  Kopf-Tracking", "Schau dich langsam im Raum um: nach links, nach rechts, zur Decke, zum Boden.", $"noch {secs} s", Level.Info, hud: true,
            speak: "Schritt sieben. Schau dich zwanzig Sekunden langsam im Raum um, nach links, nach rechts, zur Decke und zum Boden.");
        long n = 0, ok = 0;
        var sw = Stopwatch.StartNew();
        if (VrLink.Acquire(out _))
            try
            {
                while (sw.Elapsed.TotalSeconds < secs)
                {
                    ct.ThrowIfCancellationRequested();
                    var p = FramePacer.OpenVR.GetPoses()[0]; n++;
                    if (p.PoseIsValid != 0 && p.TrackingResult == FramePacer.OpenVR.TrackingOk) ok++;
                    if (n % 50 == 0) Tell("7/8  Kopf-Tracking", "Langsam umsehen: links, rechts, Decke, Boden.", $"noch {secs - (int)sw.Elapsed.TotalSeconds} s", Level.Info, hud: true);
                    Thread.Sleep(10);
                }
            }
            finally { VrLink.Release(); }
        _tail.Poll();
        double pct = n == 0 ? 0 : 100.0 * ok / n;
        string beleg = $"Tracking {pct:F1} % · Treiber: {_tail.TrackingUnstable}× unsicher, {_tail.TrackingLost}× verloren, {_tail.HmdLost}× Position verloren, {_tail.HmdJump}× Sprung";
        if (pct >= 99 && _tail.TrackingLost == 0 && _tail.HmdLost == 0) AddF(6, new(Cat.Ok, "Kopf-Tracking stabil in alle Richtungen.", beleg));
        else if (pct >= 95 && _tail.TrackingLost == 0) AddF(6, new(Cat.Hinweis, "Kopf-Tracking meist stabil, kurz unsicher (z. B. an der Decke/kahlen Wand).", beleg, "Normal bei strukturlosen Flächen. Für mehr Halt: Raum heller, Poster/Gegenstände im Blickfeld."));
        else AddF(6, new(Cat.Umgebung, "Kopf-Tracking geht beim Umsehen verloren.", beleg,
            "Licht einschalten, Kameras vorne reinigen, Spiegel/Fenster abdecken. Bleibt es bei gutem Licht: Kamera-Test (Seite Controller) zeigt, ob eine Kamera schwächer ist."));
        SetStep(6, "fertig");
    }

    static double Avg(IEnumerable<double> v) { var l = v.Where(x => !double.IsNaN(x)).ToList(); return l.Count == 0 ? double.NaN : l.Average(); }
    static string Fmt(double v) => double.IsNaN(v) ? "–" : v.ToString("F2");

    string WriteReport()
    {
        var dir = Path.Combine(Paths.Root, "Berichte"); Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"Headsettest_{DateTime.Now:yyyy-MM-dd_HH-mm}.txt");
        var sb = new StringBuilder();
        var all = _steps.SelectMany(s => s.Findings).ToList();
        sb.AppendLine($"PSVR2 Master Toolkit – Headset-Test vom {DateTime.Now:dd.MM.yyyy HH:mm}");
        sb.AppendLine("© 2026 U.Meder – PSVR2 Master Toolkit");
        sb.AppendLine(new string('=', 60));
        sb.AppendLine(Overall(all).Item2);
        sb.AppendLine();
        foreach (var s in _steps)
        {
            sb.AppendLine($"[{s.State}] {s.Name}");
            foreach (var f in s.Findings)
            {
                sb.AppendLine($"   {CatText(f.Cat)}: {f.Text}");
                if (f.Beleg != null) sb.AppendLine($"      Beleg: {f.Beleg}");
                if (f.Tun != null) sb.AppendLine($"      Zu tun: {f.Tun}");
            }
            sb.AppendLine();
        }
        if (_eyePng != null) sb.AppendLine("Bild der Augenkameras: " + Path.GetFileName(_eyePng));
        File.WriteAllText(file, sb.ToString(), Encoding.UTF8);
        return file;
    }
}
