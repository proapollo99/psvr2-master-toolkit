using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace FramePacer.Core;

/// <summary>SteamVR: Pfade, Laufzustand, Haenger-Erkennung, Neustart, Spielnamen, Brillendaten.</summary>
public static class SteamVr
{
    public static string SteamPath { get; } = FindSteam();

    /// <summary>Steam-Ordner finden. Der Registry-Eintrag kann veraltet sein (z. B. nach Neuinstallation oder Umzug von Steam):
    /// genommen wird der erste Kandidat, der wirklich existiert.</summary>
    static string FindSteam()
    {
        static string Norm(object v) => (v as string)?.Replace('/', '\\').TrimEnd('\\');
        var candidates = new[]
        {
            Norm(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null)),
            Path.GetDirectoryName(Norm(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamExe", null)) ?? ""),
            Norm(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null)),
            Norm(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath", null)),
            @"C:\Program Files (x86)\Steam",
            @"C:\Program Files\Steam",
        };
        foreach (var c in candidates)
            if (!string.IsNullOrEmpty(c) && (File.Exists(Path.Combine(c, "steam.exe")) || Directory.Exists(Path.Combine(c, "config")))) return c;
        return candidates.FirstOrDefault(c => !string.IsNullOrEmpty(c)) ?? @"C:\Program Files (x86)\Steam";
    }
    /// <summary>Nur fuer automatische Tests: andere steamvr.vrsettings statt der echten.</summary>
    public static string SettingsFileOverride { get; set; }
    public static string SettingsFile => SettingsFileOverride ?? Path.Combine(SteamPath, "config", "steamvr.vrsettings");
    public static string OpenVrDll => Path.Combine(SteamPath, @"steamapps\common\SteamVR\bin\win64\openvr_api.dll");
    public static string ToolkitDll => Path.Combine(SteamPath, @"steamapps\common\PlayStation VR2 App\SteamVR_Plug-In\bin\win64\psvr2_toolkit_capi.dll");
    static readonly string[] Procs = { "vrserver", "vrmonitor", "vrcompositor", "vrdashboard", "vrwebhelper", "vrstartup" };

    /// <summary>Nur fuer automatische Tests: SteamVR als beendet behandeln (nie live in ein echtes SteamVR schreiben).</summary>
    public static bool? RunningOverride { get; set; }
    public static bool Running => RunningOverride ?? (Process.GetProcessesByName("vrserver").Length > 0 || Process.GetProcessesByName("vrcompositor").Length > 0);

    /// <summary>SteamVR-Fehler: Verbindungsdienst nach fehlgeschlagener Verbindung beendet -> neue Spiele haengen.</summary>
    static (DateTime at, bool value) _nsCache;

    public static bool NamespaceBroken
    {
        get
        {
            var c = _nsCache;
            if (DateTime.Now - c.at < TimeSpan.FromSeconds(2)) return c.value;
            bool v = CheckNamespace();
            _nsCache = (DateTime.Now, v);
            return v;
        }
    }

    static bool CheckNamespace()
    {
        {
            if (!Running) return false;
            try
            {
                var lines = TailLines(Path.Combine(SteamPath, "logs", "vrserver.txt"), 4000);
                for (int i = lines.Count - 1; i >= 0; i--)
                {
                    var l = lines[i];
                    if (l.Contains("CSharedResourceNamespaceServer shutting down")) return true;
                    if (l.Contains("SteamVR_Namespace") || l.Contains("Startup Complete")) return false;
                }
            }
            catch { }
            return false;
        }
    }

    public static async Task Restart()
    {
        AppLog.Info("SteamVR wird neu gestartet ...");
        VrLink.DropIdle();
        await Task.Run(() =>
        {
            foreach (var p in Process.GetProcessesByName("vrmonitor")) { try { p.CloseMainWindow(); } catch { } }
            var until = DateTime.Now.AddSeconds(12);
            while (DateTime.Now < until && Procs.Any(n => Process.GetProcessesByName(n).Length > 0)) Thread.Sleep(500);
            foreach (var n in Procs) foreach (var p in Process.GetProcessesByName(n)) { try { p.Kill(); } catch { } }
            Thread.Sleep(2000);
            Process.Start(new ProcessStartInfo("steam://rungameid/250820") { UseShellExecute = true });
            until = DateTime.Now.AddSeconds(60);
            while (DateTime.Now < until && Process.GetProcessesByName("vrcompositor").Length == 0) Thread.Sleep(1000);
            Thread.Sleep(5000);
        });
        if (Running) AppLog.Ok("SteamVR läuft wieder."); else AppLog.Warn("SteamVR startet noch – bitte kurz warten.");
    }

    public static async Task Stop()
    {
        VrLink.DropIdle();
        await Task.Run(() =>
        {
            foreach (var p in Process.GetProcessesByName("vrmonitor")) { try { p.CloseMainWindow(); } catch { } }
            var until = DateTime.Now.AddSeconds(15);
            while (DateTime.Now < until && Procs.Any(n => Process.GetProcessesByName(n).Length > 0)) Thread.Sleep(500);
            foreach (var n in Procs) foreach (var p in Process.GetProcessesByName(n)) { try { p.Kill(); } catch { } }
            Thread.Sleep(1500);
        });
    }

    public static List<string> TailLines(string file, int n)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        // Nur das Dateiende lesen: SteamVR-Logs werden mehrere MB gross, das Lesen laeuft teils im UI-Thread
        long window = Math.Max(1L << 20, (long)n * 400);
        bool cut = fs.Length > window;
        if (cut) fs.Seek(-window, SeekOrigin.End);
        using var sr = new StreamReader(fs);
        if (cut) sr.ReadLine();   // angeschnittene erste Zeile verwerfen
        var q = new Queue<string>(n + 1);
        string line;
        while ((line = sr.ReadLine()) != null) { q.Enqueue(line); if (q.Count > n) q.Dequeue(); }
        return q.ToList();
    }

    static string ReadShared(string file)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs);
        return sr.ReadToEnd();
    }

    // ---------------------------------------------------------------- Spielnamen
    static Dictionary<string, string> _names, _dirs;
    /// <summary>Installationsordner eines Steam-Spiels (appid) oder null.</summary>
    public static string InstallDir(string appId) { SteamAppNames(); return _dirs.TryGetValue(appId, out var d) && Directory.Exists(d) ? d : null; }
    /// <summary>Installationsordner aller Steam-Spiele.</summary>
    public static List<string> InstallDirs() { SteamAppNames(); return _dirs.Values.Where(Directory.Exists).ToList(); }
    public static Dictionary<string, string> SteamAppNames()
    {
        if (_names != null) return _names;
        var names = new Dictionary<string, string>(); _dirs = new Dictionary<string, string>();
        var libs = new List<string> { Path.Combine(SteamPath, "steamapps") };
        foreach (var vdf in new[] { Path.Combine(SteamPath, @"steamapps\libraryfolders.vdf"), Path.Combine(SteamPath, @"config\libraryfolders.vdf") })
        {
            if (!File.Exists(vdf)) continue;
            string vt; try { vt = File.ReadAllText(vdf); } catch (IOException) { continue; } catch (UnauthorizedAccessException) { continue; }
            foreach (Match m in Regex.Matches(vt, "\"path\"\\s+\"([^\"]+)\""))
                libs.Add(Path.Combine(m.Groups[1].Value.Replace(@"\\", @"\"), "steamapps"));
        }
        foreach (var lib in libs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(lib)) continue;
            foreach (var f in Directory.GetFiles(lib, "appmanifest_*.acf"))
            {
                string t;
                try { t = File.ReadAllText(f); } catch (IOException) { continue; } catch (UnauthorizedAccessException) { continue; }
                var id = Regex.Match(t, "\"appid\"\\s+\"(\\d+)\""); var nm = Regex.Match(t, "\"name\"\\s+\"([^\"]+)\"");
                var di = Regex.Match(t, "\"installdir\"\\s+\"([^\"]+)\"");
                if (id.Success && nm.Success) names[id.Groups[1].Value] = nm.Groups[1].Value;
                if (id.Success && di.Success) _dirs[id.Groups[1].Value] = Path.Combine(lib, "common", di.Groups[1].Value);
            }
        }
        return _names = names;
    }

    public static string DisplayName(string key)
    {
        var m = Regex.Match(key, @"^steam\.app\.(\d+)$");
        if (m.Success) return SteamAppNames().TryGetValue(m.Groups[1].Value, out var n) ? n : $"Steam-App {m.Groups[1].Value} (nicht installiert)";
        m = Regex.Match(key, @"^system\.generated\.(?:openxr\.)?(.+?)(?:\.exe)?$");
        return m.Success ? m.Groups[1].Value : key;
    }

    // ---------------------------------------------------------------- Brille (aus vrcompositor-Log)
    public sealed class Hmd
    {
        public int PanelW = 2000, PanelH = 2040, RecW = 3400, RecH = 3468;
        public double Hz = 120, Hidden = 0.2214;
        public string Source = "PSVR2-Standardwerte";
        public int NativePct(double lens = 1.4) => (int)Math.Round(Math.Pow(PanelW * lens / RecW, 2) * 100);
        public string EyeRes(double scale) { var f = Math.Sqrt(scale); return $"{(int)(RecW * f)}×{(int)(RecH * f)}"; }
    }

    public static Hmd ReadHmd()
    {
        var h = new Hmd();
        foreach (var name in new[] { "vrcompositor.txt", "vrcompositor.previous.txt" })
        {
            var f = Path.Combine(SteamPath, "logs", name);
            if (!File.Exists(f)) continue;
            string txt; try { txt = ReadShared(f); } catch { continue; }
            var sel = Regex.Matches(txt, @"Selected: width=(\d+) height=(\d+) refresh=(\d+)/(\d+)");
            var rec = Regex.Matches(txt, @"HMD driver recommended: (\d+)x(\d+)[^\r\n]*?HiddenArea\(([\d.]+)%\)");
            if (sel.Count == 0 || rec.Count == 0) continue;
            var s = sel[^1]; var r = rec[^1];
            h.PanelW = int.Parse(s.Groups[1].Value) / 2; h.PanelH = int.Parse(s.Groups[2].Value);
            h.Hz = double.Parse(s.Groups[3].Value) / double.Parse(s.Groups[4].Value);
            h.RecW = int.Parse(r.Groups[1].Value); h.RecH = int.Parse(r.Groups[2].Value);
            h.Hidden = double.Parse(r.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture) / 100;
            h.Source = name;
            break;
        }
        return h;
    }
}
