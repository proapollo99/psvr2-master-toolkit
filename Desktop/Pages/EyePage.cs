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
        hc.Children.Add(Ui.Status(Level.Info, "Braucht den Eigenbau-Treiber. Änderungen wirken sofort, ein SteamVR-Neustart ist nicht nötig. Sind beide Controller aus, siehst du im SteamVR-Menü den Punkt von SteamVR und in Spielen und Apps den Punkt dieser App; dafür muss sie laufen. In Spielen ist beides pausiert, bis du es im Reiter „Spiele“ beim jeweiligen Spiel einschaltest; nur viermal blinzeln öffnet dort weiter das SteamVR-Menü. Mit eingeschalteten Controllern ruht alles. Die Master Tools müssen dafür laufen (auch im Infobereich). Dann vertritt außerdem ein virtueller Controller am Kopf deine rechte Hand, damit Bestätigen und Kontextmenü auch in Apps ankommen; schaltest du einen echten Controller an, ist er weg."));
        bool dwOn = Bo("toolsDwellClick", false);
        hc.Children.Add(Ui.Row("Verweil-Klick", Ui.Switch(dwOn ? "an" : "aus", dwOn, v => SetBool("toolsDwellClick", v, false, "verweil-klick")),
            "Nur wenn beide Controller aus sind: Den Punkt in der Mitte auf einen Knopf richten und ruhig halten, dann wird bestätigt (in Spielen löst das den Trigger aus). Für den nächsten Klick kurz wegschauen. Standard: aus."));
        hc.Children.Add(Ui.Row("Verweildauer", Ui.Tune(2, 10, I("toolsDwellSeconds", 5), 1, v => $"{v:F0} s", v => Set("toolsDwellSeconds", (int)v, 5, "verweildauer"), 5)));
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
        Add(Ui.Card("Blick & Lidschlag", hc));

        Add(Ui.Buttons(Ui.Btn("Alles auf Standard zurücksetzen", async (b, _) => await Ui.Guard(async () =>
        {
            if (!Ui.Confirm("Alle Werte dieser Seite auf Standard zurücksetzen?")) return;
            await Task.Run(() => VrConfig.Update("blick-lidschlag-standard", c =>
            {
                var x = VrConfig.Section(c, Sec, true);
                foreach (var k in new[] { "toolsDwellClick", "toolsDwellSeconds", "toolsBlinkOn", "toolsBlink2", "toolsBlink3", "toolsBlink4", "toolsBlinkGapMs" })
                    x.Remove(k);
            }));
            AppLog.Ok("Blick & Lidschlag auf Standard zurückgesetzt.");
            Refresh();
        }, b as Button))));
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
