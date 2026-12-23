using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace FramePacer.Core;

/// <summary>Mixed-Reality-Layer (mr-demo): Dateien, Eintrag in HKCU, Einstellungen in mr_region.ini, Status aus mr_status.ini.
/// Der Ordner liegt bewusst ausserhalb von App, Werkzeuge und FoveatedModul: ein Update des Installers beruehrt ihn nicht.</summary>
public static class MixedReality
{
    /// <summary>Nur fuer Tests: anderer Ordner statt der echten Installation.</summary>
    public static string DirOverride { get; set; }
    /// <summary>Nur fuer Tests: laeuft zwischen Rechnen und Schreiben und simuliert dort einen zweiten Schreiber.</summary>
    public static Action BeforeCommit { get; set; }
    public static string Dir => DirOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "PSVR2-Master-Toolkit", "MixedReality");
    public static string Bin => Path.Combine(Dir, "bin");
    public static string Ini => Path.Combine(Dir, "mr_region.ini");
    static string StatusFile => Path.Combine(Dir, "mr_status.ini");
    public static string Json => Path.Combine(Bin, "XR_APILAYER_mr_region.json");
    const string XrKey = @"SOFTWARE\Khronos\OpenXR\1\ApiLayers\Implicit";
    static readonly string[] Files = { "XR_APILAYER_mr_region.dll", "XR_APILAYER_mr_region.json", "openvr_api.dll" };

    /// <summary>Quelle der Layer-Dateien: neben der App (aus dem Build) oder im Entwicklungsordner.</summary>
    static string Source => new[] { Path.Combine(AppContext.BaseDirectory, "MixedReality", "bin"), Path.Combine(Paths.Root, "mr-demo", "build", "layer", "Release") }
        .FirstOrDefault(d => Files.All(f => File.Exists(Path.Combine(d, f))));

    public static bool CanInstall => Source != null;
    public static bool Installed => Files.All(f => File.Exists(Path.Combine(Bin, f)));

    public static bool Registered
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(XrKey); return k?.GetValue(Json) != null; }
    }

    // ---------------------------------------------------------------- Installieren / Entfernen
    public static void Install()
    {
        var src = Source ?? throw new InvalidOperationException("Layer-Dateien nicht gefunden (App neu bauen oder mr-demo bauen).");
        Directory.CreateDirectory(Bin);
        if (!Path.GetFullPath(src).TrimEnd('\\').Equals(Path.GetFullPath(Bin).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            foreach (var f in Files)
            {
                // Erst daneben kopieren, dann ersetzen: nie eine halbe DLL im Zielordner.
                var tmp = Path.Combine(Bin, f + ".neu");
                try { File.Copy(Path.Combine(src, f), tmp, true); File.Move(tmp, Path.Combine(Bin, f), true); }
                catch (IOException ex) { try { File.Delete(tmp); } catch { } throw new InvalidOperationException($"{f} ist in Benutzung (läuft ein VR-Spiel?). Spiel beenden und erneut versuchen.", ex); }
            }
        try { UpdateCalibration(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("Kamera-Kalibrierung nicht geschrieben: " + ex.Message); }
        if (!File.Exists(Ini)) WriteAtomic("schema_version = 1\r\nenabled = true\r\n# Der Layer zeichnet nur in diesen Programmen (Dateiname, mit ; getrennt). Leer = in keinem Spiel.\r\nallowed_apps =\r\nmode = window\r\n");
        using var k = Registry.CurrentUser.CreateSubKey(XrKey);
        k.SetValue(Json, 0, RegistryValueKind.DWord);
        AppLog.Ok("Mixed-Reality-Layer registriert (nur für deinen Benutzer) – wirkt in freigegebenen Spielen beim nächsten Start.");
    }

    /// <summary>Meldet den Layer ab und loescht seine Dateien; Einstellungen und Protokoll bleiben.</summary>
    public static void Uninstall()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(XrKey, true)) { if (k?.GetValue(Json) != null) k.DeleteValue(Json); }
        var busy = new List<string>();
        foreach (var f in Files)
        {
            try { File.Delete(Path.Combine(Bin, f)); }
            catch (IOException) { busy.Add(f); }
        }
        if (busy.Count > 0) AppLog.Warn($"Layer abgemeldet, aber in Benutzung und nicht gelöscht: {string.Join(", ", busy)} (nach dem Spiel erneut entfernen).");
        else AppLog.Ok("Mixed-Reality-Layer abgemeldet und entfernt (Einstellungen bleiben).");
    }

    // ---------------------------------------------------------------- Kamera-Kalibrierung und Rohbild
    static string CalibrationFile => Path.Combine(Dir, "mr_camera.ini");
    public static bool HasCalibration => File.Exists(CalibrationFile);

    /// <summary>Werte der unteren Kameras aus dem Treiberprotokoll (Zeilen des Eigenbau-Treibers) im Format von mr-demo\core\calibration.h.
    /// Die letzte Meldung gilt. null, wenn nicht beide Kameras vollständig sind.</summary>
    public static string CalibrationFromLog(IEnumerable<string> lines)
    {
        var head = new string[2]; var low = new string[2]; var high = new string[2];
        const string Num = @"(-?[0-9]+(?:\.[0-9]+)?(?:[eE][-+]?[0-9]+)?)";
        foreach (var line in lines)
        {
            var m = Regex.Match(line, $"Loaded calibration for camera ([01]) .*fx={Num}, fy={Num}, cx={Num}, cy={Num}");
            if (m.Success) { head[m.Groups[1].Value[0] - '0'] = string.Join(" ", m.Groups.Values.Skip(2).Select(g => g.Value)); continue; }
            m = Regex.Match(line, @"CALIBDUMP cam=([01]) p(0-9|10-19):((?: " + Num + @"){10})\s*$");
            if (m.Success) (m.Groups[2].Value == "0-9" ? low : high)[m.Groups[1].Value[0] - '0'] = m.Groups[3].Value.Trim();
        }
        if (head.Concat(low).Concat(high).Any(v => v == null)) return null;
        return string.Concat(Enumerable.Range(0, 2).Select(c => $"cam{c} = {head[c]} {low[c]} {high[c]}\n"));
    }

    /// <summary>Schreibt mr_camera.ini, wenn das Protokoll Werte hat; sonst bleibt die vorhandene Datei.</summary>
    public static void UpdateCalibration(string logFile = null)
    {
        logFile ??= HmdProbe.LogFile;
        if (!File.Exists(logFile)) return;
        using var reader = new StreamReader(new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        var text = CalibrationFromLog(Lines(reader));
        if (text == null || (HasCalibration && File.ReadAllText(CalibrationFile) == text)) return;
        Directory.CreateDirectory(Dir);
        File.WriteAllText(CalibrationFile + ".neu", text);
        File.Move(CalibrationFile + ".neu", CalibrationFile, true);
        static IEnumerable<string> Lines(StreamReader r) { while (r.ReadLine() is { } l) yield return l; }
    }

    /// <summary>Fordert gerade ein Programm (Handtracking) die vier Kameras an? Dann liefert das Headset kein Bild für Mixed Reality.</summary>
    public static bool FourCamerasInUse()
    {
        try
        {
            using var map = MemoryMappedFile.OpenExisting(@"Local\PSVR2Tools_VierKameras", MemoryMappedFileRights.Read);
            using var view = map.CreateViewAccessor(0, 64, MemoryMappedFileAccess.Read);
            long asked = view.ReadInt64(8), now = Environment.TickCount64;
            return asked != 0 && asked <= now + 2000 && now < asked + 2000;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    // ---------------------------------------------------------------- Einstellungen (nur Schluessel vor dem ersten [Abschnitt])
    // Nur zum Anzeigen: bei Dauerfehler "" (Schreiben nutzt ReadStrict/Edit und gibt dann nie auf eine leere Datei hin aus).
    static string Read() { try { return ReadStrict(); } catch (InvalidOperationException) { return ""; } }

    static string KeyOf(string line, out string value)
    {
        var l = line.Trim(); var h = l.IndexOf('#'); if (h >= 0) l = l[..h];
        var eq = l.IndexOf('='); value = eq < 0 ? "" : l[(eq + 1)..].Trim();
        return eq < 0 ? "" : l[..eq].Trim();
    }

    public static string Get(string key, string text = null)
    {
        foreach (var raw in (text ?? Read()).Split('\n'))
        {
            if (raw.TrimStart().StartsWith('[')) break;
            if (KeyOf(raw, out var v) == key) return v;
        }
        return null;
    }

    /// <summary>Setzt einen Schluessel, behaelt Kommentare, Abschnitte und Zeilenende der Datei bei.</summary>
    public static string WithKey(string text, string key, string value)
    {
        var nl = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        int sec = lines.FindIndex(l => l.TrimStart().StartsWith('['));
        int end = sec < 0 ? lines.Count : sec;
        int i = lines.FindIndex(0, end, l => KeyOf(l, out _) == key);
        var entry = $"{key} = {value}";
        if (i >= 0) lines[i] = entry;
        else lines.Insert(sec < 0 && lines[^1] == "" ? lines.Count - 1 : end, entry);
        return string.Join(nl, lines);
    }

    public static void Set(string key, string value) { lock (Gate) Edit(t => WithKey(t, key, value)); }

    /// <summary>Lesen, aendern, schreiben, ohne eine fremde Aenderung zu ueberrollen: Hat die Demo die Datei zwischen Lesen und Schreiben
    /// geaendert, wird neu gelesen und neu gerechnet (bis 3 Versuche). shortcut: eine Luecke von wenigen Millisekunden bleibt (kein Dateisperr-Protokoll mit der Demo), bei Bedarf Named Mutex.</summary>
    static void Edit(Func<string, string> change)
    {
        for (int i = 0; ; i++)
        {
            var basis = ReadStrict();
            var next = change(basis);
            if (next == basis) return;
            BeforeCommit?.Invoke();
            if (i >= 2 || ReadStrict() == basis) { WriteAtomic(next); return; }
        }
    }

    // Atomar: der Layer (und die Demo) lesen die Datei jede Sekunde und duerfen nie eine halbe sehen.
    static void WriteAtomic(string text)
    {
        Directory.CreateDirectory(Dir);
        var tmp = Ini + ".neu";
        try
        {
            File.WriteAllText(tmp, text);
            // Der Layer liest die Datei jede Sekunde: kurz erneut versuchen, falls er sie genau jetzt offen hat.
            for (int i = 0; ; i++)
            {
                try { File.Move(tmp, Ini, true); return; }
                catch (IOException) when (i < 2) { Thread.Sleep(80); }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(tmp); } catch { }
            throw new InvalidOperationException("Die Einstellungsdatei konnte nicht geschrieben werden (in Benutzung?). Gleich noch einmal versuchen. " + ex.Message, ex);
        }
    }

    public static bool Active { get => !string.Equals(Get("enabled"), "false", StringComparison.OrdinalIgnoreCase); set => Set("enabled", value ? "true" : "false"); }

    // ---------------------------------------------------------------- Freigabeliste (allowed_apps)
    public static List<string> Allowed(string text = null) =>
        (Get("allowed_apps", text) ?? "").Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(a => a != "*").ToList();

    static void SaveAllowed(IEnumerable<string> apps) => Set("allowed_apps", string.Join("; ", apps.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(a => a, StringComparer.OrdinalIgnoreCase)));

    /// <summary>Gibt ein Programm frei. Anti-Cheat und 32 Bit werden abgelehnt (wie beim Foveated-Layer).</summary>
    public static void Allow(string exePath)
    {
        var ac = Foveated.FindAntiCheat(Path.GetDirectoryName(exePath));
        if (ac.Count > 0) throw new InvalidOperationException($"Anti-Cheat gefunden ({string.Join(", ", ac)}) – Freigabe abgelehnt, sonst droht eine Sperre.");
        if (!Foveated.Is64Bit(exePath)) throw new InvalidOperationException("32-Bit-Programm – nicht unterstützt.");
        SaveAllowed(Allowed().Append(Path.GetFileName(exePath)));
        AppLog.Ok($"{Path.GetFileName(exePath)} für Mixed Reality freigegeben.");
    }

    public static void Disallow(string name)
    {
        SaveAllowed(Allowed().Where(a => !a.Equals(name, StringComparison.OrdinalIgnoreCase)));
        AppLog.Ok($"{name}: Mixed-Reality-Freigabe entfernt.");
    }

    // ---------------------------------------------------------------- laufende OpenXR-Spiele
    /// <summary>Programme, die SteamVR per OpenXR nutzen und gerade laufen (aus den xrclient-Protokollen von SteamVR).
    /// Geschuetzte Prozesse (Anti-Cheat) verweigern den Zugriff auf ihren Pfad und fallen damit heraus.</summary>
    public static List<(string Name, string Path)> RunningXrGames()
    {
        var res = new List<(string Name, string Path)>();
        var logs = System.IO.Path.Combine(SteamVr.SteamPath, "logs");
        if (!Directory.Exists(logs)) return res;
        foreach (var f in Directory.EnumerateFiles(logs, "xrclient_*.txt"))
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(f)["xrclient_".Length..];
            if (name.Equals("mr_demo", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var p in Process.GetProcessesByName(name))
            {
                try { var exe = p.MainModule?.FileName; if (exe != null) res.Add((System.IO.Path.GetFileName(exe), exe)); }
                catch { /* kein Zugriff: nie eintragen */ }
                finally { p.Dispose(); }
            }
        }
        return res.DistinctBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static readonly HashSet<string> Refused = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Automatik (Standard aus): erkannte OpenXR-Spiele freigeben; Anti-Cheat-Spiele nie, abgelehnte werden nur einmal gemeldet.</summary>
    public static void AutoAllow()
    {
        if (!Registered) return;
        foreach (var (name, path) in RunningXrGames())
        {
            if (Allowed().Contains(name, StringComparer.OrdinalIgnoreCase) || Refused.Contains(name)) continue;
            try { Allow(path); }
            catch (Exception ex) { Refused.Add(name); AppLog.Warn($"{name}: nicht automatisch freigegeben – {ex.Message}"); }
        }
    }

    // ---------------------------------------------------------------- Eigene Formen ([regionN] mit type = custom)
    // Regeln wie mr-demo\core\region_config.h (Parse/Normalize/Update/RemoveSection); die App aendert nur Abschnitte
    // mit type = custom, alle uebrigen Zeilen, Kommentare und Abschnitte bleiben unveraendert.
    public const int MaxRegions = 16;
    static readonly object Gate = new();
    static readonly string[] ShapeNames = { "window", "ellipse", "box", "sphere", "custom" };

    /// <summary>Datei fuer Aenderungen lesen: ein Lesefehler darf nie als leere Datei gelten (sonst wuerde sie beim Speichern ueberschrieben).</summary>
    static string ReadStrict()
    {
        for (int i = 0; ; i++)
        {
            try { return File.Exists(Ini) ? File.ReadAllText(Ini) : ""; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (i >= 2) throw new InvalidOperationException("Die Einstellungsdatei ist gerade in Benutzung. Gleich noch einmal versuchen.", ex);
                Thread.Sleep(80);
            }
        }
    }

    static List<string> Split(string text, out string nl)
    {
        nl = text.Contains("\r\n") ? "\r\n" : "\n";
        var l = text.Replace("\r\n", "\n").Split('\n').ToList();
        if (l[^1] == "") l.RemoveAt(l.Count - 1);
        return l;
    }

    static string Join(List<string> lines, string nl) => lines.Count == 0 ? "" : string.Join(nl, lines) + nl;

    static string HeaderName(string line)
    {
        var t = line; var h = t.IndexOf('#'); if (h >= 0) t = t[..h];
        t = t.Trim();
        return t.Length >= 2 && t[0] == '[' && t[^1] == ']' ? t[1..^1].Trim() : null;
    }

    /// <summary>"region7" -> 7, sonst 0 (nur 1..16, ohne fuehrende Null).</summary>
    static int RegionId(string name) =>
        name is { Length: 7 or 8 } && name.StartsWith("region", StringComparison.Ordinal) && name[6] != '0'
        && int.TryParse(name[6..], NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id is >= 1 and <= MaxRegions ? id : 0;

    /// <summary>Alle Abschnitte: Name, Ueberschriftzeile, Zeile nach dem Abschnitt.</summary>
    static List<(string Name, int Start, int End)> Sections(List<string> lines)
    {
        var heads = Enumerable.Range(0, lines.Count).Where(i => HeaderName(lines[i]) != null).ToList();
        return heads.Select((s, n) => (HeaderName(lines[s]), s, n + 1 < heads.Count ? heads[n + 1] : lines.Count)).ToList();
    }

    static bool Filler(string l) => l.Trim().Length == 0 || l.TrimStart().StartsWith('#');

    static double? Num(string s)
    {
        if (!s.Contains('.')) s = s.Replace(',', '.');   // Komma als Dezimalzeichen, wie im Layer
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : null;
    }

    /// <summary>"x,y; x,y; ..." (3..16 Punkte, Semikolon am Ende erlaubt) oder null, wenn ungueltig.</summary>
    public static List<(double X, double Y)> ParsePoints(string value)
    {
        var items = value.Split(';').Select(s => s.Trim()).ToList();
        if (items.Count > 0 && items[^1] == "") items.RemoveAt(items.Count - 1);
        if (items.Count is < 3 or > 16) return null;
        var res = new List<(double X, double Y)>();
        foreach (var it in items)
        {
            var p = it.Split(',');
            if (p.Length != 2 || Num(p[0].Trim()) is not double x || Num(p[1].Trim()) is not double y) return null;
            res.Add((x, y));
        }
        return res;
    }

    static string F(double v) { v = Math.Round(v, 3); return (v == 0 ? 0 : v).ToString("F3", CultureInfo.InvariantCulture); }

    public static string PointsText(IEnumerable<(double X, double Y)> pts) => string.Join("; ", pts.Select(p => F(p.X) + "," + F(p.Y)));

    static void Apply(CustomRegion r, string key, string v)
    {
        double? n = key is "x" or "y" or "width" or "height" or "feather" or "anchor_dist" ? Num(v) : null;
        bool? b = key is "enabled" or "invert" && v is "true" or "false" ? v == "true" : null;
        switch (key)
        {
            case "anchor" when v is "view" or "world": r.World = v == "world"; break;
            case "anchor_req" when int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var req): r.AnchorReq = req; break;
            case "anchor_dist" when n != null: r.AnchorDist = n.Value; break;
            case "enabled" when b != null: r.Enabled = b.Value; break;
            case "invert" when b != null: r.Invert = b.Value; break;
            case "x" when n != null: r.X = n.Value; break;
            case "y" when n != null: r.Y = n.Value; break;
            case "width" when n != null: r.Width = n.Value; break;
            case "height" when n != null: r.Height = n.Value; break;
            case "feather" when n != null: r.Feather = n.Value; break;
            case "points" when ParsePoints(v) is { } p: r.Points = p; break;
        }
    }

    /// <summary>Alle Aussparungen mit type = custom; Werte werden wie im Layer korrigiert (Bereiche, ungueltige Punkte -> Sechseck).</summary>
    public static List<CustomRegion> CustomRegions(string text = null)
    {
        var lines = Split(text ?? Read(), out _);
        var res = new List<CustomRegion>();
        foreach (var g in Sections(lines).Where(s => RegionId(s.Name) > 0).GroupBy(s => RegionId(s.Name)).OrderBy(x => x.Key))
        {
            var entries = new List<(string K, string V)>();   // doppelte Abschnitte und Schluessel: spaetere Werte gelten
            foreach (var s in g) for (int i = s.Start + 1; i < s.End; i++) { var k = KeyOf(lines[i], out var v); if (k != "") entries.Add((k, v)); }
            var type = "window";
            foreach (var (k, v) in entries) if (k == "type" && ShapeNames.Contains(v)) type = v;
            if (type != "custom") continue;
            var r = new CustomRegion { Id = g.Key };
            foreach (var (k, v) in entries) Apply(r, k, v);
            r.Normalize();
            res.Add(r);
        }
        return res;
    }

    /// <summary>Freihand gezeichneter Umriss (Punkte im Blickfeldanteil 0..1, y von oben) -> eigene Form; gleicher Algorithmus wie FromStroke in region_config.h:
    /// Mitte und Groesse aus dem Umgrenzungsrechteck, Punkte darauf normiert, der schliessende Rueckweg verworfen, vereinfacht auf hoechstens 16 Punkte
    /// (Douglas-Peucker mit wachsender Toleranz). false bei weniger als 3 Punkten, nicht endlichen Werten oder Rechteck kleiner 0.03 bzw. groesser 1.
    /// Nummer, Schalter und weiche Kante der Rueckgabe sind Standardwerte.</summary>
    public static bool FromStroke(IList<(double X, double Y)> stroke, out CustomRegion r)
    {
        r = null;
        if (stroke == null || stroke.Count < 3 || stroke.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y))) return false;
        double x0 = stroke.Min(p => p.X), x1 = stroke.Max(p => p.X), y0 = stroke.Min(p => p.Y), y1 = stroke.Max(p => p.Y);
        double w = x1 - x0, h = y1 - y0;
        if (w < 0.03 || h < 0.03 || w > 1 || h > 1) return false;
        var pts = stroke.Select(p => ((p.X - x0) / w - 0.5, (p.Y - y0) / h - 0.5)).ToList();
        if (pts.Count > 3 && Math.Sqrt(Math.Pow(pts[^1].Item1 - pts[0].Item1, 2) + Math.Pow(pts[^1].Item2 - pts[0].Item2, 2)) < 0.15) pts.RemoveAt(pts.Count - 1);
        var outp = new List<(double X, double Y)>();
        for (double eps = 0.01; eps < 2.0; eps *= 1.5)
        {
            var keep = new bool[pts.Count];
            keep[0] = keep[^1] = true;
            var todo = new Stack<(int A, int B)>();
            todo.Push((0, pts.Count - 1));
            while (todo.Count > 0)
            {
                var (a, b) = todo.Pop();
                double dx = pts[b].Item1 - pts[a].Item1, dy = pts[b].Item2 - pts[a].Item2, len = Math.Sqrt(dx * dx + dy * dy), worst = 0;
                int at = 0;
                for (int i = a + 1; i < b; i++)
                {
                    double ex = pts[i].Item1 - pts[a].Item1, ey = pts[i].Item2 - pts[a].Item2;
                    double d = len > 1e-6 ? Math.Abs(dx * ey - dy * ex) / len : Math.Sqrt(ex * ex + ey * ey);
                    if (d > worst) { worst = d; at = i; }
                }
                if (worst > eps) { keep[at] = true; todo.Push((a, at)); todo.Push((at, b)); }
            }
            outp = pts.Where((_, i) => keep[i]).Select(p => (p.Item1, p.Item2)).ToList();
            if (outp.Count <= 16) break;
        }
        if (outp.Count is < 3 or > 16) return false;
        r = new CustomRegion { X = x0 + w / 2, Y = y0 + h / 2, Width = w, Height = h, Points = outp };
        r.Normalize();
        return true;
    }

    /// <summary>Setzt Schluessel im Abschnitt (legt ihn am Dateiende an); behaelt Kommentare am Zeilenende, neue Schluessel kommen hinter die letzte Wertzeile.</summary>
    static void SetSection(List<string> lines, string name, (string Key, string Value)[] vals)
    {
        if (!Sections(lines).Any(s => s.Name == name))
        {
            if (lines.Count > 0 && lines[^1].Trim() != "") lines.Add("");
            lines.Add($"[{name}]");
            lines.AddRange(vals.Select(v => $"{v.Key} = {v.Value}"));
            return;
        }
        foreach (var (key, value) in vals)
        {
            var secs = Sections(lines).Where(s => s.Name == name).ToList();
            bool found = false;
            foreach (var s in secs)
                for (int i = s.Start + 1; i < s.End; i++)
                    if (KeyOf(lines[i], out _) == key)
                    {
                        var h = lines[i].IndexOf('#');
                        lines[i] = $"{key} = {value}" + (h >= 0 ? " " + lines[i][h..] : "");
                        found = true;
                    }
            if (found) continue;
            var last = secs[^1]; int at = last.Start + 1;
            for (int i = last.Start + 1; i < last.End; i++) if (!Filler(lines[i])) at = i + 1;
            lines.Insert(at, $"{key} = {value}");
        }
    }

    static string WithRegionList(string text) => Get("region_list", text) == "true" ? text : WithKey(text, "region_list", "true");

    /// <summary>Schreibt eine eigene Form: Nummer 0 = neu (kleinste freie 1..16), sonst wird nur der Abschnitt dieser Nummer ersetzt.
    /// Setzt region_list = true. Gibt die Nummer zurueck (auch in r.Id).</summary>
    public static int SaveCustom(CustomRegion r)
    {
        r.Normalize();
        lock (Gate)
        {
            int id = 0;
            Edit(text =>
            {
                var lines = Split(text, out var nl);
                var used = Sections(lines).Select(s => RegionId(s.Name)).Where(i => i > 0).ToHashSet();
                id = r.Id;
                var current = CustomRegions(text).FirstOrDefault(c => c.Id == id);
                if (id == 0)
                {
                    id = Enumerable.Range(1, MaxRegions).FirstOrDefault(i => !used.Contains(i));
                    if (id == 0) throw new InvalidOperationException($"Es sind schon {MaxRegions} Aussparungen belegt (Höchstzahl). Erst eine löschen.");
                }
                else if (id is < 1 or > MaxRegions) throw new InvalidOperationException($"Ungültige Nummer {id} für eine Aussparung.");
                else if (used.Contains(id) && current == null)
                    throw new InvalidOperationException($"Aussparung {id} ist keine eigene Form mehr (in der Brille geändert?) und wurde nicht überschrieben.");
                // Die Anforderungsnummer wird nie kleiner: hat die Demo inzwischen neu fixiert, darf unser alter Stand das nicht zurueckdrehen (sonst fixiert der Layer erneut).
                if (current != null) r.AnchorReq = Math.Max(r.AnchorReq, current.AnchorReq);
                SetSection(lines, $"region{id}", new[]
                {
                    ("type", "custom"), ("enabled", r.Enabled ? "true" : "false"), ("invert", r.Invert ? "true" : "false"),
                    ("x", F(r.X)), ("y", F(r.Y)), ("width", F(r.Width)), ("height", F(r.Height)), ("feather", F(r.Feather)),
                    ("points", PointsText(r.Points)),
                    ("anchor", r.World ? "world" : "view"), ("anchor_req", r.AnchorReq.ToString(CultureInfo.InvariantCulture)), ("anchor_dist", F(r.AnchorDist)),
                });
                return WithRegionList(Join(lines, nl));
            });
            r.Id = id;
            AppLog.Ok($"Eigene Form (Bereich {id}) gespeichert.");
            return id;
        }
    }

    /// <summary>Loescht nur den Abschnitt dieser Nummer (Kommentare und Leerzeilen dahinter bleiben); region_list = true bleibt stehen.</summary>
    public static void RemoveRegion(int id)
    {
        lock (Gate)
        {
            bool removed = false;
            Edit(text =>
            {
                var lines = Split(text, out var nl);
                var secs = Sections(lines).Where(s => RegionId(s.Name) == id).OrderByDescending(s => s.Start).ToList();
                removed = secs.Count > 0;
                if (!removed) return text;
                foreach (var s in secs)
                {
                    int end = s.End;
                    while (end - 1 > s.Start && Filler(lines[end - 1])) end--;
                    lines.RemoveRange(s.Start, end - s.Start);
                }
                return WithRegionList(Join(lines, nl));
            });
            if (removed) AppLog.Ok($"Eigene Form (Bereich {id}) gelöscht.");
        }
    }

    // ---------------------------------------------------------------- Status des Layers
    public sealed record LayerStatus(string App, string State, string Reason, double Fps, double LayerMs, int Regions);

    /// <summary>Stand des zuletzt schreibenden Spiels; null, wenn keine Datei da ist oder sie aelter als etwa 6 s ist (Spiel beendet).</summary>
    public static LayerStatus ReadStatus()
    {
        try
        {
            var d = File.ReadAllLines(StatusFile).Select(l => l.Split('=', 2)).Where(a => a.Length == 2).GroupBy(a => a[0].Trim()).ToDictionary(g => g.Key, g => g.Last()[1].Trim());
            if (!long.TryParse(d.GetValueOrDefault("time_utc"), out var t) || DateTimeOffset.UtcNow.ToUnixTimeSeconds() - t > 6) return null;
            double F(string k) => double.TryParse(d.GetValueOrDefault(k), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
            return new LayerStatus(d.GetValueOrDefault("app") ?? "", d.GetValueOrDefault("state") ?? "", d.GetValueOrDefault("reason") ?? "", F("fps"), F("layer_ms"), (int)F("regions"));
        }
        catch { return null; }
    }
}

/// <summary>Eine eigene Aussparungsform ([regionN] mit type = custom). Punkte relativ zur Mitte, je -0.5..0.5 (x rechts, y unten);
/// x, y, Breite, Hoehe als Anteil des Blickfelds (y von oben).</summary>
public sealed class CustomRegion
{
    public static readonly (double X, double Y)[] Hexagon = { (0, -0.5), (0.5, -0.25), (0.5, 0.25), (0, 0.5), (-0.5, 0.25), (-0.5, -0.25) };

    public int Id { get; set; }   // 0 = noch nicht gespeichert
    public bool Enabled { get; set; } = true;
    public bool Invert { get; set; }
    public double X { get; set; } = 0.5;
    public double Y { get; set; } = 0.5;
    public double Width { get; set; } = 0.4;
    public double Height { get; set; } = 0.3;
    public double Feather { get; set; } = 0.03;
    public List<(double X, double Y)> Points { get; set; } = new(Hexagon);
    /// <summary>true: im Raum fixiert (anchor = world). Der Layer legt den Punkt nach 5 s Vorlauf aus Blickrichtung (X, Y) und Abstand fest; eine neue AnchorReq loest das erneut aus.</summary>
    public bool World { get; set; }
    public int AnchorReq { get; set; }
    public double AnchorDist { get; set; } = 1.0;

    public CustomRegion Clone() => new() { Id = Id, Enabled = Enabled, Invert = Invert, X = X, Y = Y, Width = Width, Height = Height, Feather = Feather, Points = new(Points), World = World, AnchorReq = AnchorReq, AnchorDist = AnchorDist };

    /// <summary>Wie der Layer: Werte in den Bereich, nicht endliche auf den Standard; weniger als 3 oder mehr als 16 Punkte -> Sechseck.</summary>
    public void Normalize()
    {
        static double C(double v, double lo, double hi, double fallback) => double.IsFinite(v) ? Math.Clamp(v, lo, hi) : fallback;
        X = C(X, 0, 1, 0.5); Y = C(Y, 0, 1, 0.5); Width = C(Width, 0.01, 1, 0.4); Height = C(Height, 0.01, 1, 0.3); Feather = C(Feather, 0, 0.5, 0.03);
        AnchorDist = C(AnchorDist, 0.2, 20, 1); AnchorReq = Math.Clamp(AnchorReq, 0, 1_000_000_000);
        if (Points == null || Points.Count is < 3 or > 16 || Points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y))) Points = new(Hexagon);
        else Points = Points.Select(p => (Math.Clamp(p.X, -0.5, 0.5), Math.Clamp(p.Y, -0.5, 0.5))).ToList();
    }
}
