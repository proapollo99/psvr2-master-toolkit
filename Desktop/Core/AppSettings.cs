using System.IO;
using System.Text.Json;

namespace FramePacer.Core;

/// <summary>Einstellungen der App selbst (PSVR2-Master-Toolkit.json im Programmordner, frueher PSVR2-Tools.json).</summary>
public sealed class AppSettings
{
    /// <summary>Toolkit-Waechter: Treiber laufend pruefen und bei Aenderung melden. Standard: aus (nur "Jetzt pruefen").</summary>
    public bool ToolkitGuardAuto { get; set; } = false;

    /// <summary>Mixed Reality: laufende OpenXR-Spiele automatisch freigeben (Anti-Cheat nie). Standard: aus.</summary>
    public bool MrAutoAllow { get; set; } = false;

    /// <summary>Tests (Gesamttest, Headset-Test): Sprachansagen und Anweisungen in der Brille.</summary>
    public bool TestVoice { get; set; } = true;
    public bool TestOverlay { get; set; } = true;

    /// <summary>Menü: auch „Erweiterte Einstellungen“ und „Experimentell“ zeigen.</summary>
    public bool ShowAdvanced { get; set; } = false;

    /// <summary>Spiele-Seite: selbst gewählte Programmdatei je SteamVR-Eintrag (falls nicht automatisch gefunden).</summary>
    public Dictionary<string, string> GameExes { get; set; } = new();

    static string File => Paths.SettingsFile;
    static AppSettings _current;
    public static AppSettings Current => _current ??= Load();

    static AppSettings Load()
    {
        try { if (System.IO.File.Exists(File)) return JsonSerializer.Deserialize<AppSettings>(System.IO.File.ReadAllText(File)) ?? new(); }
        catch { }
        return new();
    }

    public void Save()
    {
        try
        {
            // Atomar: nie eine leere/halbe Einstellungsdatei hinterlassen
            var tmp = File + ".tmp";
            System.IO.File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            System.IO.File.Move(tmp, File, true);
        }
        catch (Exception ex) { AppLog.Warn("Einstellungen nicht gespeichert: " + ex.Message); }
    }
}
