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
    static int _rumbleHz = 20;
    static Task<bool?> _unlockedProbe;

    void Set(string reason, Action<JsonObject> mutate) => _ = Ui.Guard(async () =>
    {
        await Task.Run(() => VrConfig.Update(reason, mutate));
        Refresh();
        MainWindow.Instance?.RefreshStatus();
    });

    public override void OnShown()
    {
        // Ergebnis „nicht feststellbar“ beim naechsten Oeffnen neu pruefen (z. B. SteamVR inzwischen gestartet)
        if (_unlockedProbe is { IsCompleted: true } t && (!t.IsCompletedSuccessfully || t.Result == null)) _unlockedProbe = null;
        base.OnShown();
    }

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
        Add(RumbleCard());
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

    UIElement RumbleCard()
    {
        var vb = new StackPanel();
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
        return Ui.Card("Vibration der Brille", vb);
    }

    /// <summary>Freigeschaltete Brille (Jailbreak)? Erkennbar am Augenkamera-Bild, das nur dann ankommt. null = nicht feststellbar.</summary>
    static bool? ProbeUnlocked()
    {
        if (!SteamVr.Running || !ToolkitApi.Acquire()) return null;
        try { return ToolkitApi.DriverActive ? ToolkitApi.ReadEyeImage(500) != null : null; }
        finally { ToolkitApi.Release(); }
    }
    static bool _rumbleOn;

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
