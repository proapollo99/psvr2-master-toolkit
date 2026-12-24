using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using FramePacer.App.Controls;
using FramePacer.Core;

namespace FramePacer.App.Pages;

/// <summary>Einstellungen pro Spiel: Bildrate, Auflösungsfaktor, Motion Smoothing – plus letzte Messung.</summary>
public sealed class GamesPage : PageBase
{
    public override string Title => "Spiele";
    public override string Subtitle => "Eigene Bildrate, Auflösung und Motion Smoothing pro Spiel – wirkt beim nächsten Spielstart";
    public override string Icon => "";

    bool _showAll;
    readonly Dictionary<string, Task<(string Dir, Foveated.GameApi Api, List<string> AntiCheat)>> _api = new();
    static readonly string[] OwnKeys = { "preferredRefreshRate", "resolutionScale", "motionSmoothingOverride", "framesToThrottle", "additionalFramesToPredict", HeadDot.GameKey };

    void Set(string key, string reason, Action<JsonObject> mutate) => _ = Ui.Guard(async () =>
    {
        await Task.Run(() => VrConfig.Update(reason, c => mutate(VrConfig.Section(c, key, true))));
        Refresh();
    });

    protected override void Build()
    {
        var cfg = VrConfig.Read();
        var sv = VrConfig.Section(cfg, "steamvr");
        int gHz = (int)(VrConfig.Num(sv, "preferredRefreshRate") ?? VrConfig.DefaultHz);
        int gPct = (int)Math.Round(100 * (VrConfig.GlobalScale(cfg) ?? 1.0));
        bool perApp = VrConfig.Bool(sv, "enablePerAppFPS") == true;
        var hist = Measurement.History();

        var games = cfg.Where(kv => VrConfig.IsGameKey(kv.Key) && kv.Value is JsonObject { Count: > 0 })
            .Select(kv => (key: kv.Key, sec: (JsonObject)kv.Value, name: SteamVr.DisplayName(kv.Key)))
            .Select(g => (g.key, g.sec, g.name, last: hist.FirstOrDefault(h => h.AppKey == g.key),
                installed: !g.name.Contains("(nicht installiert)"), own: OwnKeys.Any(k => g.sec.ContainsKey(k))))
            .OrderByDescending(g => g.last != null).ThenByDescending(g => g.own).ThenBy(g => g.name, StringComparer.CurrentCultureIgnoreCase).ToList();

        var head = new StackPanel();
        head.Children.Add(Ui.Status(Level.Info, $"Global: {gHz} Hz, Auflösung {gPct} %. Der Faktor eines Spiels wird mit der globalen Auflösung multipliziert (100 % = global)."));
        if (!perApp) head.Children.Add(Ui.Status(Level.Warn, "„Bildrate pro Spiel“ ist global aus – eine eigene Hz-Einstellung wird ignoriert. Unter „SteamVR & Brille“ einschalten."));
        head.Children.Add(Ui.Status(Level.Info, "Spiele erscheinen hier, sobald sie einmal in VR gestartet wurden. Tipp: „Messung & Optimal“ setzt die Werte automatisch."));
        head.Children.Add(Ui.Buttons(Ui.Switch("auch Testprogramme und nicht installierte Spiele zeigen", _showAll, on => { _showAll = on; Refresh(); })));
        Add(Ui.Card("Spiele in SteamVR", head));

        int shown = 0;
        foreach (var g in games)
        {
            if (!_showAll && (!g.installed || (g.last == null && !g.own && g.key.StartsWith("system.generated.")))) continue;
            shown++;
            Add(GameCard(g.key, g.sec, g.name, g.last, gHz, gPct, perApp));
        }
        if (shown == 0) Add(Ui.Card("Keine Spiele", Ui.Status(Level.Info, "Noch kein Spiel mit eigenen Einstellungen oder Messung. Schalter oben zeigt alle Einträge.")));
    }

    /// <summary>Erkennt OpenVR/OpenXR im Spielordner und bietet Foveated Rendering pro Spiel als Schalter an.</summary>
    UIElement FoveatedRow(string key)
    {
        if (!_api.TryGetValue(key, out var scan))
        {
            // Ordner-Suche nur einmal und ohne die Oberfläche anzuhalten; Steam-Daten vorher im Oberflächen-Thread lesen
            var m = System.Text.RegularExpressions.Regex.Match(key, @"^steam\.app\.(\d+)$");
            var steamDir = m.Success ? SteamVr.InstallDir(m.Groups[1].Value) : null;
            var all = SteamVr.InstallDirs();
            AppSettings.Current.GameExes.TryGetValue(key, out var chosen);
            _api[key] = scan = Task.Run(() => Scan(key, steamDir, all, chosen));
            scan.ContinueWith(_ => Dispatcher.BeginInvoke(Refresh), TaskScheduler.Default);
        }
        if (!scan.IsCompleted) return Ui.Row("Foveated Rendering", Muted("wird geprüft …"));
        if (scan.IsFaulted) return Ui.Row("Foveated Rendering", Muted("Spielordner nicht lesbar"));
        var (dir, api, antiCheat) = scan.Result;
        if (dir == null || !api.Known)
        {
            var row = new StackPanel();
            row.Children.Add(Muted(dir == null ? "Spiel nicht gefunden" : "weder OpenVR noch OpenXR erkannt"));
            row.Children.Add(Ui.Buttons(Ui.Btn("Programm wählen …", (_, _) => ChooseExe(key))));
            return Ui.Row("Foveated Rendering", row);
        }
        bool on = Foveated.IsOnForGame(api);
        if (!on && antiCheat.Count > 0) return Ui.Row("Foveated Rendering", Muted($"gesperrt – Anti-Cheat ({antiCheat[0]}), sonst droht eine Kontosperre"));
        return Ui.Row("Foveated Rendering", Ui.Switch(on ? "an" : "aus", on, v => _ = Ui.Guard(async () =>
        {
            try { await Task.Run(() => Foveated.SetForGame(dir, api, v)); }
            finally { Refresh(); }
        })), $"Erkannt: {api.Text} · {dir}. Wirkt beim nächsten Spielstart; bei Anti-Cheat wird abgelehnt.");
    }

    static TextBlock Muted(string text) => new() { Text = text, Style = Ui.S("MutedText") };

    static (string Dir, Foveated.GameApi Api, List<string> AntiCheat) Scan(string key, string steamDir, List<string> steamDirs, string chosen)
    {
        var parsed = GameLocator.ParseKey(key);
        var exe = chosen != null && System.IO.File.Exists(chosen) ? chosen
                : parsed is { } p ? GameLocator.Find(p.Exe, steamDirs) : null;
        var dir = exe != null ? GameLocator.GameDir(exe) : steamDir;
        var api = Foveated.Detect(dir);
        if (exe != null) api = api with { Exe = exe, OpenXr = api.OpenXr || parsed is { OpenXr: true } };
        return (dir, api, dir == null ? new() : Foveated.FindAntiCheat(dir));
    }

    void ChooseExe(string key)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Programmdatei des Spiels wählen", Filter = "Programme (*.exe)|*.exe" };
        if (dlg.ShowDialog() != true) return;
        AppSettings.Current.GameExes[key] = dlg.FileName;
        AppSettings.Current.Save();
        _api.Remove(key);
        Refresh();
    }

    UIElement GameCard(string key, JsonObject s, string name, MeasureResult last, int gHz, int gPct, bool perApp)
    {
        int hz = (int)(VrConfig.Num(s, "preferredRefreshRate") ?? 0);
        int res = (int)(VrConfig.Num(s, "resolutionScale") ?? 100);
        int sm = (int)(VrConfig.Num(s, "motionSmoothingOverride") ?? 0);
        var sp = new StackPanel();

        sp.Children.Add(Ui.Row("Bildrate", Ui.Segments("hz" + key, new (string, object)[] { ($"Global ({gHz} Hz)", 0), ("90 Hz", 90), ("120 Hz", 120) }, hz, v =>
            Set(key, $"spiel-hz-{v}", x => { if ((int)v == 0) x.Remove("preferredRefreshRate"); else x["preferredRefreshRate"] = (int)v; })),
            perApp ? null : "Wirkt erst, wenn „Bildrate pro Spiel“ global erlaubt ist."));

        sp.Children.Add(Ui.Row("Auflösungsfaktor", Ui.Tune(30, 200, res, 1, v => $"{v:F0} % (eff. {Math.Round(gPct * v / 100.0)} %)", v =>
            Set(key, $"spiel-aufl-{(int)v}", x => x["resolutionScale"] = (int)v), 100),
            $"Effektiv {Math.Round(gPct * res / 100.0)} % von SteamVR 100 %."));

        sp.Children.Add(Ui.Row("Motion Smoothing", Ui.Segments("ms" + key, new (string, object)[] { ("wie global", 0), ("aus", 2), ("an", 1) }, sm == 3 ? 1 : sm, v =>
            Set(key, $"spiel-ms-{v}", x => { if ((int)v == 0) x.Remove("motionSmoothingOverride"); else x["motionSmoothingOverride"] = (int)v; }))));

        sp.Children.Add(FoveatedRow(key));
        bool blick = VrConfig.Bool(s, HeadDot.GameKey) == true;
        sp.Children.Add(Ui.Row("Blick & Lidschlag im Spiel", Ui.Switch(blick ? "an" : "aus", blick, v =>
            Set(key, "spiel-blick", x => { if (v) x[HeadDot.GameKey] = true; else x.Remove(HeadDot.GameKey); })),
            "Aus: In diesem Spiel kein Blinzeln, kein Verweil-Klick (der Punkt bleibt sichtbar); nur viermal blinzeln öffnet das SteamVR-Menü. Wirkt sofort."));
        if (last != null)
        {
            DateTime.TryParse(last.Zeit, out var t);
            var lvl = last.Limit == "OK" ? Level.Ok : last.Limit is "GPU" or "CPU" ? Level.Bad : Level.Warn;
            sp.Children.Add(Ui.Status(lvl, $"Letzte Messung {t:dd.MM. HH:mm}: {Ui.N(last.DisplayHz)} Hz, GPU-Zeit {Ui.N(last.GpuP95, 2)} ms, Spitzen {Ui.N(last.GpuP99, 2)} ms (Budget {Ui.N(last.Budget, 2)} ms), {Ui.N(last.MissRate, 2)} % verpasst – {MeasureResult.VerdictText(last.Limit)}"));
        }
        var btns = new List<UIElement>
        {
            Ui.Btn("Jetzt messen", (_, _) =>
            {
                if (!SteamVr.Running) { MessageBox.Show($"SteamVR läuft nicht. Erst SteamVR und „{name}“ starten, dann messen.", "PSVR2 Master Toolkit", MessageBoxButton.OK, MessageBoxImage.Information); return; }
                MainWindow.Instance.Go<MeasurePage>();
                _ = MainWindow.Instance.Page<MeasurePage>().StartNow(false);
            }, false, "Misst das gerade laufende VR-Spiel (Dauer/Vorlauf auf der Seite „Messung“) – prüft die neuen Einstellungen, ändert nichts")
        };
        if (OwnKeys.Any(s.ContainsKey))
            btns.Add(Ui.Btn("Auf global zurücksetzen", (_, _) =>
            {
                if (Ui.Confirm($"Eigene Einstellungen für „{name}“ entfernen? Das Spiel nutzt dann die globalen Werte."))
                    Set(key, "spiel-reset", x => { foreach (var k in OwnKeys) x.Remove(k); });
            }));
        btns.Add(Ui.Btn("Aus der Liste entfernen", (_, _) =>
        {
            if (!Ui.Confirm($"„{name}“ aus der Liste entfernen? Gelöscht werden nur die SteamVR-Einstellungen dieses Eintrags (vorher gesichert). Am Spiel auf der Festplatte ändert sich nichts.")) return;
            if (AppSettings.Current.GameExes.Remove(key)) AppSettings.Current.Save();
            // Abschnitt leeren statt loeschen: nur einzelne Werte lassen sich auch an ein laufendes SteamVR uebergeben
            Set(key, "spiel-entfernen", x => x.Clear());
        }, false, "Löscht nur diese Zeile, nie etwas auf der Festplatte"));
        sp.Children.Add(Ui.Buttons(btns.ToArray()));
        return Ui.Card(name, sp, key);
    }
}
