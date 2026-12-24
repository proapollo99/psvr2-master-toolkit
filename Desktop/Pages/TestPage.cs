using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using FramePacer.App.Controls;
using FramePacer.Core;

namespace FramePacer.App.Pages;

/// <summary>Gemeinsamer Rahmen von Gesamttest und Headset-Test: Start/Abbrechen, Anweisungen, Befunde, Urteil, Bericht.</summary>
public abstract class TestPage : PageBase
{
    // ---------------------------------------------------------------- Ergebnisse
    public enum Cat { Ok, Software, Hardware, Umgebung, Hinweis, NichtGeprueft }
    public sealed record Finding(Cat Cat, string Text, string Beleg = null, string Tun = null);

    protected sealed class Step
    {
        public string Name, Desc;
        public string State = "offen";   // offen, läuft, fertig, übersprungen
        public List<Finding> Findings = new();
    }

    static string Glyph(Step s) => s.State switch
    {
        "läuft" => "⏳",
        "übersprungen" => "⏭",
        "offen" => "○",
        _ => Worst(s.Findings) switch { Cat.Hardware => "🔧", Cat.Software => "⚙", Cat.Umgebung => "💡", _ => "✓" },
    };
    internal static Cat Worst(List<Finding> f) => f.Count == 0 ? Cat.Ok : f.Any(x => x.Cat == Cat.Hardware) ? Cat.Hardware : f.Any(x => x.Cat == Cat.Software) ? Cat.Software : f.Any(x => x.Cat == Cat.Umgebung) ? Cat.Umgebung : f.Any(x => x.Cat == Cat.NichtGeprueft) ? Cat.NichtGeprueft : Cat.Ok;
    internal static Level LevelOf(Cat c) => c switch { Cat.Ok => Level.Ok, Cat.Hardware => Level.Bad, Cat.Software => Level.Warn, Cat.Umgebung => Level.Warn, _ => Level.Info };
    internal static string CatText(Cat c) => c switch { Cat.Ok => "In Ordnung", Cat.Software => "Software/Einstellung", Cat.Hardware => "HARDWARE", Cat.Umgebung => "Umgebung", Cat.Hinweis => "Hinweis", _ => "Nicht geprüft" };

    internal static (Level, string) Overall(List<Finding> all)
    {
        var hw = all.Where(f => f.Cat == Cat.Hardware).ToList();
        var sw = all.Where(f => f.Cat == Cat.Software).ToList();
        var ng = all.Where(f => f.Cat == Cat.NichtGeprueft).ToList();
        if (hw.Count > 0) return (Level.Bad, $"HARDWARE-DEFEKT ERKANNT: {string.Join("; ", hw.Select(h => h.Text))}");
        if (sw.Count > 0) return (Level.Warn, $"Keine defekte Hardware gefunden. {sw.Count} Software-/Einstellungs-Punkt(e) – siehe unten, jeweils mit Lösung.");
        // "Kein Spiel lief" ist kein Mangel – nur echte Luecken (Brille nicht auf, Controller fehlt) zaehlen als offen
        var real = ng.Where(f => !f.Text.StartsWith("Kein Spiel läuft")).ToList();
        if (real.Count > 0) return (Level.Warn, $"Keine Defekte gefunden – aber {real.Count} Prüfung(en) konnten nicht laufen (siehe Liste).");
        if (ng.Count > 0) return (Level.Ok, "Alles in Ordnung – keine defekte Hardware, keine falschen Einstellungen. (Leistung nicht gemessen, weil kein Spiel lief.)");
        return (Level.Ok, "Alles in Ordnung – keine defekte Hardware, keine falschen Einstellungen.");
    }

    static List<string> Texts(Step f) => f.Findings.SelectMany(x => new[] { $"   {CatText(x.Cat)}: {x.Text}",
        x.Beleg != null ? $"      Beleg: {x.Beleg}" : null, x.Tun != null ? $"      Zu tun: {x.Tun}" : null }).Where(l => l != null).ToList();

    protected static double Avg(IEnumerable<double> v) { var l = v.Where(x => !double.IsNaN(x)).ToList(); return l.Count == 0 ? double.NaN : l.Average(); }
    protected static string Fmt(double v) => double.IsNaN(v) ? "–" : v.ToString("F2");

    protected List<Step> _steps;
    protected CancellationTokenSource _cts;
    bool _done;
    string _report;
    // Sprachansagen / Anweisungen in der Brille: gemeinsam fuer beide Tests, bleiben nach Neustart erhalten
    protected static bool _voice { get => AppSettings.Current.TestVoice; set { AppSettings.Current.TestVoice = value; AppSettings.Current.Save(); } }
    protected static bool _overlay { get => AppSettings.Current.TestOverlay; set { AppSettings.Current.TestOverlay = value; AppSettings.Current.Save(); } }
    protected readonly TextBlock _now = new() { FontSize = 22, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    protected readonly TextBlock _todo = new() { FontSize = 16, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    protected readonly TextBlock _state = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 8) };
    protected HeadsetOverlay _hud;

    protected abstract string Label { get; }          // Name des Tests
    protected abstract string FilePrefix { get; }     // Berichtsdatei
    protected abstract string[] Intro { get; }
    protected abstract string CardNote { get; }
    protected virtual string StartTip => null;
    protected virtual FrameworkElement[] Live => new FrameworkElement[] { _now, _todo, _state };
    protected virtual void Abort() => _cts?.Cancel();
    public override void OnSteamVrQuit() => Abort();
    protected virtual void AddBeforeSteps(bool busy) { }
    protected virtual void AddAfterSteps() { }
    protected virtual string Verdict(Level lvl, string text) => text;
    protected virtual string ReportFooter => null;
    protected abstract List<Step> NewSteps();
    protected virtual void Reset() { }
    protected virtual void Cleanup() { }
    protected abstract void RunCore(CancellationToken ct);

    protected override void Build()
    {
        bool busy = _cts != null;
        _steps ??= NewSteps();

        // ---- Start
        var start = new StackPanel();
        if (!busy)
        {
            foreach (var t in Intro) start.Children.Add(Ui.Status(Level.Info, t));
            start.Children.Add(Ui.Row("Sprachansagen", Ui.Switch(_voice ? "an" : "aus", _voice, v => { _voice = v; Refresh(); })));
            start.Children.Add(Ui.Row("Anweisungen in der Brille", Ui.Switch(_overlay ? "an" : "aus", _overlay, v => { _overlay = v; Refresh(); })));
            start.Children.Add(Ui.Buttons(Ui.Btn(Label + " starten", async (_, _) => await Run(), true, StartTip)));
        }
        else
        {
            var live = Live;
            Ui.Detach(live);
            foreach (var e in live) start.Children.Add(e);
            start.Children.Add(Ui.Buttons(Ui.Btn("Abbrechen", (_, _) => Abort())));
        }
        Add(Ui.Card(busy ? "Jetzt" : Label, start, busy ? null : CardNote));
        AddBeforeSteps(busy);

        // ---- Fortschritt / Befunde
        var list = new StackPanel();
        foreach (var s in _steps)
        {
            var lvl = s.State == "läuft" ? Level.Warn : s.State == "übersprungen" ? Level.Info : s.Findings.Count == 0 ? Level.Info : LevelOf(Worst(s.Findings));
            var head = $"{Glyph(s)}  {s.Name}" + (s.State == "offen" ? "  – " + s.Desc : s.State == "läuft" ? "  – läuft …" : "");
            list.Children.Add(new TextBlock { Text = head, Style = Ui.S("H2"), FontSize = 15, Margin = new Thickness(0, 8, 0, 4), Foreground = Ui.LevelBrush(lvl == Level.Info && s.State != "offen" ? Level.Ok : lvl) });
            foreach (var f in s.Findings)
            {
                list.Children.Add(Ui.Status(LevelOf(f.Cat), $"{CatText(f.Cat)}: {f.Text}"));
                if (f.Beleg != null) list.Children.Add(Ui.Status(Level.Info, "    Beleg: " + f.Beleg));
                if (f.Tun != null) list.Children.Add(Ui.Status(Level.Info, "    Zu tun: " + f.Tun));
            }
        }
        Add(Ui.Card("Prüfungen", list));
        AddAfterSteps();

        // ---- Gesamturteil
        if (_done && !busy)
        {
            var all = _steps.SelectMany(s => s.Findings).ToList();
            var sp = new StackPanel();
            var (lvl, text) = Overall(all);
            sp.Children.Add(new TextBlock { Text = Verdict(lvl, text), FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = Ui.LevelBrush(lvl), Margin = new Thickness(0, 0, 0, 10) });
            foreach (var c in new[] { Cat.Hardware, Cat.Software, Cat.Umgebung })
            {
                var fs = all.Where(f => f.Cat == c).ToList();
                if (fs.Count == 0) continue;
                sp.Children.Add(new TextBlock { Text = CatText(c), Style = Ui.S("H2"), Margin = new Thickness(0, 6, 0, 4) });
                foreach (var f in fs) sp.Children.Add(Ui.Status(LevelOf(c), f.Text + (f.Tun != null ? " → " + f.Tun : "")));
            }
            if (_report != null)
                sp.Children.Add(Ui.Buttons(Ui.Btn("Bericht öffnen", (_, _) => Process.Start(new ProcessStartInfo(_report) { UseShellExecute = true })),
                                           Ui.Btn("Ordner öffnen", (_, _) => Process.Start(new ProcessStartInfo(Path.GetDirectoryName(_report)) { UseShellExecute = true }))));
            Add(Ui.Card("Ergebnis", sp));
        }
    }

    protected void SetStep(int i, string state) => Dispatcher.Invoke(() => { _steps[i].State = state; Refresh(); });
    protected void AddF(int i, Finding f) => Dispatcher.Invoke(() => { _steps[i].Findings.Add(f); Refresh(); });

    async Task Run()
    {
        _steps = NewSteps(); _done = false; _report = null;
        Reset();
        _cts = new CancellationTokenSource();
        Refresh();
        var ct = _cts.Token;
        try { await Task.Run(() => RunCore(ct), ct); }
        catch (OperationCanceledException) { AppLog.Info(Label + " abgebrochen."); }
        catch (Exception ex) { AppLog.Bad(Label + ": " + ex.Message); MessageBox.Show(ex.Message, "PSVR2 Master Toolkit", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally
        {
            Cleanup();
            _hud?.Dispose(); _hud = null;
            _cts.Dispose(); _cts = null; _done = true;
            try { _report = WriteReport(); } catch (Exception ex) { AppLog.Warn("Bericht nicht gespeichert: " + ex.Message); }
            var (lvl, text) = Overall(_steps.SelectMany(s => s.Findings).ToList());
            AppLog.Add(lvl, Label + ": " + text);
            Refresh();
        }
    }

    string WriteReport()
    {
        var dir = Path.Combine(Paths.Root, "Berichte"); Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"{FilePrefix}_{DateTime.Now:yyyy-MM-dd_HH-mm}.txt");
        var sb = new StringBuilder();
        sb.AppendLine($"PSVR2 Master Toolkit – {Label} vom {DateTime.Now:dd.MM.yyyy HH:mm}");
        sb.AppendLine("© 2026 U.Meder – PSVR2 Master Toolkit");
        sb.AppendLine(new string('=', 60));
        sb.AppendLine(Overall(_steps.SelectMany(s => s.Findings).ToList()).Item2);
        sb.AppendLine();
        foreach (var s in _steps)
        {
            sb.AppendLine($"[{s.State}] {s.Name}");
            foreach (var l in Texts(s)) sb.AppendLine(l);
            sb.AppendLine();
        }
        if (ReportFooter != null) sb.AppendLine(ReportFooter);
        File.WriteAllText(file, sb.ToString(), Encoding.UTF8);
        return file;
    }
}
