using System.Windows;
using System.Windows.Controls;
using FramePacer.App.Controls;
using FramePacer.Core;

namespace FramePacer.App.Pages;

/// <summary>Controller-Pruefung: Bluetooth-Verbindung und Kamera-Tracking der Sense-Controller live messen.</summary>
public sealed class ControllerPage : PageBase
{
    public override string Title => "Controller-Test";
    public override string Subtitle => "Prüfen, ob die Sense-Controller Verbindung und Tracking verlieren";
    public override string Icon => "";

    int _secs = 60;
    CancellationTokenSource _cts;
    ControllerResult _result;
    readonly TextBlock _status = new() { Text = "Bereit. SteamVR starten, Controller einschalten, Brille aufsetzen.", TextWrapping = TextWrapping.Wrap };
    readonly WrapPanel _live = new();
    readonly StackPanel _events = new();
    int _eventCount;

    public ControllerPage() { _status.Style = Ui.S("MutedText"); }

    static void Detach(FrameworkElement e) { if (e.Parent is Panel p) p.Children.Remove(e); }

    protected override void Build()
    {
        bool busy = _cts != null;

        var how = new StackPanel();
        how.Children.Add(Ui.Status(Level.Info, "Bluetooth: Tasten, Trigger und Bewegungssensor gehen per Funk direkt an den Bluetooth-Adapter des PCs."));
        how.Children.Add(Ui.Status(Level.Info, "Kamera-Tracking: Die Position im Raum bestimmen die 4 Kameras der Brille über die Leuchtringe der Controller. Außerhalb ihres Blickfelds (hinter dem Kopf, dicht am Körper, unter dem Lenkrad) schätzt der Treiber nur noch."));
        how.Children.Add(Ui.Status(Level.Info, "Fällt Bluetooth aus, reagiert nichts. Fällt das Tracking aus, stimmt die Position nicht – du triffst daneben oder die Hand „schwimmt“."));
        Add(Ui.Card("Zwei Verbindungen pro Controller", how));
        Add(CameraCard());
        Add(SwapCard(busy));

        // ---- Test
        var ctl = new StackPanel();
        var dur = Ui.Tune(10, 600, _secs, 5, v => v >= 60 ? $"{Math.Floor(v / 60):F0}:{v % 60:00} min" : $"{v:F0} s", v => _secs = (int)v, 60, false);
        dur.IsEnabled = !busy;
        ctl.Children.Add(Ui.Row("Dauer", dur, "Am besten im Spiel testen und so spielen wie sonst – auch die Bewegungen, bei denen es hakt."));
        ctl.Children.Add(busy
            ? Ui.Buttons(Ui.Btn("Abbrechen", (_, _) => _cts?.Cancel()))
            : Ui.Buttons(Ui.Btn("Test starten", async (_, _) => await Start(), true, "Liest nur Daten aus SteamVR und dem Treiberprotokoll – ändert nichts")));
        ctl.Children.Add(new Border { Height = 10 });
        Detach(_status); Detach(_live);
        ctl.Children.Add(_status);
        ctl.Children.Add(_live);
        Add(Ui.Card("Verbindungstest", ctl, "Misst ca. 300-mal pro Sekunde und liest dazu die Meldungen des PSVR2-Treibers mit."));

        if (_result != null) Add(ResultCard());

        Detach(_events);
        var ev = new StackPanel();
        ev.Children.Add(_events);
        if (_events.Children.Count == 0) _events.Children.Add(Ui.Status(Level.Info, "Noch keine Ereignisse."));
        if (_tech != null && !busy) Add(TechCard());
        if (_pose != null && !busy) Add(PoseCard());
        Add(Ui.Card("Ereignisse", ev, "Neueste oben. „Treiber“ = Meldung des PSVR2-Treibers, sonst live gemessen."));

        var bt = new StackPanel();
        var ad = ControllerCheck.BluetoothAdapters();
        bt.Children.Add(Ui.Status(Level.Info, ad.Count == 0 ? "Kein Bluetooth-Adapter über USB gefunden." : "Bluetooth-Adapter: " + string.Join(", ", ad)));
        bt.Children.Add(Ui.Status(WindowsTweaks.UsbSuspendOff ? Level.Ok : Level.Warn, WindowsTweaks.UsbSuspendOff ? "USB-Energiesparen ist aus." : "USB-Energiesparen ist an – kann den Bluetooth-Adapter kurz schlafen legen (Seite „System“)."));
        Add(Ui.Card("Bluetooth am PC", bt));
    }

    // ---------------------------------------------------------------- Kamera-Test nach Bildbereichen
    CancellationTokenSource _camCts;
    CameraTestResult _camResult;
    readonly TextBlock _camStep = new() { TextWrapping = TextWrapping.Wrap, FontSize = 20, FontWeight = FontWeights.SemiBold };
    readonly TextBlock _camHint = new() { TextWrapping = TextWrapping.Wrap, FontSize = 15, Margin = new Thickness(0, 4, 0, 4) };
    readonly TextBlock _camInstr = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
    readonly ZoneMap _camMap = new() { Height = 300, Margin = new Thickness(0, 0, 0, 10) };
    readonly WrapPanel _camLive = new();

    UIElement CameraCard()
    {
        var sp = new StackPanel();
        bool busy = _camCts != null;
        _camInstr.Style = Ui.S("MutedText");
        Detach(_camStep); Detach(_camHint); Detach(_camInstr); Detach(_camMap); Detach(_camLive);
        if (busy)
        {
            sp.Children.Add(_camStep); sp.Children.Add(_camHint); sp.Children.Add(_camInstr);
            sp.Children.Add(_camMap);
            sp.Children.Add(new TextBlock { Text = "Ansicht wie durch die Brille: Kästchen = Bildbereiche der vier Kameras, Punkte L/R = deine Controller. Der Zielbereich ist umrandet und füllt sich, solange der Controller richtig ist.", Style = Ui.S("MutedText"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
            sp.Children.Add(_camLive);
            sp.Children.Add(Ui.Buttons(Ui.Btn("Abbrechen", (_, _) => _camCts?.Cancel())));
        }
        else
        {
            sp.Children.Add(Ui.Status(Level.Info, "Die Brille hat vier Kameras an den Ecken der Front. Jede sieht vor allem ihren Bereich: oben links, oben rechts, unten links, unten rechts."));
            sp.Children.Add(Ui.Status(Level.Info, "Ablauf: Brille aufsetzen, einen Controller nehmen, „Kamera-Test starten“. Eine Stimme sagt dir jeden Bereich an, ob du richtig bist („richtig – halten“) oder in welche Richtung du musst. Gezählt werden nur Sekunden im richtigen Bereich (8 s je Bereich)."));
            sp.Children.Add(Ui.Status(Level.Info, "Fällt am Ende genau eine Ecke ab, ist die Kamera in dieser Ecke verdächtig."));
            sp.Children.Add(Ui.Buttons(Ui.Btn("Kamera-Test starten", async (_, _) => await StartCamera(), true, "Liest nur Positionen aus SteamVR – ändert nichts")));
            if (_camResult != null) sp.Children.Add(CameraResult(_camResult));
        }
        return Ui.Card("Kamera-Test (4 Bildbereiche)", sp, "Prüft, ob eine der vier Kameras schlechter trackt als die anderen.");
    }

    async Task StartCamera()
    {
        if (_cts != null || _camCts != null) return;
        if (!SteamVr.Running) { MessageBox.Show("SteamVR läuft nicht. Bitte erst SteamVR starten, Brille aufsetzen und einen Controller einschalten.", "PSVR2 Master Toolkit", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        _camResult = null; _tech = null; _pose = null; _camCts = new CancellationTokenSource();
        _camStep.Text = "Vorbereiten …"; _camHint.Text = ""; _camInstr.Text = ""; _camLive.Children.Clear(); _camMap.Show(null);
        Refresh();
        try
        {
            var test = new CameraZoneTest();
            test.Changed += pr => Dispatcher.BeginInvoke(() => ShowCamProgress(pr));
            test.Live += zones => Dispatcher.BeginInvoke(() => ShowCamLive(zones));
            var since = DateTime.Now;
            _camResult = await test.Run(8, _camCts.Token);
            await ReadTech(since);
            AppLog.Add(_camResult.Level, "Kamera-Test: " + _camResult.Verdict);
            foreach (var z in _camResult.Zones)
                AppLog.Info($"Kamera-Test {z.Name}: {(z.Samples == 0 ? "keine Daten" : $"{Ui.N(z.TrackedPct, 1)} % getrackt, {z.Losses} Verluste, Unruhe {(double.IsNaN(z.JitterMm) ? "–" : Ui.N(z.JitterMm, 2) + " mm")}, {z.Seconds:F0} s")}");
        }
        catch (OperationCanceledException) { AppLog.Info("Kamera-Test abgebrochen."); }
        catch (Exception ex) { AppLog.Bad(ex.Message); MessageBox.Show(ex.Message, "PSVR2 Master Toolkit", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally { _camCts?.Dispose(); _camCts = null; Refresh(); }
    }

    void ShowCamProgress(CameraZoneTest.Progress pr)
    {
        _camMap.Show(pr);
        if (!pr.Worn) { _camStep.Text = "Brille aufsetzen – der Test wartet"; _camHint.Text = ""; _camHint.Foreground = Ui.B("Warn"); return; }
        if (pr.Finished) { _camStep.Text = "Fertig – Auswertung …"; _camHint.Text = ""; return; }
        _camStep.Text = $"Bereich {pr.StepIdx + 1} von {pr.Total}: {pr.Target.ToUpper()}   ({Math.Min(pr.Counted, pr.Need):F0} / {pr.Need:F0} s)";
        _camHint.Text = pr.Hint;
        _camHint.Foreground = pr.InZone ? Ui.B("Ok") : Ui.B("Warn");
        var order = string.Join(" → ", CameraZoneTest.Steps.Select((s, i) => i < pr.StepIdx ? s.Zone + " ✓" : i == pr.StepIdx ? "[" + s.Zone + "]" : s.Zone));
        _camInstr.Text = pr.Instruction + "  Gezählt wird nur, solange der Controller im umrandeten Bereich ist.\nReihenfolge: " + order;
    }

    void ShowCamLive(List<ZoneStats> zones)
    {
        _camLive.Children.Clear();
        foreach (var z in zones)
        {
            var lvl = z.Samples == 0 ? Level.Info : z.TrackedPct >= 97 ? Level.Ok : z.TrackedPct >= 90 ? Level.Warn : Level.Bad;
            _camLive.Children.Add(Ui.Metric(z.Name, z.Samples == 0 ? "–" : $"{Ui.N(z.TrackedPct, 1)} %", z.Samples == 0 ? "noch keine Daten" : $"{z.Seconds:F0} s · {z.Losses} Verluste", lvl));
        }
    }

    UIElement CameraResult(CameraTestResult r)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        var tiles = new WrapPanel();
        foreach (var z in r.Zones)
        {
            var lvl = z.Samples == 0 ? Level.Info : z.TrackedPct >= 97 ? Level.Ok : z.TrackedPct >= 90 ? Level.Warn : Level.Bad;
            tiles.Children.Add(Ui.Metric(z.Name, z.Samples == 0 ? "–" : $"{Ui.N(z.TrackedPct, 1)} %",
                z.Samples == 0 ? "keine Daten" : $"{z.Losses} Verluste · Unruhe {(double.IsNaN(z.JitterMm) ? "–" : Ui.N(z.JitterMm, 2) + " mm")}", lvl));
        }
        sp.Children.Add(tiles);
        sp.Children.Add(Ui.Status(r.Level, r.Verdict));
        if (r.PausedSeconds >= 1) sp.Children.Add(Ui.Status(Level.Info, $"{r.PausedSeconds:F0} s pausiert, weil die Brille abgesetzt war."));
        sp.Children.Add(Ui.Status(Level.Info, "„Unruhe“ = wie stark die Position zittert, während du den Controller ruhig hältst. Die Mitte dient als Vergleich (dort sehen mehrere Kameras zu)."));
        return sp;
    }
    // ---------------------------------------------------------------- Tausch-Test (welcher Controller ist es?)
    const int SwapSecs = 60;
    TechStats.Result _tech;
    Dictionary<string, PoseLog.Side> _pose;

    async Task ReadTech(DateTime from) => _tech = await Task.Run(() => TechStats.Read(from));

    /// <summary>Positions-Aufzeichnung des Treibers auswerten (der Treiber schliesst seine Dateien erst beim naechsten Messwert).</summary>
    async Task ReadPose(DateTime from, DateTime to, IReadOnlyList<CtlEvent> events)
    {
        PoseLog.Enable(false);
        await Task.Delay(1200);
        _pose = await Task.Run(() => PoseLog.Read(from, to, events));
    }

    UIElement PoseCard()
    {
        var sp = new StackPanel();
        var tiles = new WrapPanel();
        var findings = new List<(string name, PoseLog.Finding f)>();
        foreach (var (name, s) in _pose.OrderBy(p => p.Key))
        {
            if (s.Samples == 0) { tiles.Children.Add(Ui.Metric(name, "–", "keine Aufzeichnung (Eigenbau-Treiber aktiv?)", Level.Info)); continue; }
            tiles.Children.Add(Ui.Metric($"{name} · Positionen", $"{s.Samples}", $"{Ui.N(s.Hz, 0)} pro Sekunde · {s.ImuSamples} Sensorwerte", Level.Info));
            tiles.Children.Add(Ui.Metric($"{name} · Sprünge im Treiber", $"{s.DriverSteps}", "Schritte ab 8 cm zwischen zwei Positionen", s.DriverSteps == 0 ? Level.Ok : Level.Warn));
            findings.AddRange(s.Findings.Select(f => (name, f)));
        }
        sp.Children.Add(tiles);
        bool guard = false;
        try { guard = VrConfig.Bool(VrConfig.Section(VrConfig.Read(), "playstation_vr2_ex"), "toolsJumpGuard") ?? false; } catch { }
        if (guard) sp.Children.Add(Ui.Status(Level.Info, "Der Sprungwaechter war an: Die App misst nach dem Filter, die Aufzeichnung zeigt die Rohdaten davor. Gefilterte Sprünge tauchen in der App also nicht mehr auf."));
        if (_pose.Values.All(s => s.Samples == 0)) { }
        else if (findings.Count == 0) sp.Children.Add(Ui.Status(Level.Ok, "Keine Sprünge in der App gemessen – nichts zu vergleichen."));
        else
        {
            int cam = findings.Count(x => x.f.Cause == PoseLog.Cause.CameraError), real = findings.Count(x => x.f.Cause == PoseLog.Cause.RealMotion);
            sp.Children.Add(Ui.Status(cam > 0 ? Level.Warn : Level.Info, $"{findings.Count} Sprünge: {cam}× Fehler der Kamera-Ortung, {real}× echte Bewegung, {findings.Count - cam - real}× nicht zuzuordnen."));
            foreach (var (name, f) in findings.OrderByDescending(x => x.f.Time))
                sp.Children.Add(Ui.Status(f.Cause == PoseLog.Cause.CameraError ? Level.Warn : Level.Info,
                    $"{f.Time:HH:mm:ss.fff}  {name}: App maß {f.AppCm:F0} cm · Treiber: {Ui.N(f.DriverCm, 0)} cm in {Ui.N(f.StepMs, 0)} ms · Sensor: Ausschlag {Ui.N(f.ImuG, 1)} g, nötig wären mindestens {Ui.N(f.RequiredG, 0)} g. {PoseLog.CauseText(f.Cause)}"));
        }
        sp.Children.Add(Ui.Status(Level.Info, "Aufgezeichnet wird, was der Treiber von Sony bekommt (vor jedem Filter), und der Beschleunigungssensor im Controller. 1 g ist hier der typische Wert der Aufzeichnung. Zum Vergleich unsere Einschätzung: normale Handbewegungen liegen bei wenigen g."));
        return Ui.Card("Positions-Aufzeichnung zum letzten Test", sp, "Zeigt, ob ein Sprung schon in der Kamera-Ortung entsteht oder ob sich der Controller wirklich bewegt hat.");
    }

    UIElement TechCard()
    {
        var sp = new StackPanel();
        var tiles = new WrapPanel();
        foreach (var (name, s) in new[] { ("Links", _tech.Left), ("Rechts", _tech.Right) })
        {
            if (s.Seconds == 0) { tiles.Children.Add(Ui.Metric(name, "–", "keine Treiberdaten", Level.Info)); continue; }
            // Richtwerte: eigene Einschaetzung, keine Sony-Vorgabe
            double two = s.CameraPct(2), none = 100 - s.CameraPct(1), rate = (double)s.Frames / s.Seconds;
            static Level Rate(bool good, bool ok) => good ? Level.Ok : ok ? Level.Warn : Level.Bad;
            tiles.Children.Add(Ui.Metric($"{name} · 2+ Kameras", $"{Ui.N(two, 1)} %", "gut ab 97 % · grenzwertig ab 85 %", Rate(two >= 97, two >= 85)));
            tiles.Children.Add(Ui.Metric($"{name} · keine Kamera", $"{Ui.N(none, 1)} %", "gut unter 1 % · grenzwertig unter 5 %", Rate(none < 1, none < 5)));
            tiles.Children.Add(Ui.Metric($"{name} · Leuchtpunkte", Ui.N(s.LedMean, 1), $"wenigstens {s.LedMin} · gut ab 12 · grenzwertig ab 6", Rate(s.LedMean >= 12, s.LedMean >= 6)));
            tiles.Children.Add(Ui.Metric($"{name} · Tracking-Rate", $"{Ui.N(rate, 0)} /s", "soll 60 · grenzwertig ab 55", Rate(rate >= 59, rate >= 55)));
        }
        sp.Children.Add(tiles);
        sp.Children.Add(Ui.Status(Level.Info, "Leuchtringe zuletzt: " + TechStats.PhaseText(_tech.Phase, _tech.Period) + " · 60 Blitze pro Sekunde"));
        sp.Children.Add(Ui.Status(Level.Info, "Vergleich je Blitz – Sony original: Suchen 4,2–5,3 ms, Verfolgen 3,2 ms, Eingeschwungen 1,3 ms. Toolkit: 3,4 / 2,1 / 0,9 ms, dazu kommt der Wert des Reglers „Leuchtdauer der Ringe“."));
        sp.Children.Add(Ui.Status(Level.Info, "Die Richtwerte sind unsere Einschätzung, keine Vorgabe von Sony. Kurze Ausreißer sind normal, etwa wenn die Hand hinter dem Körper ist."));
        try
        {
            var x = VrConfig.Section(VrConfig.Read(), "playstation_vr2_ex");
            int I(string k, int d) => (int)(VrConfig.Num(x, k) ?? d);
            sp.Children.Add(Ui.Status(Level.Info, $"Einstellungen: Leuchtdauer {(I("toolsLedExtra", 1) >= 0 ? "+" : "")}{Ui.N(I("toolsLedExtra", 1) * 0.105, 2)} ms · Zitterfilter {I("toolsPoseSmoothing", 0)} · " +
                $"Vibration {I("toolsHapticStrength", 100)} % · {(VrConfig.Bool(x, "useEnhancedHaptics") == false ? "Sony-Vibration" : $"erweiterte Haptik, Tonhöhe {I("toolsHapticPitch", 100)} %")}"));
        }
        catch (InvalidOperationException ex) { sp.Children.Add(Ui.Status(Level.Warn, ex.Message)); }
        return Ui.Card("Technik-Übersicht zum letzten Test", sp, "Werte aus dem Protokoll des Eigenbau-Treibers während des Tests.");
    }
    (Level level, string text, string counts)? _swapResult;

    UIElement SwapCard(bool busy)
    {
        var sp = new StackPanel();
        sp.Children.Add(Ui.Status(Level.Info, "Ablauf: 1 Minute normal halten, dann sagt die Stimme „tauschen“, danach 1 Minute mit vertauschten Controllern. Beide Male gleich bewegen."));
        sp.Children.Add(busy
            ? Ui.Buttons(Ui.Btn("Abbrechen", (_, _) => _cts?.Cancel()))
            : Ui.Buttons(Ui.Btn("Tausch-Test starten", async (_, _) => await StartSwap(), true, "Liest nur Daten aus SteamVR und dem Treiberprotokoll – ändert nichts")));
        if (_swapResult is { } r) { sp.Children.Add(Ui.Status(r.level, r.text)); sp.Children.Add(Ui.Status(Level.Info, r.counts)); }
        return Ui.Card("Tausch-Test (2 × 1 Minute)", sp, "Zeigt, ob Sprünge mit dem Controller wandern oder an einer Seite bleiben.");
    }

    async Task StartSwap()
    {
        if (_cts != null || _camCts != null) return;
        if (!SteamVr.Running) { MessageBox.Show("SteamVR läuft nicht. Bitte erst SteamVR starten, Brille aufsetzen und beide Controller einschalten.", "PSVR2 Master Toolkit", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        _swapResult = null; _result = null; _tech = null; _pose = null; _events.Children.Clear(); _eventCount = 0; _live.Children.Clear();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        using var hud = new HeadsetOverlay();
        void Tell(string title, string text) { hud.Show(title, text); Speech.Say(title + ". " + text, true); _status.Text = title + " – " + text; }
        Refresh();
        try
        {
            async Task<ControllerResult> Phase(string title, string text)
            {
                Tell(title, text);
                await Task.Delay(10000, ct);        // Zeit zum Greifen, wird nicht gemessen
                Speech.Say("Messung läuft", true); hud.Hide();
                var chk = new ControllerCheck();
                chk.Live += (list, s, total) => Dispatcher.BeginInvoke(() => ShowLive(list, s, total));
                chk.EventFound += e => Dispatcher.BeginInvoke(() => AddEvent(e));
                var res = await chk.Run(SwapSecs, ct);
                ct.ThrowIfCancellationRequested();
                if (res.Controllers.Count(c => c.EverConnected) < 2) throw new InvalidOperationException("Für den Tausch-Test müssen beide Controller eingeschaltet sein.");
                if (res.PausedSeconds > SwapSecs / 2) throw new InvalidOperationException("Die Brille war zu lange abgesetzt – Test bitte wiederholen.");
                return res;
            }
            PoseLog.Enable(true);
            await Task.Delay(800, ct);
            var since = DateTime.Now;
            var a = await Phase("Durchgang 1 von 2", "Halte die Controller normal, links in der linken Hand. Bewege sie wie beim Spielen.");
            var b = await Phase("Jetzt tauschen", "Nimm den linken Controller in die rechte Hand und den rechten in die linke. Dann genauso bewegen.");
            await ReadTech(since);
            await ReadPose(since, DateTime.Now, a.Events.Concat(b.Events).ToList());
            Tell("Fertig", "Du kannst die Controller zurücktauschen.");
            await Task.Run(() => Speech.Wait());
            int l1 = SwapTest.Jumps(a.Events, "Links"), r1 = SwapTest.Jumps(a.Events, "Rechts");
            int l2 = SwapTest.Jumps(b.Events, "Links"), r2 = SwapTest.Jumps(b.Events, "Rechts");
            var v = SwapTest.Verdict(l1, r1, l2, r2);
            var counts = $"Sprünge ohne vorherigen Verlust – linker Controller: {l1} normal, {l2} vertauscht · rechter Controller: {r1} normal, {r2} vertauscht.";
            _swapResult = (v.level, v.text, counts);
            AppLog.Add(v.level, "Tausch-Test: " + v.text + " " + counts);
            _status.Text = "Fertig.";
        }
        catch (OperationCanceledException) { _status.Text = "Abgebrochen."; }
        catch (Exception ex) { AppLog.Bad(ex.Message); _status.Text = ex.Message; MessageBox.Show(ex.Message, "PSVR2 Master Toolkit", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally { PoseLog.Enable(false); _cts.Dispose(); _cts = null; Refresh(); }
    }

    async Task Start()
    {
        if (_cts != null || _camCts != null) return;
        if (!SteamVr.Running) { MessageBox.Show("SteamVR läuft nicht. Bitte erst SteamVR starten und die Controller einschalten.", "PSVR2 Master Toolkit", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        _result = null; _tech = null; _pose = null; _events.Children.Clear(); _eventCount = 0; _live.Children.Clear();
        _cts = new CancellationTokenSource();
        Refresh();
        try
        {
            var chk = new ControllerCheck();
            chk.Live += (list, s, total) => Dispatcher.BeginInvoke(() => ShowLive(list, s, total));
            chk.EventFound += e => Dispatcher.BeginInvoke(() => AddEvent(e));
            _status.Text = "Suche Controller ...";
            PoseLog.Enable(true);
            await Task.Delay(800, _cts.Token);        // der Treiber liest die Einstellung alle 0,5 s
            var rec = DateTime.Now;
            _result = await chk.Run(_secs, _cts.Token);
            await ReadTech(DateTime.Now.AddSeconds(-_result.Seconds));
            await ReadPose(rec, DateTime.Now, _result.Events);
            _events.Children.Clear(); _eventCount = 0;
            foreach (var e in _result.Events) AddEvent(e);
            if (_result.Controllers.Count == 0) AppLog.Warn("Controller-Test: kein Controller gefunden – eingeschaltet und mit SteamVR verbunden?");
            else AppLog.Add(Verdict(_result).level, "Controller-Test: " + Verdict(_result).text);
            _status.Text = "Fertig.";
        }
        catch (OperationCanceledException) { _status.Text = "Abgebrochen."; }
        catch (Exception ex) { AppLog.Bad(ex.Message); _status.Text = ex.Message; MessageBox.Show(ex.Message, "PSVR2 Master Toolkit", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally { PoseLog.Enable(false); _cts.Dispose(); _cts = null; Refresh(); }
    }

    void ShowLive(List<CtlStats> list, int s, int total)
    {
        _status.Text = list.Count == 0 ? $"Kein Controller gefunden – einschalten (PS-Taste) … {s}/{total} s" : $"Teste … {s}/{total} s – normal weiterspielen.";
        _live.Children.Clear();
        foreach (var c in list)
        {
            var lvl = !c.EverConnected ? Level.Info : !c.Connected ? Level.Bad : !c.Tracked ? Level.Warn : Level.Ok;
            var bat = float.IsNaN(c.Battery) || !c.EverConnected ? "Akku ?" : $"Akku {c.Battery * 100:F0} %{(c.Charging ? " (lädt)" : "")}";
            _live.Children.Add(Ui.Metric(c.Name, c.StateText, $"{bat} · BT-Aussetzer {c.BtDropouts} · Tracking-Verluste {c.TrackLosses}", lvl));
        }
    }

    void AddEvent(CtlEvent e)
    {
        if (_eventCount == 0) _events.Children.Clear();
        _eventCount++;
        _events.Children.Insert(0, Ui.Status(e.Level, $"{e.TimeText}  {e.Device}: {e.Kind} – {e.Detail}"));
        while (_events.Children.Count > 200) _events.Children.RemoveAt(_events.Children.Count - 1);
    }

    static (Level level, string text) Verdict(ControllerResult r)
    {
        if (r.Seconds > 0 && r.PausedSeconds >= r.Seconds - 1) return (Level.Warn, "Die Brille war die ganze Zeit abgesetzt – nichts gewertet. Brille aufsetzen und erneut testen.");
        int bt = r.Controllers.Sum(c => c.BtDropouts) + r.DriverDisconnects;
        int fr = r.Controllers.Sum(c => c.Freezes);
        int tr = r.Controllers.Sum(c => c.TrackLosses) + r.DriverLost;
        int jp = r.Controllers.Sum(c => c.Jumps) + r.DriverJumps;
        if (bt > 0) return (Level.Bad, $"Bluetooth-Probleme: {bt} Verbindungsabbrüche{(fr > 0 ? $", zusätzlich {fr}× Daten-Stau" : "")}.");
        if (fr > 0) return (Level.Warn, $"Bluetooth verbunden, aber {fr}× kamen trotz Tracking kurz keine neuen Daten (Funk-Stau).");
        if (tr > 0 || jp > 0) return (Level.Warn, $"Bluetooth stabil, aber Kamera-Tracking verloren: {tr}× verloren, {jp} Sprünge.");
        if (r.Controllers.All(c => !c.EverConnected)) return (Level.Warn, "Kein Controller war eingeschaltet – nichts gemessen.");
        return (Level.Ok, "Beide Verbindungen stabil – keine Aussetzer gemessen.");
    }

    UIElement ResultCard()
    {
        var r = _result; var sp = new StackPanel();
        if (r.Controllers.Count == 0)
        {
            sp.Children.Add(Ui.Status(Level.Warn, "Kein Controller gefunden. Controller mit der PS-Taste einschalten und warten, bis sie in SteamVR erscheinen."));
            return Ui.Card("Ergebnis", sp);
        }
        foreach (var c in r.Controllers.Where(c => !c.EverConnected))
            sp.Children.Add(Ui.Status(Level.Warn, $"{c.Name}: war während des ganzen Tests aus oder nicht verbunden – mit der PS-Taste einschalten und erneut testen."));
        var tiles = new WrapPanel();
        foreach (var c in r.Controllers.Where(c => c.EverConnected))
        {
            tiles.Children.Add(Ui.Metric($"{c.Name} · Bluetooth", $"{Ui.N(c.ConnectedPct, 1)} %", $"{c.BtDropouts} Abbrüche · längster {c.LongestBtMs:F0} ms · {c.Freezes}× eingefroren",
                c.BtDropouts + c.Freezes == 0 ? Level.Ok : Level.Bad));
            tiles.Children.Add(Ui.Metric($"{c.Name} · Tracking", $"{Ui.N(c.TrackedPct, 1)} %", $"{c.TrackLosses} Verluste · längster {c.LongestTrackMs:F0} ms · {c.Jumps} Sprünge",
                c.TrackLosses + c.Jumps == 0 ? Level.Ok : c.TrackedPct >= 98 ? Level.Warn : Level.Bad));
        }
        sp.Children.Add(tiles);
        var v = Verdict(r);
        sp.Children.Add(Ui.Status(v.level, v.text));
        if (r.DriverLost + r.DriverDisconnects + r.DriverJumps + r.HmdLost > 0)
            sp.Children.Add(Ui.Status(Level.Info, $"Treiber meldet: {r.DriverLost}× Controller-Tracking verloren, {r.DriverDisconnects}× Bluetooth getrennt, {r.DriverJumps} Sprünge, Brille {r.HmdLost}× Tracking verloren."));
        if (r.SyncRestarts > 0 || r.SyncStable > 0)
            sp.Children.Add(Ui.Status(r.JumpsAfterSync > 0 ? Level.Warn : Level.Info,
                $"LED-Sync (Toolkit): {r.SyncRestarts}× neu eingeregelt, {r.SyncStable}× stabil" +
                (r.JumpsTotal > 0 ? $" · {r.JumpsAfterSync} von {r.JumpsTotal} Sprüngen kamen bis 5 s nach einer Neuregelung." : ".")));
        foreach (var c in r.Controllers.Where(c => c.EverConnected && !float.IsNaN(c.Battery) && c.Battery < 0.2f && !c.Charging))
            sp.Children.Add(Ui.Status(Level.Warn, $"{c.Name}: Akku nur {c.Battery * 100:F0} % – schwacher Akku kann die Funkverbindung verschlechtern."));

        sp.Children.Add(new TextBlock { Text = "Was hilft", Style = Ui.S("H2"), Margin = new Thickness(0, 14, 0, 8) });
        bool btBad = r.Controllers.Any(c => c.BtDropouts + c.Freezes > 0) || r.DriverDisconnects > 0;
        bool trBad = r.Controllers.Any(c => c.TrackLosses + c.Jumps > 0) || r.DriverLost + r.DriverJumps > 0;
        if (btBad)
            foreach (var h in new[]
            {
                "Bluetooth-Adapter mit freier Sicht zum Spielplatz: per USB-Verlängerung nach vorne holen, nicht hinten am PC-Gehäuse (Metall schirmt ab).",
                "Nicht an einen USB-3-Port direkt neben anderen USB-3-Geräten – USB 3 stört das 2,4-GHz-Band.",
                "WLAN auf 5 GHz statt 2,4 GHz stellen; andere Bluetooth-Geräte (Kopfhörer, Gamepads) beim VR-Spielen trennen.",
                "Ein Adapter mit Bluetooth 5.x und externer Antenne (oder die WLAN/BT-Karte mit Antennen) ist deutlich stabiler als Mini-Sticks.",
            }) sp.Children.Add(Ui.Status(Level.Info, h));
        if (trBad)
            foreach (var h in new[]
            {
                "Controller im Blickfeld der Brille halten – bei Rennspielen sehen die Kameras die Hände am Lenkrad oft nicht; das ist dort normal und unkritisch.",
                "Gleichmäßiges, nicht zu dunkles Licht; keine direkte Sonne, keine Spiegel oder Glasflächen und keine Lichterketten im Blickfeld.",
                "Die 4 Kameras vorne an der Brille sauber halten (Mikrofasertuch).",
            }) sp.Children.Add(Ui.Status(Level.Info, h));
        if (r.JumpsAfterSync > 0)
            sp.Children.Add(Ui.Status(Level.Info, "Sprünge direkt nach einer LED-Sync-Neuregelung gehen auf das experimentelle PSVR2 Toolkit zurück – dagegen hilft nur ein Toolkit-Update (oder ein eigener Build)."));
        if (!btBad && !trBad) sp.Children.Add(Ui.Status(Level.Ok, "Nichts zu tun. Hakt es trotzdem im Spiel, lag es eher an verpassten Frames – dafür die Seite „Messung & Optimal“."));
        return Ui.Card("Ergebnis", sp, $"{r.Seconds:F0} s getestet · {r.Controllers.Count} Controller" + (r.PausedSeconds >= 1 ? $" · davon {r.PausedSeconds:F0} s Brille abgesetzt (nicht gewertet)" : ""));
    }
}
