using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using FramePacer;

namespace FramePacer.Core;

/// <summary>Gemeinsame Verbindung zu SteamVR (Hintergrund-App). Mit Referenzzaehlung,
/// damit Messung und Einstellungen sich die Verbindung teilen. Nach der letzten Nutzung bleibt sie noch
/// 20 s offen: jedes Neuverbinden kostet ~100 ms und SteamVRs Bibliothek gibt dabei ~5 Windows-Handles nicht zurueck.</summary>
public static class VrLink
{
    static readonly object Gate = new();
    static int _refs;
    static int _vrPid;          // vrserver, mit dem verbunden wurde (neu gestartet -> neu verbinden)
    static Timer _linger;
    static int _quitPid;        // vrserver, der sich gerade beendet: bis er weg ist, nicht neu verbinden
    /// <summary>SteamVR beendet sich: Nutzer (Tests, Messung) sollen abbrechen.</summary>
    public static event Action Closing;
    const int LingerMs = 20000;

    static int VrServerPid()
    {
        var p = System.Diagnostics.Process.GetProcessesByName("vrserver");
        try { return p.Length > 0 ? p[0].Id : 0; } finally { foreach (var x in p) x.Dispose(); }
    }

    public static bool Acquire(out string error)
    {
        lock (Gate)
        {
            error = null;
            if (_quitPid != 0)
            {
                if (VrServerPid() == _quitPid) { error = "SteamVR wird beendet."; return false; }
                _quitPid = 0;
            }
            if (_refs == 0 && OpenVR.Connected)
            {
                // Ruhende Verbindung weiterverwenden – aber nur zum selben, noch laufenden SteamVR
                if (VrServerPid() == _vrPid && _vrPid != 0) { _refs++; return true; }
                OpenVR.Disconnect();
            }
            if (_refs == 0 && SteamVr.NamespaceBroken)
            {
                error = "SteamVR hängt (Verbindungsdienst ausgefallen) – unter „System“ SteamVR neu starten.";
                return false;
            }
            if (_refs > 0 && OpenVR.Connected) { _refs++; return true; }
            if (OpenVR.Connect(SteamVr.OpenVrDll)) { _vrPid = VrServerPid(); _refs++; return true; }
            error = OpenVR.LastError;
            return false;
        }
    }

    public static void Release()
    {
        lock (Gate)
        {
            if (_refs > 0 && --_refs == 0)
            {
                _linger ??= new Timer(_ => { lock (Gate) { if (_refs == 0 && OpenVR.Connected) OpenVR.Disconnect(); } });
                _linger.Change(LingerMs, Timeout.Infinite);
            }
        }
    }

    /// <summary>Beim Beenden der App: nur trennen, wenn kein anderer Thread die Verbindung gerade nutzt
    /// (sonst ruft er in freigegebene SteamVR-Schnittstellen -> nativer Absturz). Der Prozess endet ohnehin.</summary>
    public static void Shutdown()
    {
        lock (Gate) { _linger?.Dispose(); _linger = null; if (_refs == 0 && OpenVR.Connected) OpenVR.Disconnect(); }
    }

    /// <summary>Meldet SteamVR, dass es sich beendet (bereits quittiert)?</summary>
    public static bool PollQuit()
    {
        lock (Gate) return OpenVR.Connected && OpenVR.PollQuit();
    }

    /// <summary>SteamVR beendet sich (oder wird von uns beendet): Neuverbinden sperren, Nutzer abbrechen lassen,
    /// dann ohne Nachlauf trennen. Auf dem UI-Thread aufrufen.</summary>
    public static async Task Close()
    {
        lock (Gate) { _quitPid = VrServerPid(); OpenVR.Closing = OpenVR.Connected; }
        Closing?.Invoke();
        await Task.Run(DeviceMonitor.Release);
        for (int i = 0; i < 20 && Volatile.Read(ref _refs) > 0; i++) await Task.Delay(100);
        lock (Gate) OpenVR.Disconnect();
    }
}

/// <summary>steamvr.vrsettings lesen/aendern. Laeuft SteamVR, gehen Aenderungen live ueber die
/// SteamVR-Schnittstelle, sonst direkt in die Datei. Vor jeder Aenderung wird gesichert.</summary>
public static class VrConfig
{
    /// <summary>Liest steamvr.vrsettings. SteamVR schreibt die Datei nicht atomar: Waehrend des Schreibens kann sie
    /// kurz leer oder abgeschnitten sein. Dann wird bis zu ~2 s erneut gelesen statt mit "leerem JSON" abzubrechen.</summary>
    public static JsonObject Read()
    {
        // SteamVR noch nie gestartet: noch keine Datei – leere Einstellungen statt Fehlerseite (SteamVR-Standardwerte gelten)
        if (!File.Exists(SteamVr.SettingsFile)) return new JsonObject();
        // Im UI-Thread hoechstens ~0,4 s warten (Oberflaeche friert sonst ein), im Hintergrund bis ~2 s
        bool ui = System.Windows.Application.Current?.Dispatcher.CheckAccess() == true;
        var text = ReadSettingsText(out var lastError, null, ui ? 3 : 10);
        if (text != null) return Parse(text);
        throw new InvalidOperationException("SteamVR-Einstellungen (steamvr.vrsettings) konnten nicht gelesen werden – SteamVR schreibt die Datei gerade oder sie ist beschädigt. " + lastError);
    }

    static JsonObject Parse(string text) =>
        JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject
        ?? throw new JsonException("Kein JSON-Objekt.");

    /// <summary>Gueltigen Inhalt der Datei lesen (mehrere Versuche). null = nach allen Versuchen ungueltig.</summary>
    internal static string ReadSettingsText(out string lastError, string file = null, int attempts = 10)
    {
        lastError = null;
        file ??= SteamVr.SettingsFile;
        for (int i = 0; i < attempts; i++)
        {
            if (i > 0) Thread.Sleep(200);
            try
            {
                using var rd = new StreamReader(SteamVr.OpenShared(file));
                var text = rd.ReadToEnd();
                if (!string.IsNullOrWhiteSpace(text)) { Parse(text); return text; }
                lastError = "Datei ist leer.";
            }
            catch (FileNotFoundException) { throw; }
            catch (DirectoryNotFoundException) { throw; }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException) { lastError = ex.Message; }
        }
        return null;
    }

    public static JsonObject Section(JsonObject cfg, string name, bool create = false)
    {
        if (cfg[name] is JsonObject o) return o;
        if (!create) return null;
        var n = new JsonObject(); cfg[name] = n; return n;
    }

    // ------------------------------------------------------------- Werte lesen
    /// <summary>SteamVR-Standard (default.vrsettings). Steht der Wert auf 90, loescht SteamVR den Eintrag – fehlend heisst also 90 Hz.</summary>
    public const int DefaultHz = 90;
    public static double? Num(JsonObject s, string k) =>
        s?[k] is JsonValue v && v.GetValueKind() == JsonValueKind.Number ? D(v) : null;

    /// <summary>Zahl lesen, egal ob aus der Datei (JsonElement) oder im Code als int/long/float/double gesetzt.</summary>
    static double D(JsonValue v) =>
        v.TryGetValue<double>(out var d) ? d : v.TryGetValue<int>(out var i) ? i : v.TryGetValue<long>(out var l) ? l :
        v.TryGetValue<float>(out var f) ? f : v.TryGetValue<decimal>(out var m) ? (double)m : v.GetValue<JsonElement>().GetDouble();
    public static bool? Bool(JsonObject s, string k) =>
        s?[k] is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? v.GetValue<bool>() : null;

    /// <summary>Globale Aufloesung (1.0 = SteamVR 100 %) oder null = automatisch.</summary>
    public static double? GlobalScale(JsonObject cfg)
    {
        var sv = Section(cfg, "steamvr");
        return Bool(sv, "supersampleManualOverride") == true ? Num(sv, "supersampleScale") ?? 1.0 : null;
    }

    // ------------------------------------------------------------- Laserstrahl
    static readonly (string Key, string Before)[] Laser = { ("laserLength", "toolsLaserLengthBefore"), ("laserRayWidthScale", "toolsLaserWidthBefore") };

    public static bool LaserHidden(JsonObject cfg) => Laser.All(l => Num(Section(cfg, "dashboard"), l.Key) == 0);

    /// <summary>SteamVRs Laserstrahl (alle Controller) aus- oder wieder einblenden; wirkt erst nach einem SteamVR-Neustart.
    /// Eigene Werte werden beim Ausblenden gemerkt und beim Einblenden zurueckgeschrieben, sonst gilt wieder der Standard.</summary>
    public static void HideLaser(JsonObject cfg, bool hide)
    {
        var dash = Section(cfg, "dashboard", true);
        var own = Section(cfg, "playstation_vr2_ex", true);
        foreach (var (key, before) in Laser)
        {
            if (hide)
            {
                if (Num(dash, key) is double old && old != 0) own[before] = old;
                dash[key] = 0.0;
            }
            else
            {
                if (Num(own, before) is double old) dash[key] = old; else dash.Remove(key);
                own.Remove(before);
            }
        }
    }

    public static bool IsGameKey(string k) => k.StartsWith("steam.app.") || k.StartsWith("system.generated.");

    // ------------------------------------------------------------- Aendern
    public sealed record Change(bool Remove, string Section, string Key, JsonNode Value);

    public static List<Change> Diff(JsonObject oldCfg, JsonObject newCfg)
    {
        var list = new List<Change>();
        foreach (var (sec, node) in newCfg)
        {
            if (node is not JsonObject ns) continue;
            var os = oldCfg[sec] as JsonObject;
            foreach (var (k, v) in ns)
            {
                if (v is JsonObject || v is JsonArray) continue;
                if (!Same(os?[k], v)) list.Add(new Change(false, sec, k, v));
            }
            if (os != null) foreach (var (k, _) in os) if (!ns.ContainsKey(k)) list.Add(new Change(true, sec, k, null));
        }
        return list;
    }

    static bool Same(JsonNode a, JsonNode b)
    {
        if (a == null || b == null) return a == null && b == null;
        if (a is JsonValue va && b is JsonValue vb)
        {
            var ka = va.GetValueKind(); var kb = vb.GetValueKind();
            if (ka == JsonValueKind.Number && kb == JsonValueKind.Number) return Math.Abs(D(va) - D(vb)) < 1e-4;
        }
        return a.ToJsonString() == b.ToJsonString();
    }

    static readonly object UpdateGate = new();

    /// <summary>Wert sofort an das laufende SteamVR geben (null = Eintrag entfernen) – ohne Sicherung, fuer Reglerbewegungen und Testimpulse.</summary>
    public static void SetLive(string section, string key, JsonNode value)
    {
        lock (UpdateGate)
        {
            if (!VrLink.Acquire(out var err)) throw new InvalidOperationException("Keine Verbindung zu SteamVR: " + err);
            try { ApplyLive(new Change(value == null, section, key, value)); }
            finally { VrLink.Release(); }
        }
    }

    /// <summary>Wendet eine Aenderung an. Gibt die Zahl geaenderter Werte zurueck (0 = schon so).
    /// Gesperrt: Hotkeys und Regler koennen gleichzeitig aendern – sonst ginge eine Aenderung verloren.</summary>
    public static int Update(string reason, Action<JsonObject> mutate)
    {
        lock (UpdateGate) return UpdateCore(reason, mutate);
    }

    static int UpdateCore(string reason, Action<JsonObject> mutate)
    {
        var oldCfg = Read();
        var newCfg = Read();
        mutate(newCfg);
        var changes = Diff(oldCfg, newCfg);
        if (changes.Count == 0) { AppLog.Info("Bereits so eingestellt – keine Änderung nötig."); return 0; }
        Backups.Create(reason);
        if (SteamVr.Running)
        {
            if (!VrLink.Acquire(out var err)) throw new InvalidOperationException("Keine Verbindung zu SteamVR: " + err);
            try { foreach (var c in changes) ApplyLive(c); }
            finally { VrLink.Release(); }
            WaitForFile(changes);
            AppLog.Info($"{changes.Count} Einstellung(en) live an SteamVR übergeben.");
        }
        else
        {
            // Atomar schreiben: erst Nachbardatei, dann ersetzen – nie eine halb geschriebene steamvr.vrsettings
            var tmp = SteamVr.SettingsFile + $".psvr2tools-{Environment.ProcessId}.tmp";
            File.WriteAllText(tmp, newCfg.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, SteamVr.SettingsFile, true);
            AppLog.Info($"{changes.Count} Einstellung(en) in die SteamVR-Datei geschrieben.");
        }
        return changes.Count;
    }

    static readonly HashSet<string> FloatKeys = new() { "supersampleScale", "worldScale", "analogGain", "turnOffScreensTimeout", "turnOffControllersTimeout",
        "laserLength", "laserRayWidthScale", "toolsLaserLengthBefore", "toolsLaserWidthBefore" };

    static void ApplyLive(Change c)
    {
        int err;
        if (c.Remove) err = OpenVR.RemoveKey(c.Section, c.Key);
        else
        {
            var v = (JsonValue)c.Value;
            switch (v.GetValueKind())
            {
                case JsonValueKind.True: case JsonValueKind.False: err = OpenVR.SetBool(c.Section, c.Key, v.GetValue<bool>()); break;
                case JsonValueKind.Number:
                    var d = D(v);
                    // Ganzzahl nur, wenn der Wert als int/long vorliegt; als double erzeugte Werte (z.B. 1.0) bleiben Kommazahl
                    bool isInt = !FloatKeys.Contains(c.Key) && (v.TryGetValue<int>(out _) || v.TryGetValue<long>(out _));
                    err = isInt ? OpenVR.SetInt(c.Section, c.Key, (int)d) : OpenVR.SetFloat(c.Section, c.Key, (float)d);
                    break;
                default: AppLog.Warn($"{c.Section}/{c.Key}: Typ nicht unterstützt – übersprungen."); return;
            }
        }
        if (err != 0) throw new InvalidOperationException($"SteamVR lehnt {c.Section}/{c.Key} ab (Fehler {err}).");
    }

    static void WaitForFile(List<Change> changes)
    {
        var until = DateTime.Now.AddSeconds(5);
        while (DateTime.Now < until)
        {
            Thread.Sleep(200);
            try
            {
                var now = Read();
                bool ok = changes.All(c =>
                {
                    var s = now[c.Section] as JsonObject;
                    return c.Remove ? s == null || !s.ContainsKey(c.Key) : s != null && Same(s[c.Key], c.Value);
                });
                if (ok) return;
            }
            catch { }
        }
    }
}
