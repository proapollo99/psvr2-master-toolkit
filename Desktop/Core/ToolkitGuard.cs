using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace FramePacer.Core;

public enum TkState { Eigenbau, Offiziell, ErsetztGleicheSony, SonyNeu, FehltOrig, Unbekannt }

public sealed record TkStatus(TkState State, string Text, Level Level, bool CanReinstall);

/// <summary>Waechter fuer den PSVR2-Toolkit-Treiber: erkennt, ob Steam (Update/Dateipruefung der "PlayStation VR2 App")
/// den Eigenbau durch Sonys Original ersetzt hat, und setzt ihn auf Wunsch wieder ein.
/// Hat Sony den Treiber wirklich aktualisiert, wird NICHT automatisch eingesetzt (die Toolkit-Hooks passen dann nicht).</summary>
public static class ToolkitGuard
{
    public static string BinDir => Path.Combine(SteamVr.SteamPath, @"steamapps\common\PlayStation VR2 App\SteamVR_Plug-In\bin\win64");
    static string Driver => Path.Combine(BinDir, "driver_playstation_vr2.dll");
    static string Orig => Path.Combine(BinDir, "driver_playstation_vr2_orig.dll");
    static string BuildDir => Path.Combine(Paths.Root, "Toolkit-Eigenbau");
    /// <summary>Eigenbau-Treiber: selbst gebaut (Entwicklungsordner) oder vom Installer abgelegt.</summary>
    public static string EigenbauDll
    {
        get
        {
            var built = Path.Combine(BuildDir, @"PSVR2Toolkit\out\build\relwithdebinfo\bin\driver_playstation_vr2.dll");
            var shipped = Path.Combine(BuildDir, @"Treiber\driver_playstation_vr2.dll");
            return File.Exists(built) ? built : shipped;
        }
    }
    /// <summary>Original-Treiber (PSVR2Toolkit von BnuuySolutions), passend zu den mitgelieferten CAPI-Dateien.</summary>
    static string OfficialZip => Path.Combine(BuildDir, @"Offiziell\PSVR2TK.zip");
    /// <summary>Sony-Treiber, fuer den beide Toolkit-Treiber gebaut sind (wie in Installieren.ps1).</summary>
    const string SonyHash = "AA0E1202420FE0014D8CC0634EFD02BA23F7C292EA9099D7BEFB09B4CCFD77E6";
    const string OfficialUrl = "https://github.com/BnuuySolutions/PSVR2Toolkit/releases/download/v1.0.0-experimental-4/PSVR2TK-win64-Windows.zip";
    const string OfficialZipHash = "43496B11BD9056C00FF91E51A0B8A4929025C1C078295597A9D7113BEBE3DF68";
    /// <summary>Ist der Original-Treiber aktiv? Dann wirken unsere Zusatzfunktionen nicht.</summary>
    public static bool Official => Check().State == TkState.Offiziell;
    static string StateFile => Path.Combine(BuildDir, "installiert.json");

    sealed class Installed { public string EigenbauHash { get; set; } public string OrigHash { get; set; } public string Datum { get; set; } }

    static string _cacheKey;
    static TkStatus _cache;

    static string Hash(string f)
    {
        using var s = SteamVr.OpenShared(f);
        return Convert.ToHexString(SHA256.HashData(s));
    }

    static string Signer(string f)
    {
#pragma warning disable SYSLIB0057 // liest nur den Namen des Signierers aus der Datei
        try { return X509Certificate.CreateFromSignedFile(f).Subject; } catch { return ""; }
#pragma warning restore SYSLIB0057
    }

    static Installed Load() { try { return JsonSerializer.Deserialize<Installed>(File.ReadAllText(StateFile)); } catch { return null; } }

    /// <summary>Merkt sich den aktuell installierten Eigenbau und Sonys Original als "bekannt gut".</summary>
    public static void Register()
    {
        if (!File.Exists(Driver) || !File.Exists(Orig)) return;
        var st = new Installed { EigenbauHash = Hash(Driver), OrigHash = Hash(Orig), Datum = DateTime.Now.ToString("s") };
        Directory.CreateDirectory(BuildDir);
        File.WriteAllText(StateFile, JsonSerializer.Serialize(st, new JsonSerializerOptions { WriteIndented = true }));
        _cache = null;
    }

    public static TkStatus Check()
    {
        try
        {
            if (!File.Exists(Driver)) return new(TkState.Unbekannt, "PlayStation VR2 App nicht gefunden.", Level.Warn, false);
            // Zwischenspeicher nur, solange Ordner, Treiber und Original unveraendert sind
            var fi = new FileInfo(Driver); var fo = new FileInfo(Orig);
            var key = $"{BinDir}|{fi.LastWriteTimeUtc.Ticks}|{fi.Length}|{(fo.Exists ? fo.LastWriteTimeUtc.Ticks + "/" + fo.Length : "-")}|{File.GetLastWriteTimeUtc(EigenbauDll).Ticks}|{File.GetLastWriteTimeUtc(StateFile).Ticks}";
            if (_cache != null && key == _cacheKey) return _cache;
            var st = CheckCore();
            (_cache, _cacheKey) = (st, key);   // Schluessel erst mit fertigem Ergebnis: Check laeuft auch im Hintergrund
            return st;
        }
        catch (Exception ex) { return new(TkState.Unbekannt, "Toolkit-Prüfung fehlgeschlagen: " + ex.Message, Level.Warn, false); }
    }

    static TkStatus CheckCore()
    {
        var inst = Load();
        var signer = Signer(Driver);
        bool sony = signer.Contains("Sony Interactive Entertainment");
        if (!sony && !File.Exists(Orig)) return new(TkState.FehltOrig, "Toolkit-Treiber da, aber Sonys Original (driver_playstation_vr2_orig.dll) fehlt – SteamVR findet die Brille so nicht.", Level.Bad, false);
        if (sony)
        {
            // Steam hat Sonys Treiber an die Stelle des Toolkits gesetzt (Update oder Dateipruefung)
            var h = Hash(Driver);
            if (inst?.OrigHash != null && h == inst.OrigHash && File.Exists(EigenbauDll))
                return new(TkState.ErsetztGleicheSony, "Steam hat den Toolkit-Treiber durch Sonys Original ersetzt (gleiche Sony-Version). Ohne Toolkit: kein Eye-Tracking, schlechteres Controller-Tracking.", Level.Bad, true);
            return new(TkState.SonyNeu, "Sony hat den PSVR2-Treiber aktualisiert – das Toolkit ist aus. Erst einsetzen, wenn das PSVR2 Toolkit die neue Version unterstützt (Hooks passen sonst nicht).", Level.Bad, false);
        }
        var hash = Hash(Driver);
        // Auch ohne (aktuellen) Merkzettel erkennen, z. B. wenn die App direkt nach einem Tausch beendet wurde
        if (hash == inst?.EigenbauHash || (File.Exists(EigenbauDll) && hash == Hash(EigenbauDll)))
        {
            bool origOk = inst?.OrigHash == null || Hash(Orig) == inst.OrigHash;
            // Neuer gebauter Eigenbau vorhanden (z. B. mit Feinabstimmung)? Dann darf aktualisiert werden.
            bool newer = File.Exists(EigenbauDll) && Hash(EigenbauDll) != hash;
            return origOk ? new(TkState.Eigenbau, newer ? "Gemoddeter Treiber aktiv – eine neuere Version liegt bereit." : "Gemoddeter Treiber aktiv (neuester Stand, CAPI offiziell).", Level.Ok, newer)
                          : new(TkState.SonyNeu, "Sonys Original-Treiber hat sich geändert – das Toolkit passt evtl. nicht mehr. Bei Problemen Toolkit aktualisieren.", Level.Warn, false);
        }
        if (signer.Contains("SignPath")) return new(TkState.Offiziell, "Offizielles PSVR2 Toolkit aktiv.", Level.Ok, false);
        return new(TkState.Unbekannt, "Unbekannter Toolkit-Treiber aktiv.", Level.Info, false);
    }

    /// <summary>Setzt den Eigenbau (wieder) ein bzw. aktualisiert ihn – nur wenn Sonys Treiber unveraendert ist. SteamVR wird dafuer kurz beendet.</summary>
    public static Task Reinstall() => DriverFiles.Exclusive(async () =>
    {
        var st = Check();
        if (!st.CanReinstall) throw new InvalidOperationException("Wiedereinsetzen ist in diesem Zustand nicht sicher: " + st.Text);
        await Swap(File.ReadAllBytes(EigenbauDll), () => Check().CanReinstall);
        Register();   // neuen Eigenbau und Sonys Original als "bekannt gut" merken
        AppLog.Ok("Gemoddeter Treiber wieder eingesetzt.");
    });

    /// <summary>Umschalten geht nur, solange Sonys Original genau die bekannte Version ist.</summary>
    static bool CanSwitch() =>
        Check().State is TkState.Eigenbau or TkState.Offiziell or TkState.ErsetztGleicheSony
        && File.Exists(Orig) && Hash(Orig) == SonyHash;

    /// <summary>Wechselt zwischen Original-Toolkit und gemoddetem Treiber. Der bisherige Treiber wird vorher gesichert.</summary>
    public static Task Use(bool official) => DriverFiles.Exclusive(async () =>
    {
        if (!CanSwitch()) throw new InvalidOperationException("Umschalten ist nicht sicher (Sony-Treiber nicht die unterstützte Version oder unbekannter Zustand): " + Check().Text);
        if (!official && !File.Exists(EigenbauDll)) throw new InvalidOperationException("Gemoddeter Treiber fehlt: " + EigenbauDll);
        // Erst pruefen und vollstaendig einlesen, dann SteamVR beenden
        var driver = official ? await OfficialDriver() : File.ReadAllBytes(EigenbauDll);
        if (official && Load()?.OrigHash == null) Register();   // Sonys Version merken, solange der gemoddete Treiber noch da ist
        await Swap(driver, CanSwitch);
        if (!official) Register();
        AppLog.Ok(official ? "Original-Treiber (PSVR2 Toolkit) eingesetzt." : "Gemoddeter Treiber eingesetzt.");
    });

    /// <summary>Original-Treiber aus dem gespeicherten Paket; die Pruefsumme wird bei jedem Einsetzen geprueft.</summary>
    static async Task<byte[]> OfficialDriver()
    {
        if (!File.Exists(OfficialZip))
        {
            AppLog.Info("Original-Treiber wird von GitHub geladen ...");
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            var zip = await http.GetByteArrayAsync(OfficialUrl);
            DriverFiles.FromVerifiedZip(zip, OfficialZipHash);   // nur Geprueftes speichern
            Directory.CreateDirectory(Path.GetDirectoryName(OfficialZip));
            File.WriteAllBytes(OfficialZip + ".neu", zip);
            File.Move(OfficialZip + ".neu", OfficialZip, true);
        }
        try { return DriverFiles.FromVerifiedZip(File.ReadAllBytes(OfficialZip), OfficialZipHash); }
        catch (InvalidDataException) { File.Delete(OfficialZip); throw; }   // naechster Versuch laedt neu
    }

    static async Task Swap(byte[] driver, Func<bool> stillSafe)
    {
        bool wasRunning = SteamVr.Running;
        if (wasRunning) { AppLog.Info("SteamVR wird für den Toolkit-Tausch beendet ..."); await SteamVr.Stop(); }
        try
        {
            await Task.Run(() =>
            {
                if (SteamVr.Running) throw new InvalidOperationException("SteamVR läuft noch – Treiber nicht getauscht. SteamVR beenden und erneut versuchen.");
                // Waehrend SteamVR beendet wurde, kann Steam den Treiber aktualisiert haben
                if (!stillSafe()) throw new InvalidOperationException("Treiber hat sich inzwischen geändert – nicht getauscht.");
                var bk = Path.Combine(Paths.Backups, $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss-fff}_vor-toolkit-wechsel");
                Directory.CreateDirectory(bk);
                File.Copy(Driver, Path.Combine(bk, "driver_playstation_vr2.dll"));
                // Gesichert, jetzt einsetzen: erst daneben kopieren, dann in einem Schritt tauschen –
                // bei Fehler (Platte voll, SteamVR inzwischen gestartet) bleibt der alte Treiber vollstaendig
                File.WriteAllBytes(Driver + ".neu", driver);
                File.Move(Driver + ".neu", Driver, true);
            });
            _cache = null;
        }
        finally { if (wasRunning) await SteamVr.Restart(); }   // auch nach einem Fehler nicht beendet zuruecklassen
    }
}
