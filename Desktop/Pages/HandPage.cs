using System.Windows.Controls;
using System.Windows;
using System.IO;
using FramePacer.App.Controls;
using FramePacer.Core;

namespace FramePacer.App.Pages;

/// <summary>Hand- und Fingertracking: Fingermodus wählen, Dienst starten und beenden.</summary>
public sealed class HandPage : PageBase
{
    public override string Title => "Hand & Finger";
    public override string Subtitle => "Hand- und Fingertracking über die Kameras der Brille";
    public override string Icon => "\uE805";

    protected override void Build()
    {
        var dir = HandTracking.Dir;
        var problem = HandTracking.Problem(dir, HandTracking.VrPathsFile);
        var ready = HandTracking.IsInstalled(dir);
        var sp = new StackPanel();
        sp.Children.Add(Ui.Status(Level.Warn, "Experimentell: das Handtracking ist noch in Arbeit."));
        if (problem is { } p)
        {
            var box = new ContentControl { Content = Ui.Status(Level.Warn, _failed ?? p.Text) };
            sp.Children.Add(box);
            if (p.Repairable && _failed == null) _ = Fix(box);
        }
        if (ready)
        {
            var finger = HandTracking.Finger(dir) ?? "voll";   // ohne gültigen Eintrag nutzt das Handtracking Normal
            sp.Children.Add(Ui.Row("Finger", Ui.Segments("handfinger", new[] { ("Normal", (object)"voll"), ("Safe", "sicher") }, finger, t => Do(() => HandTracking.SetFinger(dir, (string)t))),
                "Normal: alle Finger einzeln. Safe: nur Daumen, Zeigefinger und die übrigen drei zusammen, dafür zuverlässiger. Wirkt auch im laufenden Betrieb."));
            var state = new ContentControl { Content = Ui.Status(Level.Info, "Zustand wird geprüft …") };
            sp.Children.Add(state);
            _ = ShowState(dir, state);
        }
        sp.Children.Add(Ui.Status(Level.Info, "Geht noch nicht mit der Hand: Stick, A, B und Menü. Zum Laufen, Drehen und für Menüs brauchst du einen Controller."));
        if (ToolkitGuard.Official) sp.Children.Add(Ui.Status(Level.Info, "Original-Treiber aktiv: Das Handtracking sieht nur mit den zwei Kameras von SteamVR statt mit allen vier."));
        else if (!File.Exists(Path.Combine(dir, "kamera4_T.json"))) sp.Children.Add(Ui.Status(Level.Info, "Keine Kamera-Einmessung vorhanden: Das Handtracking nutzt nur die zwei Kameras von SteamVR."));
        var btns = new List<UIElement>();
        if (ready)
        {
            btns.Add(Ui.Btn("Starten", (s, _) => Do(() => HandTracking.Start(dir), (Button)s), true, "SteamVR muss laufen"));
            btns.Add(Ui.Btn("Beenden", (s, _) => Do(() => HandTracking.Stop(dir), (Button)s)));
        }
        sp.Children.Add(Ui.Buttons(btns.ToArray()));
        sp.Children.Add(Ui.Status(Level.Info, "Erkennungsnetz: nachtrainiert, CC BY-NC-SA 4.0 (nicht kommerziell, u. a. mit HOT3D-Daten). Einzelheiten in HandTracking\\LIZENZ-MODELLE.md."));
        var hint = Ui.Status(Level.Info, "Die Fingersensoren der Controller stellst du auf der Seite „Controller & Vibration“ ein.");
        hint.Margin = new Thickness(0, 12, 0, 0);
        sp.Children.Add(hint);
        Add(Ui.Card("Hand- und Fingertracking", sp));
    }

    string _failed;   // Reparatur gescheitert: nicht in Schleife erneut versuchen

    async Task Fix(ContentControl box)
    {
        void Show(string step) => Dispatcher.Invoke(() => box.Content = Ui.Status(Level.Info, "Wird repariert: " + step));
        Show(HandTracking.Step ?? "Start ...");
        _failed = await HandTracking.RepairIfNeeded(Show);
        Refresh();
    }

    void Do(Func<Task> action, Button b = null) => _ = Ui.Guard(async () =>
    {
        try { await action(); }
        finally { Refresh(); }   // auch nach Fehlern den echten Stand zeigen
    }, b);

    static async Task ShowState(string dir, ContentControl target)
    {
        try
        {
            var on = await HandTracking.Running(dir);
            target.Content = Ui.Status(on ? Level.Ok : Level.Info, on ? "Handtracking läuft." : "Handtracking läuft nicht.");
        }
        catch (Exception ex) { target.Content = Ui.Status(Level.Bad, "Zustand unbekannt: " + ex.Message); }
    }
}
