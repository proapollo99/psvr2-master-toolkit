using System.Text.Json.Nodes;

namespace FramePacer.Core;

/// <summary>Leitet aus einer Messung Hz und Aufloesung pro Spiel ab (gleiche Regeln wie die Konsolenversion).</summary>
public static class Optimizer
{
    public const int MinAppRes = 90;      // nie unter 90 % der globalen (Display-nativen) Aufloesung
    public const double Headroom = 0.85;  // 95 % der Frames sollen hoechstens 85 % des Budgets brauchen

    public sealed class Plan
    {
        public int Hz, Res, CurHz, CurRes;
        public bool HzIneffective;
        public List<string> Reasons = new(), Hints = new();
        public bool Changes => Res != CurRes || (Hz != CurHz && !HzIneffective);
    }

    static int Floor5(double x) => (int)(Math.Floor(x / 5) * 5);

    public static Plan Evaluate(MeasureResult m, JsonObject cfg)
    {
        var sv = VrConfig.Section(cfg, "steamvr");
        int globalHz = (int)(VrConfig.Num(sv, "preferredRefreshRate") ?? VrConfig.DefaultHz);
        int globalPct = (int)Math.Round(100 * (VrConfig.GlobalScale(cfg) ?? 1.0));
        var sec = m.AppKey == null ? null : VrConfig.Section(cfg, m.AppKey);
        int res = (int)(VrConfig.Num(sec, "resolutionScale") ?? 100);
        int hzSet = (int)(VrConfig.Num(sec, "preferredRefreshRate") ?? globalHz);
        int hzNow = m.DisplayHz >= 105 ? 120 : m.DisplayHz >= 80 ? 90 : hzSet;
        int cap = Math.Min(150, Floor5(100.0 / globalPct * 100));
        var p = new Plan { Hz = hzNow, Res = res, CurHz = hzSet, CurRes = res };
        if (hzSet != hzNow)
        {
            p.HzIneffective = true;
            p.Hints.Add($"Eingestellt waren {hzSet} Hz, die Brille lief aber mit {hzNow} Hz – die Bildrate pro Spiel greift hier nicht.");
        }
        double B90 = 1000.0 / 90, B120 = 1000.0 / 120, g = m.GpuP95, c = m.AppCpuAvg;

        switch (m.Limit)
        {
            case "OK":
                if (hzNow == 90 && g > 0 && g <= 0.80 * B120 && c <= 0.75 * B120) { p.Hz = 120; p.Reasons.Add($"Genug Reserve (GPU 95 % ≤ {g:F2} ms) für native 120 Hz."); }
                else if (g > 0)
                {
                    // Auch die seltenen Spitzen (99 %-Wert) muessen nach dem Hochdrehen noch ins Budget passen
                    double f = Math.Min(Headroom * (1000.0 / hzNow) / g, m.GpuP99 > 0 ? 0.92 * (1000.0 / hzNow) / (m.GpuP99 + m.CompGpuAvg) : 9);
                    int target = Math.Min(cap, Floor5(res * f));
                    if (f >= 1.15 && target >= res + 10) { p.Res = target; p.Reasons.Add($"Viel GPU-Reserve – Auflösung für mehr Schärfe von {res} auf {target} %."); }
                    else p.Reasons.Add("Läuft stabil mit passender Reserve – keine Änderung nötig.");
                }
                break;
            case "GPU":
                double B = 1000.0 / hzNow;
                if (hzNow == 120) { p.Hz = 90; B = B90; p.Reasons.Add($"GPU schafft 120 Hz nicht (95 % der Frames brauchen {g:F2} ms, Budget 8,3 ms) → native 90 Hz (11,1 ms)."); }
                if (g > Headroom * B)
                {
                    int target = Math.Max(Math.Min(res, MinAppRes), Floor5(res * Headroom * B / g));
                    if (target < res) { p.Res = target; p.Reasons.Add($"Auflösung von {res} auf {target} % (Untergrenze {MinAppRes} %)."); }
                    if (g * target / res > Headroom * B) p.Hints.Add("Reicht voraussichtlich nicht ganz: im Spiel Grafikdetails senken (Schatten, Spiegel, Kantenglättung) oder DLSS „Qualität“.");
                }
                break;
            case "CPU":
                if (hzNow == 120) { p.Hz = 90; p.Reasons.Add("CPU schafft 120 Hz nicht → native 90 Hz (Auflösung hilft bei CPU-Limit nicht)."); }
                p.Hints.Add("Im Spiel CPU-Last senken: weniger KI-Gegner, Rückspiegel, Sichtweite für Objekte, Physik/Partikel.");
                break;
            case "GPU-Spitzen":
            {
                // Die seltenen langen Frames (99 %-Wert) muessen ins Budget passen, nicht nur der Durchschnitt
                double Bn = 1000.0 / hzNow, peak = m.GpuP99 + m.CompGpuAvg;
                int target = Floor5(res * 0.90 * Bn / Math.Max(0.1, peak));
                if (target >= Math.Min(res, MinAppRes) && target < res)
                {
                    p.Res = target;
                    p.Reasons.Add($"GPU-Spitzen: 1 % der Frames braucht {peak:F2} ms (Budget {Bn:F2} ms). Auflösung für dieses Spiel von {res} auf {target} % – dann passen auch die Spitzen.");
                }
                else if (hzNow == 120)
                {
                    p.Hz = 90;
                    p.Reasons.Add($"GPU-Spitzen bis {peak:F2} ms passen nicht in 8,33 ms (120 Hz), ohne die Auflösung stark zu senken → native 90 Hz (11,1 ms Budget) – dann ist genug Luft und es bleibt scharf.");
                }
                else p.Reasons.Add("GPU-Spitzen trotz 90 Hz – Grafikdetails im Spiel senken.");
                p.Hints.Add("Alternative: im Spiel teure Effekte eine Stufe senken (Spiegel, Rauch/Bloom, Schatten, Kantenglättung) – das kappt meist genau die Spitzen.");
                p.Hints.Add("Geänderte Auflösung/Hz wirken erst nach einem Neustart des Spiels.");
                break;
            }
            case "CPU-Spitzen":
                p.Reasons.Add("Keine Änderung an Hz/Auflösung: die Aussetzer kommen von Hängern im Spiel selbst, nicht von der Grafikkarte.");
                p.Hints.Add("Ursachen meist: Mods/Plugins, Nachladen von Leveln/Songs, Overlays (Discord, Steam-Overlay, Aufnahme) oder Browser im Hintergrund. Spiel auf einer SSD installieren.");
                break;
            case "Szenenwechsel":
                p.Reasons.Add("Keine Änderung nötig: die Aussetzer ballen sich in wenigen Sekunden (Laden, Song-/Szenenwechsel) – beim eigentlichen Spielen läuft es flüssig.");
                break;
            case "Unklar":
                p.Reasons.Add("Keine Änderung: weder CPU noch GPU am Limit – Hz/Auflösung sind nicht die Ursache.");
                p.Hints.Add("Im Spiel prüfen: FPS-Begrenzer/VSync aus. Während der Fahrt / im Level messen, nicht im Menü.");
                break;
            default:
                p.Reasons.Add("Keine Änderung.");
                p.Hints.Add("Zu wenig Messdaten – mindestens 15 s am Stück spielen und erneut messen.");
                break;
        }
        if (m.NvThrottlePct >= 5) p.Hints.Add("Die GPU drosselt wegen Temperatur/Hardware – Luftstrom und Lüfterkurve prüfen.");
        if (m.NvVramTotal > 0 && m.NvVramMax >= 0.92 * m.NvVramTotal) p.Hints.Add("VRAM fast voll – Texturqualität im Spiel eine Stufe senken.");
        var bg = m.GpuNutzer.Where(u => u.GPU >= 2 && u.Name != m.Prozess && !MeasureResult.IsSystem(u.Name)).Select(u => u.Name).ToList();
        var dwm = m.GpuNutzer.FirstOrDefault(u => string.Equals(u.Name, "dwm", StringComparison.OrdinalIgnoreCase));
        if (dwm != null && dwm.GPU >= 5 && m.Limit is "GPU" or "GPU-Spitzen")
            p.Hints.Add($"Der Windows-Desktop (dwm) belegt {dwm.GPU:F1} % der Grafikkarte. Beim Spielen Fenster minimieren (auch diese App und die SteamVR-VR-Ansicht) – das schafft Luft für die Brille.");
        if (bg.Count > 0) p.Hints.Add("Hintergrund-Programme mit GPU-Last beim Spielen schließen: " + string.Join(", ", bg) + ".");
        return p;
    }

    /// <summary>Grundeinstellungen fuer "Optimal": Display-nativ, 120 Hz, Bildrate pro Spiel erlaubt.</summary>
    public static void ApplyBase(SteamVr.Hmd hmd)
    {
        int nat = hmd.NativePct();
        VrConfig.Update("optimal-grund", c =>
        {
            var sv = VrConfig.Section(c, "steamvr", true);
            sv["supersampleManualOverride"] = true;
            sv["supersampleScale"] = Math.Round(nat / 100.0, 2);
            sv["preferredRefreshRate"] = 120;
            sv["enablePerAppFPS"] = true;
        });
        AppLog.Ok($"Grundeinstellung: 120 Hz, Display-native Auflösung {nat} %, Bildrate pro Spiel erlaubt.");
    }

    public static void ApplyPlan(MeasureResult m, Plan p)
    {
        if (m.AppKey == null || !p.Changes) return;
        VrConfig.Update("optimal-spiel", c =>
        {
            int gHz = (int)(VrConfig.Num(VrConfig.Section(c, "steamvr"), "preferredRefreshRate") ?? VrConfig.DefaultHz);
            var s = VrConfig.Section(c, m.AppKey, true);
            s["resolutionScale"] = p.Res; s["framesToThrottle"] = 0; s["additionalFramesToPredict"] = 0;
            if (!p.HzIneffective) { if (p.Hz != gHz) s["preferredRefreshRate"] = p.Hz; else s.Remove("preferredRefreshRate"); }
        });
        AppLog.Ok($"{m.Prozess}: {(p.HzIneffective ? p.CurHz : p.Hz)} Hz, Auflösung {p.Res} % – wirkt nach dem nächsten Spielstart.");
    }
}
