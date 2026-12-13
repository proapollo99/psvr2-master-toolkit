using System.IO;
using System.Text;

namespace FramePacer.Core;

/// <summary>Sonys eigene Einstellungen der PS VR2-App (%LOCALAPPDATA%\Sony\PlayStation VR2\config.ini) –
/// dieselben Werte wie im Menü „PS VR2-Einstellungen“ in SteamVR. Vor jeder Änderung wird gesichert.</summary>
public static class SonyConfig
{
    public static string File => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sony", "PlayStation VR2", "config.ini");

    /// <summary>Controller-Vibration: 0 Aus, 1 Schwach, 2 Mittel, 3 Stark (Standard).</summary>
    public static int VibrationStrength => Get("Controller", "VibrationStrength", 3);

    public static int Get(string section, string key, int def)
    {
        try
        {
            if (!System.IO.File.Exists(File)) return def;
            string cur = null;
            foreach (var raw in System.IO.File.ReadAllLines(File))
            {
                var l = raw.Trim();
                if (l.StartsWith('[') && l.EndsWith(']')) { cur = l[1..^1]; continue; }
                int eq = l.IndexOf('=');
                if (eq > 0 && cur == section && l[..eq].Trim() == key && int.TryParse(l[(eq + 1)..].Trim(), out var v)) return v;
            }
        }
        catch { }
        return def;
    }

    public static void Set(string section, string key, int value)
    {
        var lines = System.IO.File.Exists(File) ? System.IO.File.ReadAllLines(File).ToList() : new List<string>();
        // Sicherung
        if (System.IO.File.Exists(File))
        {
            var dir = Path.Combine(Paths.Backups, $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss-fff}_sony-{key}-{value}");
            Directory.CreateDirectory(dir);
            System.IO.File.Copy(File, Path.Combine(dir, "config.ini"), true);
        }
        string cur = null; int secEnd = -1, found = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            var l = lines[i].Trim();
            if (l.StartsWith('[') && l.EndsWith(']')) { if (cur == section) secEnd = i; cur = l[1..^1]; continue; }
            int eq = l.IndexOf('=');
            if (eq > 0 && cur == section && l[..eq].Trim() == key) found = i;
        }
        if (cur == section && secEnd < 0) secEnd = lines.Count;
        if (found >= 0) lines[found] = $"{key}={value}";
        else if (secEnd >= 0) lines.Insert(secEnd, $"{key}={value}");
        else { lines.Add($"[{section}]"); lines.Add($"{key}={value}"); }
        Directory.CreateDirectory(Path.GetDirectoryName(File));
        System.IO.File.WriteAllLines(File, lines, new UTF8Encoding(false));
    }
}
