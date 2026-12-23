using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using FramePacer.App.Controls;
using FramePacer.Core;

namespace FramePacer.App.Pages;

/// <summary>Mixed Reality in VR-Spielen: Kamerabild der Brille an frei gewaehlten Stellen ins Spielbild (OpenXR-Layer aus mr-demo).</summary>
public sealed class MixedRealityPage : PageBase
{
    public override string Title => "Mixed Reality";
    public override string Subtitle => "Echtes Kamerabild an gewählten Stellen ins Spiel einblenden – nur in Spielen, die du freigibst";
    public override string Icon => "";   // Kamera (Segoe Icons), wie die Symbole der anderen Reiter

    void Do(Action a) => _ = Ui.Guard(async () => { await Task.Run(a); Refresh(); });

    // ---- Eigene Form: Zustand bleibt beim Neuaufbau der Seite erhalten, damit ein laufender Mausdrag im Editor nicht abbricht
    readonly ShapeEditor _editor = new();
    readonly System.Windows.Threading.DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(400) };
    readonly TextBlock _saveMsg = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), MaxWidth = 440 };
    List<CustomRegion> _regions = new();
    CustomRegion _cur;
    int _curId;

    public MixedRealityPage()
    {
        _save.Tick += (_, _) => { _save.Stop(); SaveCurrent(); };
        _editor.Changed += () => Edit(r => r.Points = _editor.Points.ToList(), false);
        _editor.StrokeDone += pts =>
        {
            if (_cur == null) return;
            if (!MixedReality.FromStroke(pts, out var n)) { Msg("Der Umriss war zu klein (unter 3 % des Blickfelds), zu kurz oder ungültig – bitte größer nachfahren.", Level.Warn); return; }
            Edit(r => { r.X = n.X; r.Y = n.Y; r.Width = n.Width; r.Height = n.Height; r.Points = n.Points; });
            Refresh();   // Regler und Editor neu aufbauen (speichert vorher die wartende Änderung)
        };
    }

    protected override void Build()
    {
        Add(StateCard());
        Add(AppsCard());
        Add(CustomCard());
        Add(SettingsCard());
    }

    UIElement StateCard()
    {
        var sp = new StackPanel();
        sp.Children.Add(Ui.Status(Level.Warn, "Experimentell: graues Kamerabild, angenommene Entfernung, keine Verdeckung – das ist ein Versuch, kein fertiges Feature."));
        sp.Children.Add(Ui.Status(MixedReality.Installed ? Level.Ok : Level.Warn, MixedReality.Installed ? $"Layer-Dateien vorhanden: {MixedReality.Bin}" : "Layer noch nicht installiert."));
        sp.Children.Add(Ui.Status(MixedReality.Registered ? Level.Ok : Level.Info, MixedReality.Registered ? "OpenXR-Layer registriert (nur für deinen Benutzer)." : "OpenXR-Layer nicht registriert – in keinem Spiel aktiv."));
        if (MixedReality.FourCamerasInUse()) sp.Children.Add(Ui.Status(Level.Warn, "Das Handtracking nutzt gerade die vier Kameras: Mixed Reality bekommt so lange kein Bild. Handtracking beenden, dann kommt es nach etwa 2 Sekunden zurück."));
        if (MixedReality.Installed && !MixedReality.HasCalibration) sp.Children.Add(Ui.Status(Level.Info, "Scharfes Bild noch nicht eingerichtet: SteamVR mit eingeschalteter Brille starten und die App offen lassen. Bis dahin zeigt Mixed Reality das gröbere Bild von SteamVR."));
        var s = MixedReality.ReadStatus();
        if (s == null) sp.Children.Add(Ui.Status(Level.Info, "Kein Spiel mit dem Layer läuft gerade."));
        else sp.Children.Add(Ui.Status(s.State == "active" ? Level.Ok : s.State == "disabled" ? Level.Bad : Level.Info,
            $"{s.App}: {s.State}" + (s.State == "active" ? $" – {Ui.N(s.Fps)} Bilder/s, Layer {Ui.N(s.LayerMs, 2)} ms, {s.Regions} Aussparung(en)" : s.Reason.Length > 0 ? $" ({s.Reason})" : "")));
        sp.Children.Add(Ui.Status(Level.Info, "Grenzen: nur OpenXR-Spiele; Spiele mit Anti-Cheat (Easy Anti-Cheat, BattlEye) werden nie freigegeben; Kamerabild ist grau."));
        var btns = new List<UIElement>();
        if (!MixedReality.Registered || MixedReality.CanInstall)
            btns.Add(Ui.Btn(MixedReality.Registered ? "Layer aktualisieren" : "Layer installieren", (_, _) => Do(MixedReality.Install), !MixedReality.Registered,
                MixedReality.CanInstall ? "Dateien kopieren und den Layer für deinen Benutzer anmelden" : "Layer-Dateien nicht gefunden"));
        if (MixedReality.Registered || MixedReality.Installed)
            btns.Add(Ui.Btn("Entfernen", (_, _) => { if (Ui.Confirm("Mixed-Reality-Layer abmelden und seine Dateien löschen?\nDie Einstellungen bleiben erhalten.")) Do(MixedReality.Uninstall); }));
        btns.Add(Ui.Btn("Aktualisieren", (_, _) => Refresh()));
        sp.Children.Add(Ui.Buttons(btns.ToArray()));
        return Ui.Card("Zustand", sp);
    }

    UIElement AppsCard()
    {
        var sp = new StackPanel();
        sp.Children.Add(Ui.Row("Mixed Reality", Ui.Switch(MixedReality.Active ? "an" : "aus", MixedReality.Active, v => Do(() => MixedReality.Active = v)),
            "Hauptschalter, wirkt nach etwa einer Sekunde auch in laufenden Spielen."));
        var list = MixedReality.Allowed();
        if (list.Count == 0) sp.Children.Add(Ui.Status(Level.Info, "Noch kein Spiel freigegeben – der Layer tut in keinem Spiel etwas."));
        foreach (var exe in list)
        {
            var g = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var b = Ui.Btn("Entfernen", (_, _) => Do(() => MixedReality.Disallow(exe)));
            DockPanel.SetDock(b, Dock.Right); g.Children.Add(b);
            g.Children.Add(Ui.Status(Level.Ok, exe));
            sp.Children.Add(g);
        }
        sp.Children.Add(Ui.Buttons(
            Ui.Btn("Laufendes Spiel hinzufügen", (_, _) => Do(AllowRunning), false, "Fügt OpenXR-Spiele hinzu, die jetzt über SteamVR laufen"),
            Ui.Btn("Spiel freigeben …", (_, _) =>
            {
                var d = new OpenFileDialog { Title = "Spiel-Programm (exe) wählen", Filter = "Programme (*.exe)|*.exe" };
                if (d.ShowDialog() == true) Do(() => MixedReality.Allow(d.FileName));
            })));
        sp.Children.Add(Ui.Row("Automatik", Ui.Switch("erkannte Spiele automatisch freigeben", AppSettings.Current.MrAutoAllow, v => { AppSettings.Current.MrAutoAllow = v; AppSettings.Current.Save(); }),
            "Standard aus. Nimmt laufende OpenXR-Spiele selbst in die Liste auf; Spiele mit Anti-Cheat nie. Der Layer muss registriert sein."));
        return Ui.Card("Spiele", sp, "Der Layer zeichnet nur in Programmen dieser Liste.");
    }

    static void AllowRunning()
    {
        var games = MixedReality.RunningXrGames();
        if (games.Count == 0) throw new InvalidOperationException("Kein laufendes OpenXR-Spiel erkannt. Spiel in VR starten und erneut versuchen, oder „Spiel freigeben …“ nutzen.");
        var errors = new List<string>();
        foreach (var (name, path) in games)
        {
            try { MixedReality.Allow(path); }
            catch (Exception ex) { errors.Add($"{name}: {ex.Message}"); }
        }
        if (errors.Count > 0) throw new InvalidOperationException(string.Join("\n", errors));
    }

    // ---------------------------------------------------------------- Eigene Form
    void Msg(string text, Level l) { _saveMsg.Text = text; _saveMsg.Foreground = Ui.LevelBrush(l); }

    /// <summary>Aenderung am Bearbeiteten: Editor nachziehen und nach kurzer Pause speichern (der Layer laedt die Datei nach etwa 1 s).</summary>
    void Edit(Action<CustomRegion> change, bool redraw = true)
    {
        if (_cur == null) return;
        change(_cur);
        if (redraw) _editor.SetBox(_cur.X, _cur.Y, _cur.Width, _cur.Height);
        Msg("Änderung wird gleich gespeichert …", Level.Info);
        _save.Stop(); _save.Start();
    }

    /// <summary>Wartende Aenderung uebernehmen (Timer anhalten); null, wenn nichts wartet.</summary>
    CustomRegion TakePending()
    {
        if (!_save.IsEnabled || _cur == null) return null;
        _save.Stop();
        return _cur.Clone();
    }

    async void SaveCurrent()
    {
        var copy = _cur?.Clone();
        if (copy == null) return;
        try
        {
            await Task.Run(() => MixedReality.SaveCustom(copy));
            Msg($"Gespeichert um {DateTime.Now:HH:mm:ss}. Der Layer übernimmt es nach etwa einer Sekunde.", Level.Ok);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Eigene Form nicht gespeichert: " + ex.Message);
            Msg("Nicht gespeichert: " + ex.Message, Level.Bad);
        }
    }

    /// <summary>Wartende Aenderung speichern, dann die Aktion (Neu, Wechsel): nichts geht verloren.</summary>
    void DoFlushed(Action a)
    {
        var p = TakePending();
        Do(() => { if (p != null) MixedReality.SaveCustom(p); a(); });
    }

    static FrameworkElement Field(string label, UIElement c)
    {
        var d = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var l = new TextBlock { Text = label, Style = Ui.S("Label"), Width = 96, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(l, Dock.Left);
        d.Children.Add(l); d.Children.Add(c);
        return d;
    }

    UIElement CustomCard()
    {
        bool keep = false;   // Speichern der wartenden Aenderung ist fehlgeschlagen: im Speicher behalten statt aus der Datei zu laden
        var pending = TakePending();
        if (pending != null)
        {
            try { MixedReality.SaveCustom(pending); }
            catch (Exception ex) { keep = true; AppLog.Warn("Eigene Form nicht gespeichert: " + ex.Message); }
        }
        if (keep) { Msg("Noch nicht gespeichert – neuer Versuch folgt …", Level.Warn); _save.Start(); }
        if (!keep)
        {
            _regions = MixedReality.CustomRegions();
            _cur = _regions.FirstOrDefault(r => r.Id == _curId) ?? _regions.FirstOrDefault();
            _curId = _cur?.Id ?? 0;
        }

        var sp = new StackPanel();
        sp.Children.Add(Ui.Status(Level.Info, "Eigene Aussparung mit frei gezeichneter Form (3 bis 16 Eckpunkte). Gilt nur, wenn der Layer in einem freigegebenen Spiel läuft. Aussparungen aus der Brille oder der MR-Demo bleiben unangetastet."));
        var btns = new List<UIElement>();
        for (int i = 0; i < _regions.Count; i++)
        {
            int id = _regions[i].Id;
            btns.Add(Ui.Btn($"Form {i + 1}", (_, _) => { if (id != _curId) DoFlushed(() => _curId = id); }, id == _curId, $"Eigene Form bearbeiten (Abschnitt region{id})"));
        }
        btns.Add(Ui.Btn("Neue eigene Form", (_, _) => DoFlushed(() => _curId = MixedReality.SaveCustom(new CustomRegion())), _regions.Count == 0, "Legt eine neue Form an (Sechseck in der Mitte)"));
        if (_cur != null)
        {
            var del = _cur;
            btns.Add(Ui.Btn("Löschen", (_, _) =>
            {
                if (!Ui.Confirm($"Eigene Form (Abschnitt region{del.Id}) löschen?\nAndere Aussparungen bleiben unverändert.")) return;
                _save.Stop();
                Do(() => { MixedReality.RemoveRegion(del.Id); _curId = 0; });
            }, false, "Löscht nur diese eigene Form aus der Einstellungsdatei"));
        }
        sp.Children.Add(Ui.Buttons(btns.ToArray()));
        if (_cur == null)
        {
            sp.Children.Add(Ui.Status(Level.Info, "Noch keine eigene Form angelegt."));
            return Ui.Card("Eigene Form", sp);
        }

        if (!_editor.Dragging) _editor.SetPoints(_cur.Points);
        _editor.SetBox(_cur.X, _cur.Y, _cur.Width, _cur.Height);
        if (_editor.Parent is Panel old) old.Children.Remove(_editor);   // gleicher Editor im neuen Aufbau: Maus-Erfassung bleibt
        _editor.Margin = new Thickness(0, 0, 24, 0);

        Func<double, string> pct = v => Ui.N(v * 100, 0) + " %";
        var ctl = new StackPanel { Width = 450 };
        ctl.Children.Add(Field("Mitte X", Ui.Tune(0, 1, _cur.X, 0.01, pct, v => Edit(r => r.X = v), null, false)));
        ctl.Children.Add(Field("Mitte Y", Ui.Tune(0, 1, _cur.Y, 0.01, pct, v => Edit(r => r.Y = v), null, false)));
        ctl.Children.Add(Field("Breite", Ui.Tune(0.01, 1, _cur.Width, 0.01, pct, v => Edit(r => r.Width = v), null, false)));
        ctl.Children.Add(Field("Höhe", Ui.Tune(0.01, 1, _cur.Height, 0.01, pct, v => Edit(r => r.Height = v), null, false)));
        ctl.Children.Add(Field("Weiche Kante", Ui.Tune(0, 0.5, _cur.Feather, 0.005, v => Ui.N(v * 100, 1) + " %", v => Edit(r => r.Feather = v), null, false)));
        ctl.Children.Add(Field("Bereich", Ui.Segments("mrcustominv", new[] { ("Innen echt", (object)false), ("Außen echt", true) }, _cur.Invert, t => Edit(r => r.Invert = (bool)t))));
        ctl.Children.Add(Field("Aktiv", Ui.Switch("Form eingeschaltet", _cur.Enabled, v => Edit(r => r.Enabled = v))));
        ctl.Children.Add(new TextBlock { Text = "Innen echt: im Bereich siehst du die Umgebung, sonst das Spiel. Außen echt: umgekehrt.", Style = Ui.S("MutedText"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        ctl.Children.Add(Field("Position", Ui.Segments("mrcustomworld", new[] { ("Am Kopf", (object)false), ("Im Raum fixiert", true) }, _cur.World, t => Edit(r => { r.World = (bool)t; if (r.World) r.AnchorReq++; }))));
        ctl.Children.Add(Field("Abstand", Ui.Tune(0.2, 20, _cur.AnchorDist, 0.1, v => Ui.N(v, 1) + " m", v => Edit(r => { r.AnchorDist = v; if (r.World) r.AnchorReq++; }), null, false)));
        ctl.Children.Add(Field("Fixieren", Ui.Buttons(Ui.Btn("Hier neu fixieren (5 s)", (_, _) => Edit(r => { r.World = true; r.AnchorReq++; }), false, "Die Form hängt 5 Sekunden am Kopf: Blick auf die gewünschte Stelle richten, dort bleibt sie stehen"))));
        ctl.Children.Add(new TextBlock { Text = "Im Raum fixiert: die Form bleibt an einer Stelle im Spiel stehen (z. B. Armaturenbrett). Nach dem Einschalten oder „Hier neu fixieren“ hängt sie 5 Sekunden am Kopf – in dieser Zeit den Blick auf die Stelle richten. Mitte X/Y bestimmen dabei die Richtung, Abstand die Tiefe; Breite/Höhe gelten in diesem Abstand. Der Punkt wird gemerkt (Datei mr_anchor.ini) und gilt nach Neustart, solange die Raumvermessung gleich bleibt.", Style = Ui.S("MutedText"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        _saveMsg.Style = Ui.S("MutedText");
        if (_saveMsg.Parent is Panel op) op.Children.Remove(_saveMsg);
        ctl.Children.Add(_saveMsg);

        var wrap = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        wrap.Children.Add(_editor);
        wrap.Children.Add(ctl);
        sp.Children.Add(wrap);
        return Ui.Card("Eigene Form", sp);
    }

    UIElement SettingsCard()
    {
        var sp = new StackPanel();
        sp.Children.Add(Ui.Status(Level.Info, "Aussparungen (Fenster, Ellipse, Quader, Kugel) und Bildverbesserung stellst du in der Brille mit der MR-Demo ein (Dreieck = Menü) oder direkt in der Einstellungsdatei. Änderungen gelten nach etwa einer Sekunde."));
        sp.Children.Add(Ui.Buttons(
            Ui.Btn("Einstellungsdatei öffnen", (_, _) => Open(MixedReality.Ini)),
            Ui.Btn("Ordner öffnen", (_, _) => Open(MixedReality.Dir))));
        return Ui.Card("Aussparungen und Bild", sp);
    }

    static void Open(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) { MessageBox.Show("Noch nicht vorhanden – erst „Layer installieren“.", "PSVR2 Master Toolkit"); return; }
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }
}
