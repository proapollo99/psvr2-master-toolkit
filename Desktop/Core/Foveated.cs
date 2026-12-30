using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace FramePacer.Core;

/// <summary>Verwaltung des Foveated-Moduls (FoveatedModul\bin): OpenVR-Proxy je Spielordner,
/// OpenXR-Layer (HKCU) mit Freigabeliste und die Einstellungen in psvr2_foveated.ini.</summary>
public static class Foveated
{
    public static string ProxyDll => Path.Combine(Paths.ModulBin, "openvr_api.dll");
    public static string DefaultIni => Path.Combine(Paths.ModulBin, "psvr2_foveated.ini");
    public static string XrJson => Path.Combine(Paths.ModulBin, "psvr2_foveated_xr.json");
    public static string XrApps => Path.Combine(Paths.ModulBin, "psvr2_foveated_xr_apps.txt");
    static string OpenVrGamesFile => Path.Combine(Paths.ModulBin, "psvr2_foveated_openvr_games.txt");
    const string XrKey = @"SOFTWARE\Khronos\OpenXR\1\ApiLayers\Implicit";

    public static bool Built => File.Exists(ProxyDll) && File.Exists(Path.Combine(Paths.ModulBin, "psvr2_foveated_xr.dll"));
    public static bool ToolkitPresent => File.Exists(SteamVr.ToolkitDll);

    // ---------------------------------------------------------------- Anti-Cheat / 64 Bit
    static readonly string[] AntiCheat = { "EasyAntiCheat", "BattlEye", "BEService", "EAAntiCheat", "vgc", "xigncode", "nProtect", "GameGuard" };

    public static List<string> FindAntiCheat(string dir)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 6, IgnoreInaccessible = true })
                .Select(Path.GetFileName).Where(n => AntiCheat.Any(a => n.StartsWith(a, StringComparison.OrdinalIgnoreCase))).Distinct().Take(3).ToList();
        }
        catch { return new(); }
    }

    public static bool Is64Bit(string file)
    {
        using var fs = File.OpenRead(file); using var br = new BinaryReader(fs);
        fs.Position = 0x3C; int pe = br.ReadInt32(); fs.Position = pe + 4; return br.ReadUInt16() == 0x8664;
    }

    // ---------------------------------------------------------------- API-Erkennung pro Spiel
    public sealed record GameApi(bool OpenVr, bool OpenXr, string Exe, IReadOnlyList<string> OpenVrDirs)
    {
        public string Text => OpenVr && OpenXr ? "OpenVR + OpenXR" : OpenVr ? "OpenVR" : OpenXr ? "OpenXR" : "unbekannt";
        public bool Known => OpenVr || OpenXr;
    }

    static readonly string[] SkipExe = { "crash", "unins", "setup", "redist", "vc_", "dxsetup", "vrwebhelper", "launcher", "eac_", "start_protected_game", "easyanticheat", "beservice", "battleye" };

    /// <summary>OpenVR = openvr_api.dll im Spielordner, OpenXR = openxr_loader*.dll. Exe = größte Programmdatei (Heuristik).</summary>
    public static GameApi Detect(string gameDir)
    {
        if (string.IsNullOrEmpty(gameDir) || !Directory.Exists(gameDir)) return new(false, false, null, Array.Empty<string>());
        var o = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true };
        bool xr = false; string exe = null; long best = 0;
        var vrDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.EnumerateFiles(gameDir, "*", o))
        {
            var n = Path.GetFileName(f).ToLowerInvariant();
            if (n is "openvr_api.dll" or "openvr_api_orig.dll") vrDirs.Add(Path.GetDirectoryName(f));
            else if (n.StartsWith("openxr_loader") && n.EndsWith(".dll")) xr = true;
            else if (n.EndsWith(".exe") && !SkipExe.Any(n.Contains))
            {
                long len; try { len = new FileInfo(f).Length; } catch { continue; }
                if (len > best) { best = len; exe = f; }
            }
        }
        return new(vrDirs.Count > 0, xr, exe, vrDirs.ToList());
    }

    /// <summary>Foveated-Modul für alle erkannten APIs des Spiels an/aus (Anti-Cheat wird in den Einzelfunktionen geprüft).</summary>
    public static void SetForGame(string gameDir, GameApi api, bool on)
    {
        if (on && !Built) throw new InvalidOperationException("Foveated-Modul nicht gebaut (FoveatedModul\\build.cmd).");
        // Ganzen Spielordner prüfen: die Exe liegt oft tiefer als der Anti-Cheat-Ordner
        var ac = on ? FindAntiCheat(gameDir) : new();
        if (ac.Count > 0) throw new InvalidOperationException($"Anti-Cheat gefunden ({string.Join(", ", ac)}) – abgelehnt, sonst droht eine Sperre.");
        if (api.OpenVr) { if (on) InstallOpenVr(gameDir); else UninstallOpenVr(gameDir); }
        if (api.OpenXr)
        {
            if (api.Exe == null) throw new InvalidOperationException("Keine Programmdatei des Spiels gefunden.");
            if (on) AllowXr(api.Exe); else DisallowXr(Path.GetFileName(api.Exe));
        }
    }

    public static bool IsOnForGame(GameApi api) =>
        api.Known && (!api.OpenVr || api.OpenVrDirs.Any(d => File.Exists(Path.Combine(d, "openvr_api_orig.dll"))))
                  && (!api.OpenXr || (api.Exe != null && XrLayerOn && XrAllowed().Contains(Path.GetFileName(api.Exe), StringComparer.OrdinalIgnoreCase)));

    // ---------------------------------------------------------------- OpenVR-Spiele
    public sealed record OpenVrDir(string Folder, bool Installed);

    public static List<string> KnownOpenVrGames() =>
        File.Exists(OpenVrGamesFile) ? File.ReadAllLines(OpenVrGamesFile).Where(l => l.Trim().Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList() : new();

    static void SaveKnown(IEnumerable<string> list) => File.WriteAllLines(OpenVrGamesFile, list.Distinct(StringComparer.OrdinalIgnoreCase));

    public static List<OpenVrDir> FindOpenVrDirs(string gameDir) =>
        Directory.EnumerateFiles(gameDir, "openvr_api*.dll", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true })
            .Where(f => Path.GetFileName(f) is "openvr_api.dll" or "openvr_api_orig.dll")
            .Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(d => new OpenVrDir(d, File.Exists(Path.Combine(d, "openvr_api_orig.dll")))).ToList();

    public static void InstallOpenVr(string gameDir)
    {
        var ac = FindAntiCheat(gameDir);
        if (ac.Count > 0) throw new InvalidOperationException($"Anti-Cheat gefunden ({string.Join(", ", ac)}) – Installation abgebrochen, sonst droht eine Sperre.");
        var dirs = FindOpenVrDirs(gameDir);
        if (dirs.Count == 0) throw new InvalidOperationException("Keine openvr_api.dll gefunden – das Spiel nutzt kein OpenVR. Für OpenXR-Spiele die Freigabe verwenden.");
        int n = 0;
        foreach (var d in dirs)
        {
            var cur = Path.Combine(d.Folder, "openvr_api.dll");
            var ini = Path.Combine(d.Folder, "psvr2_foveated.ini");
            if (d.Installed)
            {
                File.Copy(ProxyDll, cur, true);
                if (!File.Exists(ini)) File.Copy(DefaultIni, ini);   // nach abgebrochener Installation nachholen
                AppLog.Info($"{d.Folder}: Modul aktualisiert."); n++; continue;
            }
            if (!Is64Bit(cur)) { AppLog.Warn($"{d.Folder}: 32-Bit – nicht unterstützt, übersprungen."); continue; }
            var orig = Path.Combine(d.Folder, "openvr_api_orig.dll");
            File.Move(cur, orig);
            try { File.Copy(ProxyDll, cur); }
            catch { File.Move(orig, cur, true); throw; }   // sonst fehlte dem Spiel die openvr_api.dll
            if (!File.Exists(ini)) File.Copy(DefaultIni, ini);
            AppLog.Ok($"{d.Folder}: Modul installiert (Original gesichert als openvr_api_orig.dll).");
            n++;
        }
        if (n > 0) SaveKnown(KnownOpenVrGames().Append(gameDir));
    }

    /// <summary>Original wiederherstellen (falls vorhanden) und den Eintrag in jedem Fall austragen.
    /// false = Spielordner ist da, aber es gab kein Original zum Zurueckholen.</summary>
    public static bool UninstallOpenVr(string gameDir)
    {
        bool there = Directory.Exists(gameDir);
        var installed = there ? FindOpenVrDirs(gameDir).Where(x => x.Installed).ToList() : new();
        foreach (var d in installed)
        {
            File.Delete(Path.Combine(d.Folder, "openvr_api.dll"));
            File.Move(Path.Combine(d.Folder, "openvr_api_orig.dll"), Path.Combine(d.Folder, "openvr_api.dll"));
            foreach (var f in new[] { "psvr2_foveated.ini", "psvr2_foveated.log" }) { try { File.Delete(Path.Combine(d.Folder, f)); } catch { } }
            AppLog.Ok($"{d.Folder}: Modul entfernt, Original wiederhergestellt.");
        }
        SaveKnown(KnownOpenVrGames().Where(g => !g.Equals(gameDir, StringComparison.OrdinalIgnoreCase)));
        return !there || installed.Count > 0;
    }

    public static string IniFor(string gameDir)
    {
        var d = FindOpenVrDirs(gameDir).FirstOrDefault(x => x.Installed);
        return d == null ? null : Path.Combine(d.Folder, "psvr2_foveated.ini");
    }

    // ---------------------------------------------------------------- OpenXR
    public static bool XrLayerOn
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(XrKey); return k?.GetValue(XrJson) != null; }
        set
        {
            if (value) { using var k = Registry.CurrentUser.CreateSubKey(XrKey); k.SetValue(XrJson, 0, RegistryValueKind.DWord); AppLog.Ok("OpenXR-Layer registriert (nur für deinen Benutzer)."); }
            else { using var k = Registry.CurrentUser.OpenSubKey(XrKey, true); if (k?.GetValue(XrJson) != null) { k.DeleteValue(XrJson); AppLog.Ok("OpenXR-Layer abgemeldet – wird in keinem Spiel mehr geladen."); } }
        }
    }

    public static List<string> XrAllowed() =>
        File.Exists(XrApps) ? File.ReadAllLines(XrApps).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList() : new();

    static void SaveXr(IEnumerable<string> apps) =>
        File.WriteAllLines(XrApps, new[] { "# Programme (exe-Name), fuer die der OpenXR-Layer aktiv ist" }.Concat(apps.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(a => a)));

    /// <summary>Vor jeder Freigabe eines Programms: Anti-Cheat und 32 Bit werden abgelehnt.</summary>
    public static void RequireSafe(string exe)
    {
        var ac = FindAntiCheat(Path.GetDirectoryName(exe));
        if (ac.Count > 0) throw new InvalidOperationException($"Anti-Cheat gefunden ({string.Join(", ", ac)}) – Freigabe abgelehnt, sonst droht eine Sperre.");
        if (!Is64Bit(exe)) throw new InvalidOperationException("32-Bit-Programm – nicht unterstützt.");
    }

    public static void AllowXr(string exe)
    {
        RequireSafe(exe);
        SaveXr(XrAllowed().Append(Path.GetFileName(exe)));
        if (!XrLayerOn) XrLayerOn = true;
        AppLog.Ok($"{Path.GetFileName(exe)} für OpenXR freigegeben – wirkt beim nächsten Spielstart.");
    }

    public static void DisallowXr(string name)
    {
        SaveXr(XrAllowed().Where(a => !a.Equals(name, StringComparison.OrdinalIgnoreCase)));
        AppLog.Ok($"{name}: OpenXR-Freigabe entfernt.");
    }

    // ---------------------------------------------------------------- ini
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetPrivateProfileString(string s, string k, string d, StringBuilder r, int n, string f);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool WritePrivateProfileString(string s, string k, string v, string f);

    public sealed class Settings
    {
        public bool Enabled = true, UseGaze = true, Outer4x4 = true, FlipX, FlipY, Log = true;
        public double InnerRadius = 0.30, MidRadius = 0.55;
    }

    static string Get(string f, string k, string d) { var sb = new StringBuilder(64); GetPrivateProfileString("foveated", k, d, sb, 64, f); return sb.ToString(); }
    static double D(string s, double d) => double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : d;

    public static Settings Load(string ini) => new()
    {
        Enabled = Get(ini, "enabled", "1") != "0", UseGaze = Get(ini, "useGaze", "1") != "0", Outer4x4 = Get(ini, "outer4x4", "1") != "0",
        FlipX = Get(ini, "flipX", "0") == "1", FlipY = Get(ini, "flipY", "0") == "1", Log = Get(ini, "log", "1") != "0",
        InnerRadius = D(Get(ini, "innerRadius", "0.30"), 0.30), MidRadius = D(Get(ini, "midRadius", "0.55"), 0.55),
    };

    public static void Save(string ini, Settings s)
    {
        string B(bool b) => b ? "1" : "0";
        string N(double v) => v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        WritePrivateProfileString("foveated", "enabled", B(s.Enabled), ini);
        WritePrivateProfileString("foveated", "useGaze", B(s.UseGaze), ini);
        WritePrivateProfileString("foveated", "innerRadius", N(s.InnerRadius), ini);
        WritePrivateProfileString("foveated", "midRadius", N(s.MidRadius), ini);
        WritePrivateProfileString("foveated", "outer4x4", B(s.Outer4x4), ini);
        WritePrivateProfileString("foveated", "flipX", B(s.FlipX), ini);
        WritePrivateProfileString("foveated", "flipY", B(s.FlipY), ini);
        WritePrivateProfileString("foveated", "log", B(s.Log), ini);
    }
}
