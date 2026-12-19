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
    readonly Dictionary<string, Foveated.GameApi> _api = new();
    static readonly string[] OwnKeys = { "preferredRefreshRate", "resolutionScale", "motionSmoothingOverride", "framesToThrottle", "additionalFramesToPredict" };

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

        var games = cfg.Where(kv => VrConfig.IsGameKey(kv.Key) && kv.Value is JsonObject)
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
        var m = System.Text.RegularExpressions.Regex.Match(key, @"^steam\.app\.(\d+)$");
        var dir = m.Success ? SteamVr.InstallDir(m.Groups[1].Value) : null;
        if (dir == null) return Ui.Row("Foveated Rendering", new TextBlock { Text = "Spielordner unbekannt", Style = Ui.S("MutedText") });
        if (!_api.TryGetValue(key, out var api)) _api[key] = api = Foveated.Detect(dir);   // Ordner-Scan nur einmal pro Seite
        if (!api.Known) return Ui.Row("Foveated Rendering", new TextBlock { Text = "weder OpenVR noch OpenXR erkannt", Style = Ui.S("MutedText") });
        bool on = Foveated.IsOnForGame(dir, api);
        return Ui.Row("Foveated Rendering", Ui.Switch(on ? "an" : "aus", on, v => _ = Ui.Guard(async () =>
        {
            try { await Task.Run(() => Foveated.SetForGame(dir, api, v)); }
            finally { Refresh(); }
        })), $"Erkannt: {api.Text}. Wirkt beim nächsten Spielstart; bei Anti-Cheat wird abgelehnt.");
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
        if (last != null)
        {
            DateTime.TryParse(last.Zeit, out var t);
            var lvl = last.Limit == "OK" ? Level.Ok : last.Limit is "GPU" or "CPU" ? Level.Bad : Level.Warn;
            sp.Children.Add(Ui.Status(lvl, $"Letzte Messung {t:dd.MM. HH:mm}: {Ui.N(last.DisplayHz)} Hz, GPU-Zeit {Ui.N(last.GpuP95, 2)} ms, Spitzen {Ui.N(last.GpuP99, 2)} ms (Budget {Ui.N(last.Budget, 2)} ms), {Ui.N(last.MissRate, 2)} % verpasst – {MeasureResult.VerdictText(last.Limit)}"));
        }
        if (OwnKeys.Any(s.ContainsKey))
            sp.Children.Add(Ui.Buttons(Ui.Btn("Auf global zurücksetzen", (_, _) =>
            {
                if (Ui.Confirm($"Eigene Einstellungen für „{name}“ entfernen? Das Spiel nutzt dann die globalen Werte."))
                    Set(key, "spiel-reset", x => { foreach (var k in OwnKeys) x.Remove(k); });
            })));
        return Ui.Card(name, sp, key);
    }
}
