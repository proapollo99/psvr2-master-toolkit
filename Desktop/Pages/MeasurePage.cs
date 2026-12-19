using System.Windows;
using System.Windows.Controls;
using FramePacer.App.Controls;
using FramePacer.Core;

namespace FramePacer.App.Pages;

/// <summary>Live-Messung mit Diagramm, Urteil, Vorschlag und "Optimal einstellen" (Grundeinstellung + Messung + Anpassung).</summary>
public sealed class MeasurePage : PageBase
{
    public override string Title => "Messung & Optimal";
    public override string Subtitle => "Echte Frame-Zeiten aus SteamVR messen – Hz und Auflösung pro Spiel automatisch anpassen";
    public override string Icon => "";

    readonly FrameChart _chart = new() { Height = 220, Margin = new Thickness(0, 4, 0, 0) };
    readonly TextBlock _status = new() { Text = "Bereit. Erst SteamVR und das Spiel starten, dann hier messen.", TextWrapping = TextWrapping.Wrap };
    int _secs = 60, _lead = 10;
    CancellationTokenSource _cts;
    MeasureResult _last;
    Optimizer.Plan _plan;
    bool _applied;

    public MeasurePage()
    {
        _status.Style = Ui.S("MutedText");
    }

    protected override void Build()
    {
        bool busy = _cts != null;
        var ctl = new StackPanel();
        var dur = Ui.Tune(15, 300, _secs, 5, v => $"{v:F0} s", v => _secs = (int)v, 60, false);
        var lead = Ui.Tune(0, 60, _lead, 1, v => $"{v:F0} s", v => _lead = (int)v, 5, false);
        dur.IsEnabled = lead.IsEnabled = !busy;
        ctl.Children.Add(Ui.Row("Messdauer", dur, "Während der Fahrt / im Level messen, nicht im Menü."));
        ctl.Children.Add(Ui.Row("Vorlauf", lead, "Zeit zum Brille-Aufsetzen, bevor die Messung beginnt."));
        if (busy)
            ctl.Children.Add(Ui.Buttons(Ui.Btn("Abbrechen", (_, _) => _cts?.Cancel())));
        else
            ctl.Children.Add(Ui.Buttons(
                Ui.Btn("Optimal einstellen", async (_, _) => await Start(true), true,
                    "Grundeinstellung (Display-nativ, 120 Hz, Bildrate pro Spiel) + Windows-Bremsen lösen + messen + Hz/Auflösung für dieses Spiel anpassen"),
                Ui.Btn("Nur messen", async (_, _) => await Start(false), false, "Misst und zeigt einen Vorschlag – ändert nichts")));
        ctl.Children.Add(new Border { Height = 10 });
        // Status und Diagramm bleiben ueber Neuaufbauten erhalten – vorher vom alten Panel loesen
        foreach (var keep in new FrameworkElement[] { _status, _chart })
            if (keep.Parent is Panel old) old.Children.Remove(keep);
        ctl.Children.Add(_status);
        ctl.Children.Add(_chart);
        ctl.Children.Add(new TextBlock { Text = "Linie: GPU-Zeit des Spiels je Frame · gestrichelt: Frame-Budget · rote Punkte: über Budget", Style = Ui.S("MutedText"), Margin = new Thickness(0, 4, 0, 0) });
        Add(Ui.Card("Live-Messung", ctl, "Liest nur SteamVR-Zähler und Treiberdaten – greift nicht ins Spiel ein (Anti-Cheat-sicher)."));

        if (_last != null) Add(ResultCard());
        Add(HistoryCard());
    }

    /// <summary>Messung von außen starten (z. B. Seite „Spiele“).</summary>
    public Task StartNow(bool optimal) => _cts == null ? Start(optimal) : Task.CompletedTask;

    async Task Start(bool optimal)
    {
        if (!SteamVr.Running)
        {
            AppLog.Warn("SteamVR läuft nicht – erst SteamVR und das Spiel starten.");
            MessageBox.Show("SteamVR läuft nicht. Bitte erst SteamVR und das Spiel starten.", "PSVR2 Master Toolkit", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _last = null; _plan = null; _applied = false; _chart.Clear();
        _cts = new CancellationTokenSource();
        Refresh();
        try
        {
            if (optimal)
            {
                _status.Text = "Schritt 1: Grundeinstellungen ...";
                var hmd = SteamVr.ReadHmd();
                await Task.Run(() => Optimizer.ApplyBase(hmd));
                if (!WindowsTweaks.AllOptimal) await Task.Run(WindowsTweaks.ApplyOptimal);
                else AppLog.Info("Windows-Einstellungen bereits optimal.");
            }
            var m = new Measurement();
            m.Status += t => Dispatcher.BeginInvoke(() => _status.Text = (optimal ? "Schritt 2: " : "") + t);
            m.FramesArrived += (f, b) => Dispatcher.BeginInvoke(() => _chart.Push(f, b));
            _last = await m.Run(_secs, _lead, 300, _cts.Token);
            _plan = Optimizer.Evaluate(_last, VrConfig.Read());
            AppLog.Add(LimitLevel(_last.Limit), $"Messung {_last.Prozess ?? "ohne Spiel"}: {Ui.N(_last.DisplayHz)} Hz, {Ui.N(_last.MissRate, 2)} % verpasst – {LimitText(_last.Limit)}");
            if (_last.SpielBeendet) AppLog.Warn("Das Spiel wurde während der Messung beendet – nur die Zeit davor ausgewertet.");
            if (optimal)
            {
                if (_last.AppKey == null) AppLog.Warn("Kein Spiel gemessen – keine Anpassung pro Spiel.");
                else if (_last.Limit is "zu kurz" or "unbekannt") AppLog.Warn("Zu wenig Messdaten – keine Anpassung. Bitte länger am Stück spielen und erneut messen.");
                else if (_plan.Changes) { await Task.Run(() => Optimizer.ApplyPlan(_last, _plan)); _applied = true; }
                else AppLog.Ok("Optimal: keine Änderung für dieses Spiel nötig.");
            }
            _status.Text = "Fertig.";
        }
        catch (OperationCanceledException) { AppLog.Info("Messung abgebrochen."); _status.Text = "Abgebrochen."; }
        catch (Exception ex)
        {
            AppLog.Bad(ex.Message); _status.Text = ex.Message;
            MessageBox.Show(ex.Message, "PSVR2 Master Toolkit", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _cts.Dispose(); _cts = null; Refresh(); }
    }

    static Level LimitLevel(string l) => l switch { "OK" => Level.Ok, "GPU" or "CPU" => Level.Bad, _ => Level.Warn };
    static string LimitText(string l) => MeasureResult.VerdictText(l);

    UIElement ResultCard()
    {
        var m = _last; var sp = new StackPanel();
        var tiles = new WrapPanel();
        tiles.Children.Add(Ui.Metric("Bildrate Brille", $"{Ui.N(m.DisplayHz)} Hz", $"Spiel liefert {Ui.N(m.AppFps)} FPS"));
        tiles.Children.Add(Ui.Metric("GPU-Zeit (95 %)", $"{Ui.N(m.GpuP95, 2)} ms", $"Budget {Ui.N(m.Budget, 2)} ms · typisch {Ui.N(m.GpuP50, 2)} · Spitzen {Ui.N(m.GpuP99, 2)} ms",
            m.GpuP95 >= 0.85 * m.Budget ? Level.Bad : Level.Ok));
        tiles.Children.Add(Ui.Metric("CPU-Zeit", $"{Ui.N(m.AppCpuAvg, 2)} ms", "im Schnitt je Frame", m.AppCpuAvg >= 0.85 * m.Budget ? Level.Bad : Level.Ok));
        tiles.Children.Add(Ui.Metric("Verpasste Frames", $"{Ui.N(m.MissRate, 2)} %", $"CPU {m.CpuMiss} · GPU {m.GpuMiss} · verworfen {m.Dropped}", m.MissRate < 1 ? Level.Ok : m.MissRate < 5 ? Level.Warn : Level.Bad));
        sp.Children.Add(tiles);
        sp.Children.Add(Ui.Status(LimitLevel(m.Limit), "Ergebnis: " + LimitText(m.Limit) + "."));
        if (m.MissExplain() is string why) sp.Children.Add(Ui.Status(Level.Info, why));
        if (m.MotionFrames > 0) sp.Children.Add(Ui.Status(Level.Warn, $"{m.MotionFrames} Frames mit Motion Smoothing (Zwischenbilder)."));
        if (m.NvClockMax > 0)
            sp.Children.Add(Ui.Status(Level.Info, $"NVIDIA: Last {m.NvUtil:F0} %, Takt {m.NvClock:F0}/{m.NvClockMax:F0} MHz, max {m.NvTempMax:F0} °C, Strom max {m.NvPowerMax:F0}/{m.NvPowerLimit:F0} W, VRAM {m.NvVramMax:F0}/{m.NvVramTotal:F0} MB, PCIe {m.Pcie}"));
        sp.Children.Add(Ui.Status(Level.Info, $"CPU: Schnitt {m.CpuAvg:F0} %, stärkster Kern {m.CpuMaxKern:F0} %"));
        if (m.GpuNutzer.Count > 0)
            sp.Children.Add(Ui.Status(Level.Info, "GPU-Nutzer: " + string.Join(" · ", m.GpuNutzer.Take(5).Select(u => $"{u.Name} {Ui.N(u.GPU)} %"))));

        if (_plan != null)
        {
            sp.Children.Add(new TextBlock { Text = "Empfehlung", Style = Ui.S("H2"), Margin = new Thickness(0, 14, 0, 8) });
            foreach (var r in _plan.Reasons) sp.Children.Add(Ui.Status(_plan.Changes ? Level.Warn : Level.Ok, r));
            foreach (var h in _plan.Hints) sp.Children.Add(Ui.Status(Level.Info, h));
            if (_applied) sp.Children.Add(Ui.Status(Level.Ok, $"Übernommen: {(_plan.HzIneffective ? _plan.CurHz : _plan.Hz)} Hz, Auflösung {_plan.Res} % – wirkt nach dem nächsten Spielstart."));
            else if (_plan.Changes && m.AppKey != null)
                sp.Children.Add(Ui.Buttons(Ui.Btn($"Vorschlag übernehmen ({(_plan.HzIneffective ? _plan.CurHz : _plan.Hz)} Hz, {_plan.Res} %)", async (s, _) =>
                    await Ui.Guard(async () => { await Task.Run(() => Optimizer.ApplyPlan(_last, _plan)); _applied = true; Refresh(); }, s as Button), true)));
        }
        return Ui.Card($"Ergebnis – {m.Prozess ?? "ohne Spiel"}", sp, $"{m.Messdauer:F0} s gemessen, {m.Frames} Frames · gespeichert in Messungen");
    }

    UIElement HistoryCard()
    {
        var sp = new StackPanel();
        var hist = Measurement.History().Take(10).ToList();
        if (hist.Count == 0) sp.Children.Add(Ui.Status(Level.Info, "Noch keine Messungen."));
        foreach (var h in hist)
        {
            DateTime.TryParse(h.Zeit, out var t);
            var name = h.AppKey != null ? SteamVr.DisplayName(h.AppKey) : (h.Prozess ?? "ohne Spiel");
            sp.Children.Add(Ui.Status(LimitLevel(h.Limit), $"{t:dd.MM. HH:mm}  {name} – {Ui.N(h.DisplayHz)} Hz, GPU-Zeit {Ui.N(h.GpuP95, 2)} ms (Spitzen {Ui.N(h.GpuP99, 2)}), {Ui.N(h.MissRate, 2)} % verpasst – {LimitText(h.Limit)}"));
        }
        return Ui.Card("Letzte Messungen", sp);
    }
}
