using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace FramePacer.Core;

/// <summary>Findet Spielordner und Programmdatei zu SteamVR-Einträgen ohne Steam-AppID (system.generated.…),
/// z. B. Spiele außerhalb von Steam. Reihenfolge: eigene Auswahl, Windows-Spieleliste, Spielebibliotheken.</summary>
public static class GameLocator
{
    /// <summary>Programmname und API aus einem Schlüssel „system.generated.[openxr.name.]datei.exe“; sonst null.</summary>
    public static (string Exe, bool OpenXr)? ParseKey(string key)
    {
        var m = Regex.Match(key ?? "", @"^system\.generated\.(openxr\.)?(.+)\.exe$", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        var name = m.Groups[2].Value;
        bool xr = m.Groups[1].Success;
        if (xr) name = name[(name.LastIndexOf('.') + 1)..];   // OpenXR: „Anwendungsname.Programmdatei“
        return name.Length == 0 ? null : (name + ".exe", xr);
    }

    /// <summary>Spielordner zur Programmdatei: Steam-Bibliotheksordner bzw. Wurzel oberhalb von „…\Binaries\Win64“.</summary>
    public static string GameDir(string exe)
    {
        var m = Regex.Match(exe, @"^(.*\\steamapps\\common\\[^\\]+)\\", RegexOptions.IgnoreCase);
        if (m.Success) return m.Groups[1].Value;
        m = Regex.Match(exe, @"^(.+)\\[^\\]+\\Binaries\\Win64\\[^\\]+$", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : Path.GetDirectoryName(exe);
    }

    /// <summary>Vollständiger Pfad der Programmdatei oder null. Durchsucht Ordner – nicht im Oberflächen-Thread aufrufen.</summary>
    public static string Find(string exeName, IEnumerable<string> steamDirs)
    {
        var known = WindowsGameExes();
        var hit = known.FirstOrDefault(p => Path.GetFileName(p).Equals(exeName, StringComparison.OrdinalIgnoreCase));
        if (hit != null) return hit;

        // Ordner, in denen bereits bekannte Spiele liegen (z. B. D:\Games) – nie ein ganzes Laufwerk
        var libs = known.Select(p => Path.GetDirectoryName(GameDir(p)))
            .Where(d => d != null && Path.GetDirectoryName(d) != null).Distinct(StringComparer.OrdinalIgnoreCase);
        var o = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 5, IgnoreInaccessible = true };
        foreach (var dir in steamDirs.Concat(libs).Where(Directory.Exists))
        {
            try
            {
                hit = Directory.EnumerateFiles(dir, "*.exe", o).FirstOrDefault(f => Path.GetFileName(f).Equals(exeName, StringComparison.OrdinalIgnoreCase));
                if (hit != null) return hit;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return null;
    }

    /// <summary>Programmdateien, die Windows als Spiel erkannt hat (Xbox Game Bar, HKCU\System\GameConfigStore).</summary>
    static List<string> WindowsGameExes()
    {
        var list = new List<string>();
        using var root = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore\Children");
        foreach (var name in root?.GetSubKeyNames() ?? Array.Empty<string>())
        {
            using var k = root.OpenSubKey(name);
            if (k?.GetValue("MatchedExeFullPath") is string p && File.Exists(p)) list.Add(p);
        }
        return list;
    }
}
