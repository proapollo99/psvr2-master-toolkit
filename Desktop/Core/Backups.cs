using System.IO;
using System.Text.Json;

namespace FramePacer.Core;

public sealed record BackupInfo(string Folder, DateTime Time, string Reason, bool HasVr, bool HasWindows, bool HasIRacing = false, bool HasSony = false, bool HasChaperone = false)
{
    public bool CanRestore => HasVr || HasWindows || HasIRacing || HasSony || HasChaperone;
    public string TimeText => Time.ToString("dd.MM.yyyy HH:mm:ss");
    public string Content => string.Join(" + ", new[] { HasVr ? "SteamVR" : null, HasWindows ? "Windows" : null, HasIRacing ? "iRacing" : null, HasSony ? "PS VR2-App" : null, HasChaperone ? "Raum-Ausrichtung" : null }.Where(x => x != null));
}

/// <summary>Sicherungen im selben Format wie die Konsolenversion (Ordner Backups\Zeit_Grund).</summary>
public static class Backups
{
    public static string Create(string reason)
    {
        Directory.CreateDirectory(Paths.Backups);
        var dir = Path.Combine(Paths.Backups, $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss-fff}_{reason}");
        Directory.CreateDirectory(dir);
        if (File.Exists(SteamVr.SettingsFile))
        {
            // Nur gueltigen Inhalt sichern: SteamVR kann die Datei gerade schreiben (kurz leer/abgeschnitten).
            // Eine leere Sicherung wuerde beim Zurueckspielen SteamVRs Einstellungen loeschen.
            var text = VrConfig.ReadSettingsText(out var err);
            if (text != null) File.WriteAllText(Path.Combine(dir, "steamvr.vrsettings"), text);
            else AppLog.Warn("Sicherung ohne SteamVR-Einstellungen (Datei gerade nicht lesbar: " + err + ").");
        }
        File.WriteAllText(Path.Combine(dir, "windows.json"), JsonSerializer.Serialize(WindowsTweaks.Snapshot(), new JsonSerializerOptions { WriteIndented = true }));
        AppLog.Info("Sicherung angelegt: " + Path.GetFileName(dir));
        return dir;
    }

    public static List<BackupInfo> List()
    {
        if (!Directory.Exists(Paths.Backups)) return new();
        return Directory.GetDirectories(Paths.Backups).Select(d =>
        {
            var name = Path.GetFileName(d);
            var parts = name.Split('_', 3);
            DateTime t = Directory.GetCreationTime(d);
            if (parts.Length >= 2 && DateTime.TryParseExact(parts[0] + "_" + parts[1], new[] { "yyyy-MM-dd_HH-mm-ss-fff", "yyyy-MM-dd_HH-mm-ss" },
                null, System.Globalization.DateTimeStyles.None, out var p)) t = p;
            var reason = parts.Length == 3 ? parts[2] : name;
            return new BackupInfo(d, t, reason, ValidFile(Path.Combine(d, "steamvr.vrsettings")), ValidFile(Path.Combine(d, "windows.json")), ValidFile(Path.Combine(d, "rendererDX11OpenXR.ini")), ValidFile(Path.Combine(d, "config.ini")), ValidFile(Path.Combine(d, ChaperoneName)));
        }).OrderByDescending(b => b.Time).ToList();
    }

    /// <summary>Spielt eine Sicherung zurueck. Vorher wird alles geprueft (nichts halb zurueckspielen), SteamVR sicher beendet
    /// (es ueberschreibt die Dateien sonst beim Beenden) und jede Datei, die ueberschrieben wird, in "vor-wiederherstellung" gesichert.</summary>
    public static async Task Restore(BackupInfo b)
    {
        // ---- 1. Alles pruefen, bevor irgendetwas geaendert wird
        if (!b.CanRestore) throw new InvalidOperationException("Diese Sicherung enthält nichts, was sich zurückspielen lässt.");
        if (b.HasIRacing && NativeFoveated.IRacingSimRunning) throw new InvalidOperationException("iRacing-Simulation läuft – bitte erst beenden.");
        WindowsTweaks.State w = null;
        if (b.HasWindows)
            w = JsonSerializer.Deserialize<WindowsTweaks.State>(File.ReadAllText(Path.Combine(b.Folder, "windows.json")))
                ?? throw new InvalidOperationException("Windows-Sicherung ist leer oder beschädigt.");
        if (b.HasVr && VrConfig.ReadSettingsText(out _, Path.Combine(b.Folder, "steamvr.vrsettings")) == null)
            throw new InvalidOperationException("SteamVR-Sicherung ist beschädigt (kein gültiges JSON).");

        // ---- 2. SteamVR beenden – und pruefen, dass es wirklich aus ist
        if ((b.HasVr || b.HasChaperone || b.HasSony) && SteamVr.Running)
        {
            AppLog.Info("SteamVR wird für die Wiederherstellung beendet ...");
            await SteamVr.Stop();
            if (SteamVr.Running) throw new InvalidOperationException("SteamVR ließ sich nicht beenden – Wiederherstellung abgebrochen, nichts geändert.");
        }

        // ---- 3. Aktuellen Stand jeder betroffenen Datei sichern (erst jetzt: SteamVR hat beim Beenden fertig geschrieben)
        var pre = Path.Combine(Paths.Backups, $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss-fff}_vor-wiederherstellung");
        Directory.CreateDirectory(pre);
        void Save(string src, string name) { if (File.Exists(src)) File.Copy(src, Path.Combine(pre, name), true); }
        if (b.HasVr) Save(SteamVr.SettingsFile, "steamvr.vrsettings");
        if (b.HasChaperone) Save(Recenter.ChaperoneFile, ChaperoneName);
        if (b.HasIRacing) Save(NativeFoveated.IRacingIni, "rendererDX11OpenXR.ini");
        if (b.HasSony) Save(SonyConfig.File, "config.ini");
        if (b.HasWindows) File.WriteAllText(Path.Combine(pre, "windows.json"), JsonSerializer.Serialize(WindowsTweaks.Snapshot(), new JsonSerializerOptions { WriteIndented = true }));
        AppLog.Info("Aktueller Stand gesichert: " + Path.GetFileName(pre));

        // ---- 4. Zurueckspielen
        if (b.HasChaperone)
        {
            var target = Recenter.ChaperoneFile;
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.Copy(Path.Combine(b.Folder, ChaperoneName), target, true);
            AppLog.Ok("Raum-Ausrichtung wiederhergestellt (wirkt beim nächsten SteamVR-Start).");
        }
        if (b.HasVr)
        {
            File.Copy(Path.Combine(b.Folder, "steamvr.vrsettings"), SteamVr.SettingsFile, true);
            AppLog.Ok("SteamVR-Einstellungen wiederhergestellt.");
        }
        if (w != null)
        {
            WindowsTweaks.Restore(w);
            AppLog.Ok("Windows-Einstellungen wiederhergestellt.");
        }
        if (b.HasIRacing)
        {
            File.Copy(Path.Combine(b.Folder, "rendererDX11OpenXR.ini"), NativeFoveated.IRacingIni, true);
            AppLog.Ok("iRacing-VR-Einstellungen wiederhergestellt.");
        }
        if (b.HasSony)
        {
            File.Copy(Path.Combine(b.Folder, "config.ini"), SonyConfig.File, true);
            AppLog.Ok("Einstellungen der PS VR2-App wiederhergestellt (wirken nach SteamVR-Neustart).");
        }
    }

    public const string ChaperoneName = "chaperone_info.vrchap";

    /// <summary>Datei vorhanden und nicht leer (leere Sicherungen sind nicht zurueckspielbar).</summary>
    static bool ValidFile(string f) { try { var i = new FileInfo(f); return i.Exists && i.Length > 0; } catch { return false; } }

    // Aufbewahrung: Ausrichtungs-Sicherungen entstehen bei jedem Tastendruck – davon reichen die neuesten.
    public const int KeepAusrichtung = 20;
    public const int KeepOther = 150;

    /// <summary>Raeumt alte Sicherungen auf: von "ausrichtung" bleiben die neuesten 20, von allen anderen die neuesten 150.
    /// Sicherungen des Treibers (Toolkit) werden nie geloescht. Gibt die Zahl geloeschter Ordner zurueck.</summary>
    public static int Prune()
    {
        int removed = 0;
        try
        {
            var all = List();
            // Nie geloescht: Treiber-Sicherungen und die aelteste SteamVR-Sicherung (Stand vor der ersten Aenderung durch die App)
            var oldestVr = all.LastOrDefault(b => b.HasVr);
            bool Protected(BackupInfo b) => b == oldestVr || b.Reason.Contains("toolkit", StringComparison.OrdinalIgnoreCase);
            var align = all.Where(b => b.Reason == "ausrichtung" && !Protected(b)).Skip(KeepAusrichtung);
            var other = all.Where(b => b.Reason != "ausrichtung" && !Protected(b)).Skip(KeepOther);
            foreach (var b in align.Concat(other))
            {
                // Nur Ordner direkt im Sicherungsordner loeschen (Schutz vor falschen Pfaden)
                if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(b.Folder)), Path.GetFullPath(Paths.Backups), StringComparison.OrdinalIgnoreCase)) continue;
                try { Directory.Delete(b.Folder, true); removed++; } catch { }
            }
            if (removed > 0) AppLog.Info($"{removed} alte Sicherung(en) aufgeräumt.");
        }
        catch (Exception ex) { AppLog.Warn("Sicherungen aufräumen: " + ex.Message); }
        return removed;
    }
}
