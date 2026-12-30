using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using FramePacer.App.Controls;
using FramePacer.Core;

namespace FramePacer.App.Pages;

/// <summary>Bedienen ohne Controller: Verweil-Klick und Lidschlag-Befehle (wirken im Eigenbau-Toolkit-Treiber).</summary>
public sealed class EyePage : PageBase
{
    public override string Title => "Blick & Lidschlag";
    public override string Subtitle => "Bedienen ohne Controller – beides ist anfangs aus";
    public override string Icon => "\uE7B3";

    protected override void Build()
    {
        System.Text.Json.Nodes.JsonObject s = null;
        try { s = VrConfig.Section(VrConfig.Read(), Sec); } catch { }
        int I(string k, int d) => (int)Math.Round(VrConfig.Num(s, k) ?? d);
        bool Bo(string k, bool d) => VrConfig.Bool(s, k) ?? d;

        // ---- Ohne Controller: Klick am Kopf-Zeiger und Lidschlag
        var hc = new StackPanel();
        if (ToolkitGuard.Official) Add(Ui.Status(Level.Info, "Original-Toolkit aktiv: Blick- und Lidschlag-Befehle gibt es nur mit dem gemoddeten Treiber. Umschalten auf der Seite „System“."));
        hc.Children.Add(Ui.Status(Level.Info, "Braucht den gemoddeten Treiber. Änderungen wirken sofort, ein SteamVR-Neustart ist nur für den Laserstrahl nötig. Sind beide Controller aus, siehst du im SteamVR-Menü, in Spielen und in Apps den Punkt dieser App, wenn „Blickpunkt anzeigen“ an ist; dafür muss sie laufen. In Spielen ist beides pausiert, bis du es im Reiter „Spiele“ beim jeweiligen Spiel einschaltest; nur viermal blinzeln öffnet dort weiter das SteamVR-Menü. Mit eingeschalteten Controllern ruht alles. Die Master Tools müssen dafür laufen (auch im Infobereich). Dann vertritt außerdem ein virtueller Controller am Kopf deine rechte Hand, damit Bestätigen und Kontextmenü auch in Apps ankommen; schaltest du einen echten Controller an, ist er weg."));
        bool dwOn = Bo("toolsDwellClick", false);
        hc.Children.Add(Ui.Row("Verweil-Klick", Ui.Switch(dwOn ? "an" : "aus", dwOn, v => SetBool("toolsDwellClick", v, false, "verweil-klick")),
            "Nur wenn beide Controller aus sind: Den Punkt in der Mitte auf einen Knopf richten und ruhig halten, dann wird bestätigt (in Spielen löst das den Trigger aus). Für den nächsten Klick kurz wegschauen. Standard: aus."));
        hc.Children.Add(Ui.Row("Verweildauer", Ui.Tune(2, 10, I("toolsDwellSeconds", 5), 1, v => $"{v:F0} s", v => Set("toolsDwellSeconds", (int)v, 5, "verweildauer"), 5)));
        bool dotOn = Bo("toolsDotShow", false);
        hc.Children.Add(Ui.Row("Blickpunkt anzeigen", Ui.Switch(dotOn ? "an" : "aus", dotOn, v => SetBool("toolsDotShow", v, false, "blickpunkt")),
            "Der weiße Punkt in der Blickmitte samt Ladekreis, sichtbar ohne Controller und nur mit Verweil-Klick oder Lidschlag-Befehlen. Ohne ihn arbeiten beide weiter, nur zielst du dann blind. Standard: aus."));
        bool blOn = Bo("toolsBlinkOn", false);
        hc.Children.Add(Ui.Row("Lidschlag-Befehle", Ui.Switch(blOn ? "an" : "aus", blOn, v => SetBool("toolsBlinkOn", v, false, "lidschlag")),
            "Beide Augen zügig nacheinander schließen, ohne Controller und ohne Hände. Zwinkern mit einem Auge zählt nicht. Die Augen dazwischen ganz öffnen: Geschlossene Augen zählen als ein Lidschlag, egal wie lange. Standard: aus."));
        foreach (var (n, std, hint) in new[]
        {
            (2, 1, "Vorbelegt: Bestätigen. Löst den Trigger aus, im SteamVR-Menü und auf dem Windows-Bildschirm darin die linke Maustaste. Am schnellsten, kann aber auch beim normalen Blinzeln einmal auslösen."),
            (3, 4, "Vorbelegt: Kontextmenü. Im SteamVR-Menü und auf dem Windows-Bildschirm darin die rechte Maustaste, in Apps die Grifftaste (zusammen mit der Kreuz-Taste)."),
            (4, 2, "Vorbelegt: SteamVR-Menü öffnen und schließen. So kommst du ohne Controller ins Menü und wieder zurück."),
        })
            hc.Children.Add(Ui.Row($"{n}× blinzeln", Choice(I($"toolsBlink{n}", std), v => Set($"toolsBlink{n}", v, std, $"blinzeln-{n}x")), hint));
        hc.Children.Add(Ui.Status(Level.Info, "Die Tasten (Enter, Esc, Pfeile …) gehen an das Fenster im Vordergrund am PC, zum Beispiel für Programme und Spiele mit Tastatursteuerung."));
        hc.Children.Add(Ui.Row("Pause zwischen Lidschlägen", Ui.Tune(250, 800, I("toolsBlinkGapMs", 300), 50, v => $"{v:F0} ms", v => Set("toolsBlinkGapMs", (int)v, 300, "blinzel-pause"), 300),
            "So weit dürfen zwei Lidschläge einer Folge höchstens auseinander liegen. Größer = leichter, aber mehr Fehlauslösungen."));
        hc.Children.Add(Calibration(I("toolsBlinkGapMs", BlinkCalibration.DefaultGapMs)));
        foreach (UIElement child in hc.Children) OwnOnly(child);
        bool noBeam = false;
        try { noBeam = VrConfig.LaserHidden(VrConfig.Read()); } catch { }
        hc.Children.Add(Ui.Row("Laserstrahl ausblenden", Ui.Switch(noBeam ? "an" : "aus", noBeam, v => _ = Ui.Guard(async () =>
        {
            await Task.Run(() => VrConfig.Update($"laserstrahl-{(v ? "aus" : "an")}", c => VrConfig.HideLaser(c, v)));
            AppLog.Ok($"Laserstrahl {(v ? "ausgeblendet" : "wieder eingeblendet")} – wirkt nach einem SteamVR-Neustart.");
            Refresh();
        })),
            "Gegen die zwei kleinen Striche neben dem Punkt. Gilt für alle Controller, auch für echte. Wirkt erst nach einem SteamVR-Neustart. Standard: aus."));
        Add(Ui.Card("Blick & Lidschlag", hc));

        Add(Ui.Buttons(Ui.Btn("Alles auf Standard zurücksetzen", async (b, _) => await Ui.Guard(async () =>
        {
            if (!Ui.Confirm("Alle Werte dieser Seite auf Standard zurücksetzen?")) return;
            await Task.Run(() => VrConfig.Update("blick-lidschlag-standard", c =>
            {
                var x = VrConfig.Section(c, Sec, true);
                foreach (var k in new[] { "toolsDwellClick", "toolsDwellSeconds", "toolsDotShow", "toolsBlinkOn", "toolsBlink2", "toolsBlink3", "toolsBlink4", "toolsBlinkGapMs" })
                    x.Remove(k);
                if (VrConfig.LaserHidden(c)) VrConfig.HideLaser(c, false);
            }));
            AppLog.Ok("Blick & Lidschlag auf Standard zurückgesetzt.");
            Refresh();
        }, b as Button))));
    }

    // ------------------------------------------------------------------ Blinzeln einmessen
    CancellationTokenSource _measure;
    BlinkCalibration.Result _result;
    readonly TextBlock _info = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };

    UIElement Calibration(int current)
    {
        var box = new StackPanel();
        (_info.Parent as Panel)?.Children.Remove(_info);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        if (_measure != null)
            buttons.Children.Add(Ui.Btn("Abbrechen", (_, _) => _measure?.Cancel()));
        else if (_result?.Ok == true)
        {
            buttons.Children.Add(Ui.Btn($"{_result.GapMs} ms übernehmen", (_, _) => { var gap = _result.GapMs; _result = null; Set("toolsBlinkGapMs", gap, BlinkCalibration.DefaultGapMs, "blinzel-pause"); }, true));
            buttons.Children.Add(Ui.Btn("Verwerfen", (_, _) => { _result = null; Refresh(); }));
        }
        else
        {
            buttons.Children.Add(Ui.Btn("Einmessen starten", (_, _) => _ = Ui.Guard(Measure)));
            if (current != BlinkCalibration.DefaultGapMs)
                buttons.Children.Add(Ui.Btn("Zurück auf Standard", (_, _) => { _result = null; Set("toolsBlinkGapMs", BlinkCalibration.DefaultGapMs, BlinkCalibration.DefaultGapMs, "blinzel-pause"); }));
        }
        box.Children.Add(Ui.Row("Blinzeln einmessen", buttons,
            $"Misst mit Ansagen etwa zweieinhalb Minuten lang und schlägt die Pause passend zu dir vor (jetzt: {current} ms). Brille aufsetzen, SteamVR an. Währenddessen lösen Blinzeln und Verweil-Klick nichts aus. Die Messwerte werden nicht gespeichert."));
        if (_measure != null || _result != null) box.Children.Add(_info);
        return box;
    }

    async Task Measure()
    {
        if (_measure != null) return;
        var cancel = _measure = new CancellationTokenSource();
        _result = null;
        _info.Text = "Messung wird vorbereitet …";
        Refresh();
        try
        {
            _result = await Task.Run(() => Record(cancel.Token, text => Dispatcher.BeginInvoke(() => _info.Text = text)));
            _info.Text = _result.Text;
            Speech.Say(_result.Ok ? $"Fertig. Vorschlag: {_result.GapMs} Millisekunden. Bitte in der App bestätigen." : "Fertig. " + _result.Text, true);
        }
        catch (OperationCanceledException) { Speech.Say("Messung abgebrochen.", true); }
        finally { _measure = null; cancel.Dispose(); Refresh(); }
    }

    static BlinkCalibration.Result Record(CancellationToken cancel, Action<string> show)
    {
        if (!ToolkitApi.Acquire()) return new(false, 0, ToolkitApi.LastError + " Es wurde nichts geändert.");
        // Solange es dieses Ereignis gibt, löst der Treiber nichts aus; stürzt die App ab, verschwindet es von selbst
        var pause = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\PSVR2ToolkitEinmessen");
        try
        {
            var phases = new (int Seconds, string Say)[]
            {
                (60, "Erstens. Eine Minute ganz normal schauen und blinzeln, nicht daran denken."),
                (25, "Zweitens. Immer zweimal zügig blinzeln, dann zwei Sekunden Pause."),
                (25, "Drittens. Immer dreimal blinzeln, dann Pause."),
                (25, "Viertens. Immer viermal blinzeln, dann Pause."),
            };
            var data = new List<(double, bool)>[phases.Length];
            // gleich melden statt erst nach der ersten Minute
            if (ToolkitApi.ReadGaze(2000) == null) return new(false, 0, "Keine Blickdaten. Brille aufsetzen, SteamVR starten und noch einmal messen. Es wurde nichts geändert.");
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < phases.Length; i++)
            {
                show(phases[i].Say);
                Speech.Say(phases[i].Say, true);
                Speech.Wait();
                var samples = data[i] = new();
                uint frame = 0;
                for (double end = clock.Elapsed.TotalSeconds + phases[i].Seconds; clock.Elapsed.TotalSeconds < end;)
                {
                    cancel.ThrowIfCancellationRequested();
                    var g = ToolkitApi.ReadGaze(30);
                    if (g == null || g.Frame == frame) { Thread.Sleep(2); continue; }
                    frame = g.Frame;
                    samples.Add((clock.Elapsed.TotalSeconds, g.Left.BlinkValid && g.Left.Blink && g.Right.BlinkValid && g.Right.Blink));
                }
                if (samples.Count < phases[i].Seconds * 20) return new(false, 0, "Keine Blickdaten. Brille aufsetzen, SteamVR starten und noch einmal messen. Es wurde nichts geändert.");
            }
            return BlinkCalibration.Evaluate(data[0], data[1..]);
        }
        finally
        {
            Thread.Sleep(1000); // der Treiber wertet die letzte Folge erst nach der Pause aus
            pause.Dispose();
            ToolkitApi.Release();
        }
    }

    // Aktionen je Lidschlag-Folge (Codes wie in head_click.cpp: 1..4 eigene Aktionen, ab 8 Windows-Tastencode)
    static readonly (string Text, int Code)[] BlinkActions =
    {
        ("nichts", 0), ("Bestätigen (Trigger / linke Maustaste)", 1), ("Kontextmenü (Griff / rechte Maustaste)", 4),
        ("SteamVR-Menü öffnen / schließen", 2), ("Ansicht zentrieren", 3),
        ("Taste Enter", 0x0D), ("Taste Leertaste", 0x20), ("Taste Esc", 0x1B), ("Taste Tab", 0x09),
        ("Pfeil links", 0x25), ("Pfeil hoch", 0x26), ("Pfeil rechts", 0x27), ("Pfeil runter", 0x28),
        ("Taste F9", 0x78), ("Taste F10", 0x79), ("Taste F11", 0x7A), ("Taste F12", 0x7B),
    };

    static ComboBox Choice(int current, Action<int> changed)
    {
        var box = new ComboBox { Width = 320, HorizontalAlignment = HorizontalAlignment.Left };
        // Text als eigener TextBlock: die helle Schrift des Designs waere in der hellen Aufklappliste unsichtbar
        void Item(string text, int code) => box.Items.Add(new ComboBoxItem { Content = new TextBlock { Text = text, Foreground = System.Windows.Media.Brushes.Black }, Tag = code });
        foreach (var (text, code) in BlinkActions) Item(text, code);
        if (!BlinkActions.Any(a => a.Code == current)) Item($"eigener Wert ({current})", current);
        box.SelectedItem = box.Items.Cast<ComboBoxItem>().First(i => (int)i.Tag == current);
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is ComboBoxItem i) changed((int)i.Tag); };
        return box;
    }
}
