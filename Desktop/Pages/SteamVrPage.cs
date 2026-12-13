using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using FramePacer.App.Controls;
using FramePacer.Core;

namespace FramePacer.App.Pages;

/// <summary>Globale SteamVR-Einstellungen: Bildrate, Auflösung, Motion Smoothing, Bildrate pro Spiel, Standby.</summary>
public sealed class SteamVrPage : PageBase
{
    public override string Title => "SteamVR & Brille";
    public override string Subtitle => "Bildrate, Auflösung, Zwischenbilder und Standby – gelten für alle Spiele, sofern ein Spiel nichts Eigenes hat";
    public override string Icon => "";

    int _customPct = -1;

    void Set(string reason, Action<JsonObject> mutate) => _ = Ui.Guard(async () =>
    {
        await Task.Run(() => VrConfig.Update(reason, mutate));
        Refresh();
        MainWindow.Instance?.RefreshStatus();
    });

    protected override void Build()
    {
        var cfg = VrConfig.Read();
        var sv = VrConfig.Section(cfg, "steamvr");
        var hmd = SteamVr.ReadHmd();
        int nat = hmd.NativePct();
        int hz = (int)(VrConfig.Num(sv, "preferredRefreshRate") ?? VrConfig.DefaultHz);
        var gs = VrConfig.GlobalScale(cfg);
        int pct = gs.HasValue ? (int)Math.Round(gs.Value * 100) : 0;
        bool ms = VrConfig.Bool(sv, "motionSmoothing") != false;
        bool perApp = VrConfig.Bool(sv, "enablePerAppFPS") == true;

        // ---- Bildrate
        var rate = new StackPanel();
        rate.Children.Add(Ui.Row("Bildrate der Brille",
            Ui.Segments("hz", new (string, object)[] { ("90 Hz", 90), ("120 Hz", 120) }, hz, v =>
                Set($"hz-{v}", c => VrConfig.Section(c, "steamvr", true)["preferredRefreshRate"] = (int)v)),
            hz > 0 ? $"Frame-Budget {Ui.N(1000.0 / hz, 2)} ms pro Bild. 120 Hz wirkt flüssiger, braucht aber 33 % mehr Leistung." : "Nicht gesetzt – SteamVR wählt selbst."));
        rate.Children.Add(Ui.Row("Bildrate pro Spiel",
            Ui.Switch("erlauben", perApp, on => Set("perapp-fps", c => VrConfig.Section(c, "steamvr", true)["enablePerAppFPS"] = on)),
            "Nötig, damit einzelne Spiele (Seite „Spiele“) mit 90 Hz laufen können, während der Rest 120 Hz nutzt."));
        Add(Ui.Card("Bildrate", rate));

        // ---- Aufloesung
        var res = new StackPanel();
        object sel = !gs.HasValue ? 0 : pct == nat ? nat : pct == 100 ? 100 : (object)"eigen";
        var opts = new List<(string, object)> { ($"Display-nativ ({nat} %)", nat), ("SteamVR 100 %", 100), ("Automatisch", 0) };
        if (sel is string) opts.Add(($"Eigener Wert ({pct} %)", "eigen"));
        res.Children.Add(Ui.Row("Auflösung (global)", Ui.Segments("res", opts, sel, v =>
        {
            if (v is string) return;
            int p = (int)v;
            Set(p == 0 ? "aufloesung-auto" : $"aufloesung-{p}", c =>
            {
                var s = VrConfig.Section(c, "steamvr", true);
                if (p == 0) s["supersampleManualOverride"] = false;
                else { s["supersampleManualOverride"] = true; s["supersampleScale"] = Math.Round(p / 100.0, 2); }
            });
        }), gs.HasValue ? $"{hmd.EyeRes(gs.Value)} Pixel pro Auge." : "SteamVR passt die Auflösung selbst an die Leistung an – schwankt."));

        if (_customPct < 0) _customPct = gs.HasValue ? pct : nat;
        var row = Ui.Tune(30, 200, _customPct, 1, v => $"{v:F0} %  ·  {hmd.EyeRes(v / 100.0)}", v =>
        {
            int p = (int)v; _customPct = p;
            Set($"aufloesung-{p}", c => { var s = VrConfig.Section(c, "steamvr", true); s["supersampleManualOverride"] = true; s["supersampleScale"] = Math.Round(p / 100.0, 2); });
        }, nat);
        res.Children.Add(Ui.Row("Eigener Wert", row, $"Panel: {hmd.PanelW}×{hmd.PanelH} pro Auge. Display-nativ = {nat} % (Linsenverzerrung eingerechnet). Mehr kostet Leistung ohne viel Schärfegewinn."));
        Add(Ui.Card("Auflösung", res, "Spiele können zusätzlich einen eigenen Faktor haben (Seite „Spiele“) – der wird mit diesem Wert multipliziert."));

        // ---- Motion Smoothing
        var msp = new StackPanel();
        msp.Children.Add(Ui.Row("Motion Smoothing", Ui.Switch(ms ? "an – Zwischenbilder" : "aus – nur echte Frames", ms, on =>
            Set(on ? "motionsmoothing-an" : "motionsmoothing-aus", c => VrConfig.Section(c, "steamvr", true)["motionSmoothing"] = on)),
            "Empfohlen: AUS. Berechnete Zwischenbilder verursachen Doppelbilder und Schlieren. Stattdessen Hz/Auflösung so wählen, dass das Spiel das Budget schafft."));
        Add(Ui.Card("Zwischenbilder", msp));

        var info = new StackPanel();
        info.Children.Add(Ui.Status(Level.Info, $"Brille: {hmd.PanelW}×{hmd.PanelH} pro Auge, {Ui.N(hmd.Hz, 2)} Hz, SteamVR 100 % = {hmd.RecW}×{hmd.RecH} (Quelle: {hmd.Source})."));
        info.Children.Add(Ui.Status(Level.Info, SteamVr.Running ? "SteamVR läuft – Änderungen werden sofort live übergeben." : "SteamVR ist beendet – Änderungen werden direkt in die Datei geschrieben."));
        info.Children.Add(Ui.Status(Level.Info, "Vor jeder Änderung wird automatisch eine Sicherung angelegt (Seite „Sicherungen“)."));
        Add(StandbyCard());
        Add(Ui.Card("Hinweise", info));
    }

    // ---------------------------------------------------------------- Standby (SteamVR-Energieverwaltung)
        UIElement StandbyCard()
    {
        var sp = new StackPanel();
        double hmd = 5, ctl = 300;
        try
        {
            var pw = VrConfig.Section(VrConfig.Read(), "power");
            hmd = VrConfig.Num(pw, "turnOffScreensTimeout") ?? 5;      // SteamVR-Standard: 5 s
            ctl = VrConfig.Num(pw, "turnOffControllersTimeout") ?? 300; // SteamVR-Standard: 5 min
        }
        catch { }
        sp.Children.Add(Ui.Row("Brille in Standby nach", TimeChoice("hmd", hmd, "turnOffScreensTimeout", "standby-brille"),
            "So lange darf die Brille abgesetzt sein, bevor die Displays ausgehen. SteamVR-Standard: 5 s."));
        sp.Children.Add(Ui.Row("Controller aus nach", TimeChoice("ctl", ctl, "turnOffControllersTimeout", "standby-controller"),
            "So lange dürfen die Controller unbenutzt sein, bevor SteamVR sie ausschaltet. SteamVR-Standard: 5 min."));
        sp.Children.Add(Ui.Status(Level.Info, "Geht die Brille in Standby, legt der PSVR2-Treiber die Controller zusätzlich nach ca. 1 Minute schlafen – unabhängig von der Controller-Zeit. Aufwecken: PS-Taste."));
        sp.Children.Add(Ui.Status(Level.Info, SteamVr.Running ? "Änderungen wirken sofort, ohne Neustart." : "SteamVR ist beendet – Änderungen gelten beim nächsten Start."));
        return Ui.Card("Standby", sp, "Wann Brille und Controller in den Energiesparmodus gehen – jede Änderung wird vorher gesichert.");
    }

    UIElement TimeChoice(string group, double current, string key, string reason)
    {
        // Regler 0..1000 -> 5 s .. 60 min logarithmisch (kurze Zeiten fein, lange grob), auf runde Werte
        static double ToSec(double x) { double s = 5 * Math.Pow(720, x / 1000); return s < 60 ? Math.Round(s) : s < 120 ? Math.Round(s / 5) * 5 : s < 600 ? Math.Round(s / 15) * 15 : Math.Round(s / 60) * 60; }
        static double ToPos(double sec) => 1000 * Math.Log(Math.Clamp(sec, 5, 3600) / 5) / Math.Log(720);
        static string Fmt(double s) => s >= 60 ? (s % 60 == 0 ? $"{s / 60:F0} min" : $"{Math.Floor(s / 60):F0}:{s % 60:00} min") : $"{s:F0} s";
        double def = key == "turnOffScreensTimeout" ? 5 : 300;
        return Ui.Tune(0, 1000, ToPos(current), 1, x => Fmt(ToSec(x)), x => _ = Ui.Guard(async () =>
        {
            double s = ToSec(x);
            await Task.Run(() => VrConfig.Update($"{reason}-{s:F0}s", c => VrConfig.Section(c, "power", true)[key] = s));
            AppLog.Ok($"{(key == "turnOffScreensTimeout" ? "Brille geht" : "Controller gehen")} jetzt nach {Fmt(s)} in den Energiesparmodus.");
            Refresh();
        }), ToPos(def));
    }
}
