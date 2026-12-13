using System.Windows;
using System.Windows.Controls;
using FramePacer.App.Controls;
using FramePacer.Core;

namespace FramePacer.App.Pages;

/// <summary>Übersicht: aktueller Zustand, Hardware, Empfehlungen.</summary>
public sealed class OverviewPage : PageBase
{
    public override string Title => "Übersicht";
    public override string Subtitle => "Aktueller Zustand von SteamVR, Brille und PC";
    public override string Icon => "";

    protected override void Build()
    {
        var cfg = VrConfig.Read();
        var sv = VrConfig.Section(cfg, "steamvr");
        var hmd = SteamVr.ReadHmd();
        int hz = (int)(VrConfig.Num(sv, "preferredRefreshRate") ?? VrConfig.DefaultHz);
        var gs = VrConfig.GlobalScale(cfg);
        int nat = hmd.NativePct();
        bool ms = VrConfig.Bool(sv, "motionSmoothing") != false;
        bool run = SteamVr.Running, broken = run && SteamVr.NamespaceBroken;

        var tiles = new WrapPanel();
        tiles.Children.Add(Ui.Metric("Bildrate", hz > 0 ? $"{hz} Hz" : "Standard", hz > 0 ? $"Budget {Ui.N(1000.0 / hz)} ms pro Bild" : ""));
        int pct = gs.HasValue ? (int)Math.Round(gs.Value * 100) : 0;
        tiles.Children.Add(Ui.Metric("Auflösung", gs.HasValue ? $"{pct} %" : "automatisch",
            gs.HasValue ? $"{hmd.EyeRes(gs.Value)} pro Auge · nativ {nat} %" : "SteamVR wählt selbst",
            !gs.HasValue || Math.Abs(pct - nat) > 5 ? Level.Warn : Level.Ok));
        tiles.Children.Add(Ui.Metric("Motion Smoothing", ms ? "AN" : "AUS", ms ? "Zwischenbilder möglich" : "nur echte Frames"));
        tiles.Children.Add(Ui.Metric("SteamVR", broken ? "hängt" : run ? "läuft" : "beendet",
            broken ? "unter System neu starten" : run ? "Änderungen live" : "Änderungen in Datei",
            broken ? Level.Bad : run ? Level.Ok : Level.Info));
        Add(tiles);

        var hw = new StackPanel();
        var cpu = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", "") as string;
        hw.Children.Add(Ui.Status(Level.Info, "CPU: " + cpu?.Trim()));
        hw.Children.Add(Ui.Status(Level.Info, Nvml.Available ? $"GPU: {Nvml.Name} (Treiber {Nvml.Driver})" : "GPU: NVIDIA-Daten nicht verfügbar"));
        hw.Children.Add(Ui.Status(Level.Info, $"Brille: {hmd.PanelW}×{hmd.PanelH} pro Auge bei {Ui.N(hmd.Hz, 2)} Hz · SteamVR 100 % = {hmd.RecW}×{hmd.RecH} ({hmd.Source})"));
        Add(Ui.Card("Hardware", hw));

        var rec = new StackPanel();
        if (ms) rec.Children.Add(Ui.Status(Level.Warn, "Motion Smoothing ist an – verpasste Frames werden durch berechnete Zwischenbilder ersetzt."));
        if (!gs.HasValue || Math.Abs(pct - nat) > 5) rec.Children.Add(Ui.Status(Level.Warn, $"Auflösung ist nicht Display-nativ ({nat} %)."));
        if (!WindowsTweaks.AllOptimal) rec.Children.Add(Ui.Status(Level.Warn, "Windows-Bremsen aktiv (Game DVR, USB-Energiesparen oder Spielmodus)."));
        var tks = AppSettings.Current.ToolkitGuardAuto ? ToolkitGuard.Check() : null;
        if (tks != null && tks.Level is Level.Bad or Level.Warn) rec.Children.Add(Ui.Status(tks.Level, tks.Text + (tks.CanReinstall ? " → System → „Eigenbau wieder einsetzen“." : "")));
        if (broken) rec.Children.Add(Ui.Status(Level.Bad, "SteamVR-Verbindungsdienst ausgefallen – neue Spiele bekommen keine Verbindung."));
        if (rec.Children.Count == 0) rec.Children.Add(Ui.Status(Level.Ok, "Alles optimal eingestellt."));
        rec.Children.Add(Ui.Buttons(
            Ui.Btn("Gesamttest …", (_, _) => MainWindow.Instance.Go<AllInOnePage>(), true, "Alle Prüfungen nacheinander – zeigt eindeutig, ob etwas defekt ist"),
            Ui.Btn("Optimal einstellen …", (_, _) => MainWindow.Instance.Go<MeasurePage>(), false, "Zur Messung: Grundeinstellung + Messung + Anpassung pro Spiel"),
            Ui.Btn("Spiele", (_, _) => MainWindow.Instance.Go<GamesPage>()),
            Ui.Btn("Foveated Rendering", (_, _) => MainWindow.Instance.Go<FoveatedPage>())));
        Add(Ui.Card("Empfehlungen", rec));
    }
}
