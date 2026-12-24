using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace FramePacer.Core;

/// <summary>Spiele mit eingebautem, blickgesteuertem Foveated Rendering ueber OpenXR (XR_EXT_eye_gaze_interaction).
/// Nichts wird ins Spiel geladen – nur die Einstellungsdatei des Spiels wird gesetzt (Anti-Cheat-sicher).</summary>
public static class NativeFoveated
{
    public static string IRacingIni => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "iRacing", "rendererDX11OpenXR.ini");
    public static bool IRacingInstalled => File.Exists(IRacingIni);
    public static bool IRacingSimRunning
    {
        get
        {
            var all = Process.GetProcesses();
            try { return all.Any(p => { try { return p.ProcessName.StartsWith("iRacingSim", StringComparison.OrdinalIgnoreCase); } catch { return false; } }); }
            finally { foreach (var p in all) p.Dispose(); }
        }
    }

    public sealed record IRacingState(bool OpenXr, int VrMode, bool AllowEye, bool ShowEye)
    {
        public bool Optimal => OpenXr && VrMode == 2 && AllowEye;
    }

    static Encoding Latin1 => Encoding.Latin1;

    static string Get(string txt, string key) { var m = Regex.Match(txt, $@"(?m)^{key}=(\S*)"); return m.Success ? m.Groups[1].Value : null; }

    public static IRacingState ReadIRacing()
    {
        if (!IRacingInstalled) return null;
        var t = File.ReadAllText(IRacingIni, Latin1);
        return new IRacingState(Get(t, "OpenXREnabled") == "1", int.TryParse(Get(t, "VRMode"), out var v) ? v : 0, Get(t, "AllowEyeTracking") == "1", Get(t, "ShowEyeTracking") == "1");
    }

    /// <summary>Setzt Werte in rendererDX11OpenXR.ini (nur vorhandene Zeilen, Kommentare/Format bleiben). Sicherung vorher.</summary>
    public static void SetIRacing(Dictionary<string, string> values)
    {
        if (IRacingSimRunning) throw new InvalidOperationException("iRacing-Simulation läuft – bitte erst beenden (sie überschreibt die Datei beim Beenden).");
        var t = File.ReadAllText(IRacingIni, Latin1);
        var dir = Path.Combine(Paths.Backups, $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss-fff}_iracing-foveated");
        Directory.CreateDirectory(dir);
        File.Copy(IRacingIni, Path.Combine(dir, Path.GetFileName(IRacingIni)));
        foreach (var (k, v) in values)
        {
            var re = new Regex($@"(?m)^{k}=\S*");
            if (!re.IsMatch(t)) throw new InvalidOperationException($"Eintrag {k} nicht in der iRacing-Datei gefunden – iRacing einmal in VR starten.");
            t = re.Replace(t, $"{k}={v}", 1);
        }
        File.WriteAllText(IRacingIni, t, Latin1);
        AppLog.Ok("iRacing: " + string.Join(", ", values.Select(kv => $"{kv.Key}={kv.Value}")) + " (Sicherung: " + Path.GetFileName(dir) + ").");
    }
}
