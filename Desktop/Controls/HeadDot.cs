using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using FramePacer.Core;

namespace FramePacer.App.Controls;

/// <summary>Punkt in der Blickmitte für Spiele, Apps und das SteamVR-Menü (dort näher, sonst liegt er hinter dem Menü).
/// Auch im nicht freigegebenen Spiel sichtbar; die Freigabe sperrt nur das Auslösen (Treiber).
/// dort bleibt unserer aus – nie zwei Punkte. Nur wenn beide Controller aus sind und Verweil-Klick oder Lidschlag-Befehle an sind.</summary>
public static class HeadDot
{
    const int Px = 64;
    static ulong _handle;
    static bool _failed, _shown, _want, _on, _show = true;
    const float DotM = 0.014f, RingM = 0.06f, FarM = 1.3f;   // Breite bei FarM
    const float MenuM = 0.95f, GapM = 0.03f;                // Menü ohne gemessene Fläche; Abstand davor
    static float _m = FarM;
    static JsonObject _cfg;
    static MemoryMappedFile _map;
    static MemoryMappedViewAccessor _view;
    static System.Windows.Threading.DispatcherTimer _timer;   // schnell, damit beim Öffnen des Menüs nicht zwei Punkte stehen

    /// <summary>Schlüssel im App-Abschnitt der steamvr.vrsettings: Blinzeln und Verweil-Klick in diesem Spiel erlaubt.</summary>
    public const string GameKey = "psvr2toolsBlick";

    /// <summary>Kein Spiel aktiv, SteamVR-Menü offen oder das laufende Spiel ist freigegeben. Unbekanntes Spiel: gesperrt.</summary>
    public static bool Released(uint scenePid, bool dashboardOpen, string appKey, JsonObject cfg) =>
        scenePid == 0 || dashboardOpen || (appKey != null && cfg?[appKey] is JsonObject game && VrConfig.Bool(game, GameKey) == true);

    public static bool Wanted(DeviceSnapshot s, bool dwell, bool blink) =>
        (dwell || blink) && s.Hmd.State != DevState.Off && s.Left.State == DevState.Off && s.Right.State == DevState.Off;

    /// <summary>Weißer Punkt mit dunklem Rand (RGBA), damit er auf hell und dunkel sichtbar ist.</summary>
    public static byte[] Image()
    {
        var px = new byte[Px * Px * 4];
        for (int y = 0; y < Px; y++)
            for (int x = 0; x < Px; x++)
            {
                double r = Math.Sqrt(Math.Pow(x - (Px - 1) / 2.0, 2) + Math.Pow(y - (Px - 1) / 2.0, 2)) / (Px / 2.0);
                if (r > 0.95) continue;
                byte c = r < 0.6 ? (byte)255 : (byte)0;
                int i = (y * Px + x) * 4;
                px[i] = px[i + 1] = px[i + 2] = c; px[i + 3] = 255;
            }
        return px;
    }

    /// <summary>Nach jeder Geräteabfrage (die Verbindung zu SteamVR hält DeviceMonitor).</summary>
    public static void Update(DeviceSnapshot s)
    {
        try
        {
            _want = _on = false;
            _cfg = VrConfig.Read();
            var c = VrConfig.Section(_cfg, "playstation_vr2_ex");
            bool dwell = VrConfig.Bool(c, "toolsDwellClick") ?? false, blink = VrConfig.Bool(c, "toolsBlinkOn") ?? false;
            _on = dwell || blink;
            _show = VrConfig.Bool(c, "toolsDotShow") ?? false;       // nur die Anzeige, die Freigabe läuft weiter
            _want = _show && Wanted(s, dwell, blink);
        }
        catch (Exception ex) { Warn(ex); }
        if (_timer == null)
        {
            _timer = new() { Interval = TimeSpan.FromMilliseconds(50) };   // auch für den Ladekreis
            _timer.Tick += (_, _) => Apply();
        }
        Apply();
        _timer.IsEnabled = _on;   // auch ohne Punkt: der Treiber braucht die Freigabe laufend
    }

    /// <summary>Freigabe an den Treiber (head_click.cpp): TickCount64 * 4 + Menü offen * 2 + Freigabe. Bleibt sie aus, sperrt er.</summary>
    static void Publish(bool released, bool dashboard)
    {
        _map ??= MemoryMappedFile.CreateOrOpen("PSVR2ToolkitBlick", 2 * sizeof(long));
        _view ??= _map.CreateViewAccessor(0, 2 * sizeof(long));
        _view.Write(0, Environment.TickCount64 * 4 + (dashboard ? 2 : 0) + (released ? 1 : 0));
    }

    public const int RingSteps = 24;
    static ulong _ring;
    static int _ringStep;

    /// <summary>Meldung des Treibers (TickCount64 * 1024 + Promille) in Ringstufen; veraltet = 0.</summary>
    public static int Steps(long driver, long now) =>
        now - driver / 1024 < 500 ? (int)Math.Ceiling(Math.Min(1000, driver % 1024) * RingSteps / 1000.0) : 0;

    /// <summary>Kreisring, ab oben im Uhrzeigersinn bis `fraction` gefüllt (RGBA), mit dunklem Rand.</summary>
    public static byte[] RingImage(double fraction)
    {
        var px = new byte[Px * Px * 4];
        for (int y = 0; y < Px; y++)
            for (int x = 0; x < Px; x++)
            {
                double dx = x - (Px - 1) / 2.0, dy = y - (Px - 1) / 2.0, r = Math.Sqrt(dx * dx + dy * dy) / (Px / 2.0);
                double turn = (Math.Atan2(dx, -dy) / (2 * Math.PI) + 1) % 1;
                if (r < 0.68 || r > 0.98 || turn > fraction) continue;
                byte c = r > 0.74 && r < 0.92 ? (byte)255 : (byte)0;
                int i = (y * Px + x) * 4;
                px[i] = px[i + 1] = px[i + 2] = c; px[i + 3] = 255;
            }
        return px;
    }

    /// <summary>Ladekreis um die Blickmitte, auch im SteamVR-Menü (dort um SteamVRs Punkt).</summary>
    static void ShowRing(int step)
    {
        if (step == _ringStep) return;
        if (step == 0) { OpenVR.OverlayHide(_ring); _ringStep = 0; return; }
        if (_ring == 0) { Create("psvr2tools.kopfring", "PSVR2 Master Toolkit Ladekreis", RingM, 1001, out _ring); Place(_ring, RingM); }
        Upload(_ring, RingImage(step / (double)RingSteps));
        if (_ringStep == 0) OpenVR.OverlayShow(_ring);
        _ringStep = step;
    }

    static void Create(string key, string name, float width, uint order, out ulong handle)
    {
        int e = OpenVR.OverlayCreate(key, name, out handle);
        if (e != 0 || handle == 0) throw new InvalidOperationException("Einblendung abgelehnt (Fehler " + e + ")");
        OpenVR.OverlayWidth(handle, width);
        OpenVR.OverlayFlag(handle, OpenVR.OverlayFlagSortWithNonSceneOverlays, true);
        OpenVR.OverlayFlag(handle, OpenVR.OverlayFlagVisibleInDashboard, true);
        OpenVR.OverlaySortOrder(handle, order);   // über der Anleitungstafel
    }

    /// <summary>Abstand des Punkts im Menü: knapp vor der angeschauten Fläche (dahinter verdeckt sie ihn, viel davor schielt man).
    /// Näher sofort, weiter weg gleitend. Ohne Treffer bleibt der letzte Abstand.</summary>
    public static float Depth(float current, float panel)
    {
        if (current >= FarM) current = MenuM;   // eben erst ins Menü gewechselt
        if (panel <= 0) return current;
        float target = Math.Clamp(panel - GapM, 0.6f, 1.6f);
        return target < current ? target : current + (target - current) * 0.2f;
    }

    /// <summary>Gleich groß im Blick, egal in welchem Abstand.</summary>
    static void Place(ulong handle, float width)
    {
        float m = _m;
        OpenVR.OverlayWidth(handle, width * m / FarM);
        OpenVR.OverlayRelativeTo(handle, 0, new float[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, -m });
    }

    static void Upload(ulong handle, byte[] img)
    {
        var pin = GCHandle.Alloc(img, GCHandleType.Pinned);
        try { OpenVR.OverlayRaw(handle, pin.AddrOfPinnedObject(), Px, Px); }
        finally { pin.Free(); }
    }

    static void Warn(Exception ex)
    {
        if (!_failed) AppLog.Warn("Punkt in der Brille: " + ex.Message);
        _failed = true;
    }

    static void Apply()
    {
        try
        {
            if (!OpenVR.Connected || !OpenVR.OverlayAvailable) { _handle = _ring = 0; _shown = false; _ringStep = 0; return; }
            bool dashboard = false, released = false;
            if (_on)
            {
                dashboard = OpenVR.DashboardVisible();
                uint pid = OpenVR.SceneProcessIdApps();
                released = Released(pid, dashboard, pid == 0 || dashboard ? null : OpenVR.AppKeyByPid(pid), _cfg);
                Publish(released, dashboard);
            }
            float m = dashboard ? Depth(_m, OpenVR.MenuDistance()) : FarM;
            if (Math.Abs(m - _m) > 0.004f)
            {
                _m = m;
                if (_handle != 0) Place(_handle, DotM);
                if (_ring != 0) Place(_ring, RingM);
            }
            ShowRing(_on && _show ? Steps(_view.ReadInt64(sizeof(long)), Environment.TickCount64) : 0);
            if (!_want)
            {
                if (_shown) OpenVR.OverlayHide(_handle);
                _shown = false;
                return;
            }
            if (_shown) return;
            Create("psvr2tools.kopfpunkt", "PSVR2 Master Toolkit Punkt", DotM, 1000, out _handle);
            Place(_handle, DotM);
            Upload(_handle, Image());
            OpenVR.OverlayShow(_handle);
            _shown = true;
            _failed = false;
        }
        catch (Exception ex) { Warn(ex); }
    }
}
