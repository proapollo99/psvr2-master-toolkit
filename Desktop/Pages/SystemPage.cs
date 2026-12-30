using System.Windows;
using System.Windows.Controls;
using FramePacer.App.Controls;
using FramePacer.Core;

namespace FramePacer.App.Pages;

/// <summary>PC-Seite: Windows-Bremsen, NVIDIA-Treiberdaten + Checkliste, SteamVR neu starten.</summary>
public sealed class SystemPage : PageBase
{
    public override string Title => "System";
    public override string Subtitle => "Windows, NVIDIA-Treiber und SteamVR-Dienst";
    public override string Icon => "";

    TkStatus _tkLast;   // Ergebnis der letzten manuellen Pruefung

    void Do(Action a) => _ = Ui.Guard(async () => { await Task.Run(a); Refresh(); MainWindow.Instance?.RefreshStatus(); });

    protected override void Build()
    {
        // ---- Windows
        var w = new StackPanel();
        foreach (var c in WindowsTweaks.Checks()) w.Children.Add(Ui.Status(c.Ok ? Level.Ok : Level.Bad, c.Text));   // grün = optimal, rot = ändern
        w.Children.Add(Ui.Buttons(Ui.Btn(WindowsTweaks.AllOptimal ? "Alles optimal ✓" : "Alles auf einmal optimal setzen", (_, _) => Do(WindowsTweaks.ApplyOptimal), !WindowsTweaks.AllOptimal,
            "Energieplan Höchstleistung, Game DVR aus, Spielmodus an, USB-/PCIe-Energiesparen aus, kein Schlafmodus am Netz – vorher gesichert")));
        ((FrameworkElement)w.Children[^1]).Margin = new Thickness(0, 0, 0, 12);
        w.Children.Add(Ui.Row("Game DVR / Hintergrundaufnahme", Ui.Switch(WindowsTweaks.GameDvrOff ? "aus" : "an – kostet Leistung", WindowsTweaks.GameDvrOff, off => Do(() => { Backups.Create("windows"); WindowsTweaks.SetGameDvr(off); AppLog.Ok($"Game DVR {(off ? "aus" : "an")}."); })),
            "Xbox-Aufnahme im Hintergrund – sollte für VR aus sein."));
        w.Children.Add(Ui.Row("Spielmodus", Ui.Switch(WindowsTweaks.GameModeOn ? "an" : "aus", WindowsTweaks.GameModeOn, on => Do(() => { Backups.Create("windows"); WindowsTweaks.SetGameMode(on); AppLog.Ok($"Spielmodus {(on ? "an" : "aus")}."); })),
            "Windows bevorzugt das Spiel bei CPU-Zeit und unterdrückt Updates im Spiel."));
        w.Children.Add(Ui.Row("USB-Energiesparen", Ui.Switch(WindowsTweaks.UsbSuspendOff ? "aus" : "an – kann Aussetzer verursachen", WindowsTweaks.UsbSuspendOff, off => Do(() => { Backups.Create("windows"); WindowsTweaks.SetUsbSuspend(off); AppLog.Ok($"USB-Energiesparen {(off ? "aus" : "an")}."); })),
            $"Gilt für den aktiven Energieplan „{WindowsTweaks.ActiveSchemeName()}“ (Netzbetrieb)."));
        w.Children.Add(Ui.Status(WindowsTweaks.HagsOn ? Level.Ok : Level.Info, $"Hardwarebeschleunigte GPU-Planung: {(WindowsTweaks.HagsOn ? "an" : "aus")} (Windows-Einstellungen → Grafik, Neustart nötig). Laut Microsoft nur eine wählbare Option ohne garantierten Gewinn – am besten mit der Seite „Messen“ vorher/nachher vergleichen."));
        w.Children.Add(Ui.Status(Level.Info, $"Speicher-Integrität (Kernisolierung): {(WindowsTweaks.MemoryIntegrityOn ? "an" : "aus")} – Sicherheitsfunktion, wird hier bewusst nicht geändert."));
        Add(Ui.Card("Windows", w, "Jede Änderung wird vorher gesichert."));

        // ---- NVIDIA
        var nv = new StackPanel();
        if (!Nvml.Available) nv.Children.Add(Ui.Status(Level.Warn, "NVIDIA-Treiberdaten nicht verfügbar (nvml.dll fehlt)."));
        else
        {
            var s = Nvml.Read();
            var tiles = new WrapPanel();
            tiles.Children.Add(Ui.Metric("GPU", Nvml.Name.Replace("NVIDIA GeForce ", ""), "Treiber " + Nvml.Driver));
            tiles.Children.Add(Ui.Metric("Last", $"{s.Util} %", $"Takt {s.ClockMhz}/{s.ClockMax} MHz"));
            tiles.Children.Add(Ui.Metric("Temperatur", $"{s.Temp} °C", s.Throttle ? "drosselt!" : "keine Drosselung", s.Throttle ? Level.Bad : Level.Ok));
            tiles.Children.Add(Ui.Metric("Strom", $"{s.PowerW:F0} W", $"Limit {s.PowerLimitW:F0} W"));
            tiles.Children.Add(Ui.Metric("VRAM", $"{s.VramUsedMb / 1024:F1} GB", $"von {s.VramTotalMb / 1024:F1} GB"));
            bool pcieOk = s.PcieGen >= s.PcieGenMax && s.PcieWidth >= s.PcieWidthMax;
            tiles.Children.Add(Ui.Metric("PCIe", $"Gen{s.PcieGen} x{s.PcieWidth}", $"max Gen{s.PcieGenMax} x{s.PcieWidthMax} (im Leerlauf niedriger normal)"));
            nv.Children.Add(tiles);
            nv.Children.Add(Ui.Buttons(Ui.Btn("Aktualisieren", (_, _) => Refresh())));
        }
        nv.Children.Add(new TextBlock { Text = "Von Hand in der NVIDIA-Systemsteuerung (3D-Einstellungen → Globale Einstellungen):", Style = Ui.S("Label"), Margin = new Thickness(0, 12, 0, 6) });
        foreach (var t in new[]
        {
            "Energieverwaltungsmodus: Maximale Leistung bevorzugen",
            "Shader-Cache-Größe: 10 GB oder Unbegrenzt (weniger Nachlade-Ruckler)",
            "Vorgerenderte Einzelbilder für Virtual Reality: 1",
            "Virtual Reality – Variable Rate Supersampling: Aus",
            "Texturfilterung – Qualität: Hohe Leistung (optional, kleiner Gewinn)",
            "NVIDIA-Overlay (Alt+Z) / Instant Replay beim VR-Spielen aus",
        }) nv.Children.Add(Ui.Status(Level.Info, t));
        Add(Ui.Card("NVIDIA", nv, "Live-Werte direkt aus dem Treiber. Treiber-Einstellungen lassen sich nicht automatisch setzen."));

        // ---- PSVR2 Toolkit (Waechter: standardmaessig aus, nur bei Bedarf)
        var tk = new StackPanel();
        bool auto = AppSettings.Current.ToolkitGuardAuto;
        var now = ToolkitGuard.Check();
        var ts = auto ? now : _tkLast;
        tk.Children.Add(Ui.Status(now.Level, now.Text));
        if (now.State is TkState.Eigenbau or TkState.Offiziell)
        {
            bool official = now.State == TkState.Offiziell;
            Button Choice(string label, bool target) => Ui.Btn(label, async (s, _) => await Ui.Guard(async () =>
            {
                if (!Ui.Confirm($"Auf „{label}“ umschalten?\nSteamVR wird dafür beendet und neu gestartet (ein laufendes Spiel wird geschlossen). Der jetzige Treiber wird gesichert.")) return;
                try { await ToolkitGuard.Use(target); }
                finally { _tkLast = ToolkitGuard.Check(); Refresh(); MainWindow.Instance?.RefreshStatus(); }
            }, s as Button), official == target);
            var mine = Choice("Gemoddeter Treiber", false); var original = Choice("Original-Treiber", true);
            mine.IsEnabled = official; original.IsEnabled = !official;
            tk.Children.Add(Ui.Row("Treiber", Ui.Buttons(mine, original),
                "Original = PSVR2 Toolkit von BnuuySolutions (wird beim ersten Mal von GitHub geladen). Damit sind die Zusatzfunktionen ausgegraut: Zitterfilter, Sticks, Trigger, Finger, Vibrationsstärke, Sprungwächter, Blick- und Lidschlag-Befehle."));
        }
        var btns = new List<UIElement>
        {
            Ui.Btn("Jetzt prüfen", (_, _) => { _tkLast = ToolkitGuard.Check(); AppLog.Add(_tkLast.Level == Level.Ok ? Level.Ok : _tkLast.Level, "PSVR2 Toolkit: " + _tkLast.Text); Refresh(); }, !auto)
        };
        if (ts?.CanReinstall == true)
            btns.Add(Ui.Btn("Gemoddeten Treiber wieder einsetzen", async (s, _) => await Ui.Guard(async () =>
            {
                if (!Ui.Confirm("Gemoddeten Treiber wieder einsetzen?\nSteamVR wird dafür kurz beendet und neu gestartet. Sonys aktuelle Datei wird vorher gesichert.")) return;
                await ToolkitGuard.Reinstall(); _tkLast = ToolkitGuard.Check(); Refresh(); MainWindow.Instance?.RefreshStatus();
            }, s as Button), true));
        tk.Children.Add(Ui.Buttons(btns.ToArray()));
        tk.Children.Add(Ui.Row("Wächter", Ui.Switch(auto ? "an – prüft laufend und meldet Änderungen" : "aus – nur „Jetzt prüfen“", auto, on =>
        {
            AppSettings.Current.ToolkitGuardAuto = on; AppSettings.Current.Save();
            AppLog.Info("Toolkit-Wächter " + (on ? "eingeschaltet." : "ausgeschaltet."));
            Refresh();
        }), "Nur bei Bedarf einschalten, z. B. wenn Steam gerade die PlayStation VR2 App aktualisiert."));
        Add(Ui.Card("PSVR2 Toolkit", tk, "Treiber in SteamVR_Plug-In\\bin\\win64"));
        // ---- SteamVR
        var sv = new StackPanel();
        bool run = SteamVr.Running, broken = run && SteamVr.NamespaceBroken;
        sv.Children.Add(Ui.Status(broken ? Level.Bad : run ? Level.Ok : Level.Info, broken
            ? "SteamVR hängt: Der Verbindungsdienst ist ausgefallen – neue Spiele bekommen keine Verbindung. Neu starten hilft."
            : run ? "SteamVR läuft." : "SteamVR ist beendet."));
        sv.Children.Add(Ui.Buttons(
            Ui.Btn(run ? "SteamVR neu starten" : "SteamVR starten", async (s, _) => await Ui.Guard(async () => { await SteamVr.Restart(); Refresh(); MainWindow.Instance?.RefreshStatus(); }, s as Button), broken),
            Ui.Btn("SteamVR beenden", async (s, _) => await Ui.Guard(async () => { if (Ui.Confirm("SteamVR jetzt beenden? Laufende VR-Spiele verlieren die Brille.")) { await SteamVr.Stop(); AppLog.Info("SteamVR beendet."); } Refresh(); MainWindow.Instance?.RefreshStatus(); }, s as Button))));
        Add(Ui.Card("SteamVR", sv));
    }
}
