using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using FramePacer.App.Controls;
using FramePacer.Core;

namespace FramePacer.App.Pages;

/// <summary>Blickgesteuertes Foveated Rendering: eingebaut im Spiel (Anti-Cheat-sicher) oder per Modul (DX11/DX12, OpenVR/OpenXR).</summary>
public sealed class FoveatedPage : PageBase
{
    public override string Title => "Foveated Rendering";
    public override string Subtitle => "Nur dort scharf rendern, wo du hinschaust – PSVR2-Eye-Tracking + Variable Rate Shading";
    public override string Icon => "";

    Foveated.Settings _set;

    void Do(Action a) => _ = Ui.Guard(async () => { await Task.Run(a); Refresh(); });

    protected override void Build()
    {
        // ---- Zustand
        var st = new StackPanel();
        st.Children.Add(Ui.Status(Foveated.ToolkitPresent ? Level.Ok : Level.Bad, Foveated.ToolkitPresent
            ? "PSVR2 Toolkit gefunden – Blickdaten verfügbar (auch für OpenXR-Spiele über SteamVR)."
            : "PSVR2 Toolkit nicht gefunden – ohne Toolkit gibt es keine Blickdaten (nur festes Foveated Rendering)."));
        st.Children.Add(Ui.Status(Foveated.Built ? Level.Ok : Level.Bad, Foveated.Built ? $"Modul vorhanden: {Paths.ModulBin}" : "Modul nicht gebaut (FoveatedModul\\build.cmd)."));
        st.Children.Add(Ui.Status(Level.Info, "Anti-Cheat: Spiele mit Easy Anti-Cheat, BattlEye usw. bekommen das Modul nie – der Anti-Cheat sieht keine Absicht, nur fremden Code im Spiel. Für solche Spiele nur der eingebaute Weg unten."));
        Add(Ui.Card("Zustand", st));

        Add(NativeCard());
        Add(XrCard());
        Add(OpenVrCard());
        Add(SettingsCard());
    }

    // ---------------------------------------------------------------- eingebaut (iRacing)
    UIElement NativeCard()
    {
        var sp = new StackPanel();
        sp.Children.Add(Ui.Status(Level.Info, "Diese Spiele rendern selbst foveated und holen den Blick über OpenXR von SteamVR. Es wird nichts ins Spiel geladen."));
        var ir = NativeFoveated.ReadIRacing();
        if (ir == null) sp.Children.Add(Ui.Status(Level.Info, "iRacing: nicht gefunden (oder noch nie in VR gestartet)."));
        else
        {
            sp.Children.Add(Ui.Status(ir.Optimal ? Level.Ok : Level.Warn, ir.Optimal
                ? "iRacing: OpenXR + Foveated + Eye-Tracking eingeschaltet."
                : $"iRacing: noch nicht optimal (OpenXR {(ir.OpenXr ? "an" : "aus")}, VR-Modus {ir.VrMode}, Eye-Tracking {(ir.AllowEye ? "an" : "aus")})."));
            var btns = new List<UIElement>();
            if (!ir.Optimal)
                btns.Add(Ui.Btn("In iRacing einschalten", (_, _) => Do(() => NativeFoveated.SetIRacing(new() { ["OpenXREnabled"] = "1", ["VRMode"] = "2", ["AllowEyeTracking"] = "1" })), true));
            btns.Add(Ui.Switch("Blickpunkt im Spiel anzeigen (zum Testen)", ir.ShowEye, on => Do(() => NativeFoveated.SetIRacing(new() { ["ShowEyeTracking"] = on ? "1" : "0" }))));
            sp.Children.Add(Ui.Buttons(btns.ToArray()));
            if (NativeFoveated.IRacingSimRunning) sp.Children.Add(Ui.Status(Level.Warn, "iRacing-Simulation läuft – Änderungen erst nach dem Beenden möglich."));
        }
        sp.Children.Add(Ui.Status(Level.Info, "Le Mans Ultimate: kein eingebautes Eye-Tracking-Foveated Rendering – und Easy Anti-Cheat. Dort bleiben Hz/Auflösung (Seiten „Spiele“ und „Messung“)."));
        return Ui.Card("Im Spiel eingebaut (Anti-Cheat-sicher)", sp);
    }

    // ---------------------------------------------------------------- OpenXR-Layer
    UIElement XrCard()
    {
        var sp = new StackPanel();
        bool on = Foveated.XrLayerOn;
        sp.Children.Add(Ui.Row("OpenXR-Layer", Ui.Switch(on ? "registriert" : "abgemeldet", on, v => Do(() => Foveated.XrLayerOn = v)),
            "Wird nur für Programme aus der Freigabeliste aktiv, alle anderen OpenXR-Spiele bleiben unberührt."));
        var list = Foveated.XrAllowed();
        if (list.Count == 0) sp.Children.Add(Ui.Status(Level.Info, "Noch keine Programme freigegeben."));
        foreach (var exe in list)
        {
            var g = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var b = Ui.Btn("Entfernen", (_, _) => Do(() => Foveated.DisallowXr(exe)));
            DockPanel.SetDock(b, Dock.Right); g.Children.Add(b);
            g.Children.Add(Ui.Status(Level.Ok, exe));
            sp.Children.Add(g);
        }
        sp.Children.Add(Ui.Buttons(Ui.Btn("Spiel freigeben …", (_, _) =>
        {
            var d = new OpenFileDialog { Title = "Spiel-Programm (exe) wählen", Filter = "Programme (*.exe)|*.exe" };
            if (d.ShowDialog() == true) Do(() => Foveated.AllowXr(d.FileName));
        })));
        return Ui.Card("OpenXR-Spiele (DX11 + DX12)", sp, "Für Spiele, die OpenXR nutzen. Freigabe pro Programm, Anti-Cheat wird vorher geprüft.");
    }

    // ---------------------------------------------------------------- OpenVR-Proxy
    UIElement OpenVrCard()
    {
        var sp = new StackPanel();
        var known = Foveated.KnownOpenVrGames();
        if (known.Count == 0) sp.Children.Add(Ui.Status(Level.Info, "Noch in keinem Spielordner installiert."));
        foreach (var dir in known)
        {
            bool inst = Directory.Exists(dir) && Foveated.FindOpenVrDirs(dir).Any(x => x.Installed);
            var g = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var bp = new StackPanel { Orientation = Orientation.Horizontal };
            if (inst) bp.Children.Add(Ui.Btn("Aktualisieren", (_, _) => Do(() => Foveated.InstallOpenVr(dir)), false, "Neueste Modul-Version in den Spielordner kopieren"));
            bp.Children.Add(Ui.Btn("Entfernen", (_, _) => { if (Ui.Confirm($"Eintrag „{dir}“ entfernen? Ist das gesicherte Original noch da, wird es wiederhergestellt.")) Do(() =>
            {
                if (!Foveated.UninstallOpenVr(dir)) AppLog.Warn($"{dir}: Eintrag entfernt, kein gesichertes Original gefunden. Falls das Spiel nicht startet: in Steam „Dateien auf Fehler überprüfen“.");
            }); }));
            DockPanel.SetDock(bp, Dock.Right); g.Children.Add(bp);
            g.Children.Add(Ui.Status(inst ? Level.Ok : Level.Warn, inst ? dir : dir + " (nicht mehr installiert)"));
            sp.Children.Add(g);
        }
        sp.Children.Add(Ui.Buttons(Ui.Btn("Spielordner hinzufügen …", (_, _) =>
        {
            var d = new OpenFolderDialog { Title = "Installationsordner des Spiels wählen" };
            if (d.ShowDialog() == true)
            {
                var ac = Foveated.FindAntiCheat(d.FolderName);
                if (ac.Count > 0) { AppLog.Warn($"Anti-Cheat gefunden ({string.Join(", ", ac)}) – nicht installiert."); MessageBox.Show($"In diesem Spiel steckt ein Anti-Cheat ({string.Join(", ", ac)}).\nDas Modul wird hier nicht installiert, sonst droht eine Sperre.", "PSVR2 Master Toolkit", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
                if (Ui.Confirm($"Modul in „{d.FolderName}“ installieren?\nDie originale openvr_api.dll wird als openvr_api_orig.dll gesichert und kann jederzeit zurückgeholt werden."))
                    Do(() => Foveated.InstallOpenVr(d.FolderName));
            }
        })));
        return Ui.Card("OpenVR-Spiele (DX11 + DX12)", sp, "Für Spiele mit eigener openvr_api.dll. Das Original bleibt gesichert, „Entfernen“ stellt es wieder her.");
    }

    // ---------------------------------------------------------------- Einstellungen
    UIElement SettingsCard()
    {
        var sp = new StackPanel();
        if (!File.Exists(Foveated.DefaultIni)) { sp.Children.Add(Ui.Status(Level.Warn, "Einstellungsdatei fehlt: " + Foveated.DefaultIni)); return Ui.Card("Einstellungen", sp); }
        _set ??= Foveated.Load(Foveated.DefaultIni);
        var s = _set;
        sp.Children.Add(Ui.Row("Modul", Ui.Switch(s.Enabled ? "aktiv" : "aus (bleibt installiert, tut nichts)", s.Enabled, v => s.Enabled = v)));
        sp.Children.Add(Ui.Row("Blicksteuerung", Ui.Switch(s.UseGaze ? "scharfer Bereich folgt dem Blick" : "fest in der Mitte", s.UseGaze, v => s.UseGaze = v)));
        sp.Children.Add(Ui.Row("Scharfer Bereich", RadiusSlider(0.15, 0.60, s.InnerRadius, v => s.InnerRadius = v), "Anteil der halben Bildhöhe mit voller Qualität. Größer = schärfer, weniger Gewinn."));
        sp.Children.Add(Ui.Row("Übergangsbereich (2×2)", RadiusSlider(0.30, 0.90, s.MidRadius, v => s.MidRadius = v), "Bis hierhin halbe Auflösung beim Shading, danach der Rand."));
        sp.Children.Add(Ui.Row("Rand", Ui.Switch(s.Outer4x4 ? "4×4 (mehr Leistung)" : "2×2 (unauffälliger)", s.Outer4x4, v => s.Outer4x4 = v)));
        sp.Children.Add(Ui.Row("Spiegeln", Ui.Buttons(Ui.Switch("waagrecht", s.FlipX, v => s.FlipX = v), Ui.Switch("senkrecht", s.FlipY, v => s.FlipY = v)), "Nur falls der scharfe Bereich falsch herum wandert (Standard ist per Blick-Test kalibriert)."));
        sp.Children.Add(Ui.Row("Protokoll", Ui.Switch("psvr2_foveated.log schreiben", s.Log, v => s.Log = v)));
        sp.Children.Add(Ui.Buttons(
            Ui.Btn("Übernehmen", (_, _) => Do(() =>
            {
                if (s.MidRadius <= s.InnerRadius) s.MidRadius = Math.Min(0.95, s.InnerRadius + 0.10);
                Foveated.Save(Foveated.DefaultIni, s);
                int n = 0;
                foreach (var dir in Foveated.KnownOpenVrGames()) { var ini = Directory.Exists(dir) ? Foveated.IniFor(dir) : null; if (ini != null) { Foveated.Save(ini, s); n++; } }
                AppLog.Ok($"Foveated-Einstellungen gespeichert (OpenXR-Layer{(n > 0 ? $" + {n} OpenVR-Spiel(e)" : "")}) – wirkt beim nächsten Spielstart.");
            }), true),
            Ui.Btn("Verwerfen", (_, _) => { _set = null; Refresh(); })));
        return Ui.Card("Einstellungen des Moduls", sp, "Gelten für den OpenXR-Layer und alle OpenVR-Spiele mit Modul. Wirken beim nächsten Spielstart.");
    }

    static UIElement RadiusSlider(double min, double max, double val, Action<double> set)
    {
        var sl = new Slider { Minimum = min, Maximum = max, TickFrequency = 0.05, IsSnapToTickEnabled = true, Value = val, Width = 320, VerticalAlignment = VerticalAlignment.Center };
        var t = new TextBlock { Width = 80, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        void U() { t.Text = Ui.N(sl.Value, 2); set(Math.Round(sl.Value, 2)); }
        sl.ValueChanged += (_, _) => U(); t.Text = Ui.N(val, 2);
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        p.Children.Add(sl); p.Children.Add(t);
        return p;
    }
}
