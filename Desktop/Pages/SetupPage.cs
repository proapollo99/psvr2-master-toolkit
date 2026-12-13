using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using FramePacer.App.Controls;
using FramePacer.Core;

namespace FramePacer.App.Pages;

/// <summary>Einrichtung: Zentrieren über alle Achsen (eigene Funktion, SteamVR-Raumkalibrierung), Raumkalibrierung (Sonys PlayAreaSetup)
/// und Blick-Kalibrierung/Brillensitz (offizielles Einrichtungsprogramm des PSVR2 Toolkits).</summary>
public sealed class SetupPage : PageBase
{
    public override string Title => "Einrichtung";
    public override string Subtitle => "Zentrieren, Höhe, Raum- und Blick-Kalibrierung";
    public override string Icon => "";

    static readonly string SonyDir = Path.Combine(SteamVr.SteamPath, @"steamapps\common\PlayStation VR2 App");
    public static string PlayAreaExe => Path.Combine(SonyDir, @"PlayAreaSetup\PlayAreaSetup.exe");
    public static string UnitySetupExe
    {
        get
        {
            foreach (var p in new[]
            {
                Path.Combine(Paths.Root, @"Werkzeuge\PSVR2Toolkit.UnitySetup\PSVR2Toolkit.UnitySetup.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"Downloads\Virtual Reality\PSVR2Toolkit.UnitySetup-Windows\PSVR2Toolkit.UnitySetup.exe"),
            })
                if (File.Exists(p)) return p;
            return null;
        }
    }

    static int _bodyCm = 175;
    readonly TextBlock _live = new() { TextWrapping = TextWrapping.Wrap, FontSize = 15, Margin = new Thickness(0, 0, 0, 6) };
    readonly TextBlock _msg = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0) };
    System.Windows.Threading.DispatcherTimer _timer;

    public override void OnShown()
    {
        base.OnShown();
        _timer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick -= Tick; _timer.Tick += Tick; _timer.Start();
        Unloaded -= OnHide; Unloaded += OnHide;
    }
    void OnHide(object s, RoutedEventArgs e) => _timer?.Stop();

    async void Tick(object s, EventArgs e)
    {
        if (!IsVisible || !SteamVr.Running) { _live.Text = SteamVr.Running ? "" : "SteamVR läuft nicht – Zentrieren braucht SteamVR und die Brille."; return; }
        var (h, yaw, ok) = await Task.Run(Recenter.Status);
        _live.Text = ok ? $"Jetzt: Augenhöhe {h * 100:F0} cm über dem Boden · Blickrichtung {yaw:+0;-0}° gegenüber „vorne“" : "Brille wird gerade nicht getrackt (aufsetzen und umschauen).";
    }

    protected override void Build()
    {
        if (_live.Parent is Panel p1) p1.Children.Remove(_live);
        if (_msg.Parent is Panel p2) p2.Children.Remove(_msg);

        // ---- Zentrieren
        var c = new StackPanel();
        c.Children.Add(_live);
        c.Children.Add(Ui.Status(Level.Info, "Zentrieren setzt dich in die Mitte des virtuellen Raums und dreht „vorne“ dorthin, wohin du gerade schaust. Gilt für alle Spiele (stehend und sitzend)."));
        c.Children.Add(Ui.Status(Level.Ok, "Tastenkürzel: Strg + Alt + Z – zentriert sofort, auch mitten im Spiel (Ansage „Zentriert“)."));
        c.Children.Add(Ui.Buttons(
            Ui.Btn("In 5 Sekunden zentrieren", async (b, _) => await Ui.Guard(async () => await Countdown(5), b as Button), true, "Zeit zum Aufsetzen: dann geradeaus schauen"),
            Ui.Btn("Sofort zentrieren", async (b, _) => await Ui.Guard(async () => Report(await Task.Run(Recenter.CenterHere)), b as Button))));
        c.Children.Add(_msg);
        Add(Ui.Card("Zentrieren", c));

        // ---- Hoehe
        var h = new StackPanel();
        h.Children.Add(Ui.Row("Im Spiel bin ich …", Ui.Buttons(
            Btn("5 cm kleiner", () => Recenter.Height(-5)), Btn("1 cm kleiner", () => Recenter.Height(-1)),
            Btn("1 cm größer", () => Recenter.Height(1)), Btn("5 cm größer", () => Recenter.Height(5))),
            "Verschiebt den virtuellen Boden. Fühlt sich der Boden zu nah an, bist du im Spiel zu klein."));
        var body = Ui.Tune(120, 220, _bodyCm, 1, v => $"{v:F0} cm", v => _bodyCm = (int)v, null, false);
        h.Children.Add(Ui.Row("Körpergröße", body, "Aufrecht stehen, Brille auf, dann „Höhe aus Körpergröße“."));
        h.Children.Add(Ui.Buttons(Btn("Höhe aus Körpergröße setzen", () =>
        {
            var (hh, _, ok) = Recenter.Status();
            if (!ok) return false;
            double eye = _bodyCm / 100.0 - 0.11;   // Augenhöhe ≈ Körpergröße − 11 cm
            return Recenter.Height(Math.Round((eye - hh) * 100));
        })));
        h.Children.Add(Ui.Buttons(Ui.Btn("Boden mit Controller messen (3 Punkte – Höhe und Neigung)", async (b, _) => await Ui.Guard(async () => await MeasureFloor(), b as Button))));
        h.Children.Add(Ui.Status(Level.Info, "Boden messen: Einen Controller nacheinander an 3 Stellen (mind. 50 cm auseinander) mit dem Leuchtring flach auf den Boden halten, bis „Punkt erfasst“ kommt. Korrigiert Höhe und Schiefstand des Bodens auf allen Achsen."));
        Add(Ui.Card("Höhe & Boden", h));

        // ---- Drehen / Verschieben / Neigen
        var d = new StackPanel();
        d.Children.Add(Ui.Row("Drehen", Ui.Buttons(Btn("◀ 45°", () => Recenter.Turn(45)), Btn("◀ 15°", () => Recenter.Turn(15)), Btn("◀ 5°", () => Recenter.Turn(5)),
            Btn("5° ▶", () => Recenter.Turn(-5)), Btn("15° ▶", () => Recenter.Turn(-15)), Btn("45° ▶", () => Recenter.Turn(-45))), "◀ = du schaust im Spiel weiter nach links, ▶ = weiter nach rechts. Du bleibst dabei an deinem Platz."));
        d.Children.Add(Ui.Row("Verschieben", Ui.Buttons(Btn("10 cm vor", () => Recenter.Move(10, 0)), Btn("10 cm zurück", () => Recenter.Move(-10, 0)),
            Btn("10 cm links", () => Recenter.Move(0, -10)), Btn("10 cm rechts", () => Recenter.Move(0, 10))), "Bezogen auf deine Blickrichtung."));
        d.Children.Add(Ui.Row("Boden neigen", Ui.Buttons(Btn("vorn ↓ 0,5°", () => Recenter.Tilt(-0.5, 0)), Btn("vorn ↑ 0,5°", () => Recenter.Tilt(0.5, 0)),
            Btn("links ↓ 0,5°", () => Recenter.Tilt(0, -0.5)), Btn("rechts ↓ 0,5°", () => Recenter.Tilt(0, 0.5))), "Nur nötig, wenn der virtuelle Boden schief wirkt."));
        d.Children.Add(Ui.Buttons(Ui.Btn($"Rückgängig ({Recenter.UndoCount})", async (b, _) => await Ui.Guard(async () => { Report(await Task.Run(Recenter.UndoLast)); Refresh(); }, b as Button))));
        Add(Ui.Card("Feinausrichtung", d, "Jede Änderung wird gesichert und lässt sich Schritt für Schritt zurücknehmen."));

        // ---- Raum- und Blick-Kalibrierung (vorhandene Programme)
        var k = new StackPanel();
        k.Children.Add(new TextBlock { Text = "Raumkalibrierung (Spielbereich)", Style = Ui.S("H2"), Margin = new Thickness(0, 0, 0, 4) });
        k.Children.Add(Ui.Status(Level.Info, "Sonys offizielle Einrichtung: Boden erkennen, Spielbereich festlegen, Raum neu scannen. Läuft in der Brille. Das Toolkit verbessert sie automatisch."));
        k.Children.Add(Ui.Buttons(Launch("Raumkalibrierung starten", PlayAreaExe, null)));
        k.Children.Add(new TextBlock { Text = "Blick-Kalibrierung & Brillensitz", Style = Ui.S("H2"), Margin = new Thickness(0, 14, 0, 4) });
        k.Children.Add(Ui.Status(Level.Info, "Offizielles Einrichtungsprogramm des PSVR2 Toolkits: Eye-Tracking kalibrieren (Punkte anschauen), Positionshilfe für Brillensitz und Linsenabstand, Spielbereich-Vorschau. Läuft in der Brille; die Kalibrierung bleibt gespeichert."));
        var us = UnitySetupExe;
        if (us == null) k.Children.Add(Ui.Status(Level.Warn, "PSVR2Toolkit.UnitySetup nicht gefunden – liegt normalerweise im Ordner „Werkzeuge“ (wird vom Installer mitinstalliert)."));
        else k.Children.Add(Ui.Buttons(Launch("Blick-Kalibrierung starten", us, "Danach im Headset-Test prüfen, ob der Blick den Punkten folgt.")));
        k.Children.Add(Ui.Status(Level.Info, "Tipp: Nach der Blick-Kalibrierung den Headset-Test machen – Schritt „Eye-Tracking“ zeigt, ob der Blick sauber folgt."));
        var keys = new StackPanel();
        foreach (var hk in Hotkeys.All)
        {
            bool taken = Hotkeys.Failed.Contains(hk.Keys);
            keys.Children.Add(Ui.Status(taken ? Level.Warn : Level.Info, $"{hk.Keys}  –  {hk.What}" + (taken ? "  (von anderem Programm belegt)" : "")));
        }
        Add(Ui.Card("Tastenkürzel", keys, "Funktionieren überall, auch mitten im Spiel. Jede Aktion wird angesagt."));
        Add(Ui.Card("Kalibrierung", k, "Hierfür werden die vorhandenen, offiziellen Programme genutzt – sie kalibrieren mit den Original-Abläufen."));
    }

    Button Btn(string text, Func<bool> action) => Ui.Btn(text, async (b, _) => await Ui.Guard(async () => { Report(await Task.Run(action)); }, b as Button));

    void Report(bool ok)
    {
        _msg.Text = ok ? "✓ Übernommen." : "✗ " + (Recenter.LastError ?? "Nicht möglich.");
        _msg.Foreground = Ui.LevelBrush(ok ? Level.Ok : Level.Bad);
        if (!ok) AppLog.Warn("Ausrichtung: " + Recenter.LastError);
        Dispatcher.BeginInvoke(Refresh);
    }

    async Task Countdown(int secs)
    {
        for (int i = secs; i > 0; i--)
        {
            _msg.Text = $"Brille aufsetzen und geradeaus schauen … {i}"; _msg.Foreground = Ui.LevelBrush(Level.Warn);
            Speech.Say(i == secs ? $"Zentrieren in {secs} Sekunden. Schau geradeaus." : i.ToString(), true);
            await Task.Delay(1000);
        }
        bool ok = await Task.Run(Recenter.CenterHere);
        Speech.Say(ok ? "Zentriert." : "Zentrieren nicht möglich.", true);
        Report(ok);
    }

    /// <summary>Drei Bodenpunkte mit einem Controller: Punkt gilt, wenn ein Controller 1 s ruhig unter 40 cm Höhe liegt.</summary>
    async Task MeasureFloor()
    {
        var pts = new List<(double x, double y, double z)>();
        Speech.Say("Boden messen. Halte einen Controller mit dem Leuchtring flach auf den Boden, an drei Stellen nacheinander.", true);
        await Task.Run(() =>
        {
            var until = DateTime.Now.AddSeconds(90);
            var hist = new List<(double x, double y, double z)>();
            while (pts.Count < 3 && DateTime.Now < until)
            {
                if (!VrLink.Acquire(out _)) return;
                try
                {
                    var poses = FramePacer.OpenVR.GetPoses(1);
                    (double x, double y, double z)? best = null;
                    for (uint i = 1; i < FramePacer.OpenVR.MaxDevices; i++)
                    {
                        var p = poses[i];
                        if (p.PoseIsValid == 0 || FramePacer.OpenVR.DeviceClass(i) != FramePacer.OpenVR.ClassController) continue;
                        if (best == null || p.Y < best.Value.y) best = (p.X, p.Y, p.Z);
                    }
                    if (best is { } b && b.y < 0.4)
                    {
                        hist.Add(b);
                        if (hist.Count > 25) hist.RemoveAt(0);
                        bool still = hist.Count == 25 && hist.Max(q => Dist(q, hist[0])) < 0.01;
                        bool far = pts.All(q => Math.Sqrt((q.x - b.x) * (q.x - b.x) + (q.z - b.z) * (q.z - b.z)) > 0.4);
                        if (still && far)
                        {
                            pts.Add((hist.Average(q => q.x), hist.Min(q => q.y), hist.Average(q => q.z)));
                            hist.Clear();
                            Speech.Say($"Punkt {pts.Count} erfasst." + (pts.Count < 3 ? " Nächste Stelle." : ""), true);
                            Dispatcher.BeginInvoke(() => { _msg.Text = $"Punkt {pts.Count} von 3 erfasst."; _msg.Foreground = Ui.LevelBrush(Level.Ok); });
                        }
                    }
                    else hist.Clear();
                }
                finally { VrLink.Release(); }
                Thread.Sleep(40);
            }
        });
        if (pts.Count == 0) { Recenter.Status(); _msg.Text = "✗ Kein Bodenpunkt erfasst (Controller an?)."; _msg.Foreground = Ui.LevelBrush(Level.Bad); return; }
        // Der Messpunkt (Controller-Mitte) liegt beim flach aufgelegten Leuchtring ca. 4 cm über dem Boden
        bool ok = await Task.Run(() => Recenter.FloorFromPoints(pts, 0.04));
        Speech.Say(ok ? "Boden eingestellt." : "Boden konnte nicht eingestellt werden.", true);
        Report(ok);
    }

    static double Dist((double x, double y, double z) a, (double x, double y, double z) b) => Math.Sqrt((a.x - b.x) * (a.x - b.x) + (a.y - b.y) * (a.y - b.y) + (a.z - b.z) * (a.z - b.z));

    static Button Launch(string text, string exe, string tip) => Ui.Btn(text, (_, _) => Start(exe, true), true, tip);

    /// <summary>Kalibrierprogramm starten (auch per Tastenkürzel). false = ging nicht (mit Meldung bzw. Ansage).</summary>
    public static bool Start(string exe, bool dialogs)
    {
        if (exe == null || !File.Exists(exe))
        {
            AppLog.Warn("Programm nicht gefunden: " + exe);
            if (dialogs) MessageBox.Show("Programm nicht gefunden:\n" + exe, "PSVR2 Master Toolkit"); else Speech.Say("Programm nicht gefunden.", true);
            return false;
        }
        if (!SteamVr.Running)
        {
            if (dialogs) MessageBox.Show("Bitte zuerst SteamVR starten – die Kalibrierung läuft in der Brille.", "PSVR2 Master Toolkit"); else Speech.Say("SteamVR läuft nicht.", true);
            return false;
        }
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) });
        AppLog.Info("Gestartet: " + Path.GetFileName(exe) + " – Anweisungen in der Brille folgen.");
        return true;
    }
}
