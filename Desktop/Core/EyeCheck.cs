using System.IO;
using System.Runtime.InteropServices;
using FramePacer;

namespace FramePacer.Core;

/// <summary>Prueft Eye-Tracking: (1) meldet SteamVR Blicksteuerung fuer OpenXR-Spiele, (2) liefert die Toolkit-CAPI Blickdaten.</summary>
public static class EyeCheck
{
    const int PropSupportsXrEyeGaze = 6009;

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);
    [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr mod, string name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InitD();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] delegate bool ActiveD();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] delegate bool GazeD(IntPtr buf, uint timeoutMs);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void DeinitD();

    /// <summary>SteamVR: unterstuetzt die Brille Blicksteuerung fuer OpenXR (XR_EXT_eye_gaze_interaction)?</summary>
    public static (Level, string) SteamVrGaze()
    {
        if (!VrLink.Acquire(out var err)) return (Level.Warn, "Eye-Tracking (SteamVR): keine Verbindung – " + err);
        try
        {
            if (!OpenVR.SystemAvailable) return (Level.Warn, "Eye-Tracking (SteamVR): Geräteabfrage nicht verfügbar.");
            bool ok = OpenVR.PropBool(0, PropSupportsXrEyeGaze);
            return ok ? (Level.Ok, "Eye-Tracking für OpenXR-Spiele: von SteamVR gemeldet (z. B. iRacing Foveated).")
                      : (Level.Bad, "Eye-Tracking für OpenXR-Spiele: NICHT gemeldet – Toolkit aktiv? Brille richtig verbunden?");
        }
        finally { VrLink.Release(); }
    }

    /// <summary>Toolkit-CAPI: kommen echte Blickdaten an? (fuer das Foveated-Modul und andere Programme)</summary>
    public static (Level, string) ToolkitGaze()
    {
        var dll = Path.Combine(ToolkitGuard.BinDir, "psvr2_toolkit_capi.dll");
        if (!File.Exists(dll)) return (Level.Warn, "Blickdaten (Toolkit-CAPI): psvr2_toolkit_capi.dll nicht gefunden.");
        var h = LoadLibraryExW(dll, IntPtr.Zero, 0x8);   // LOAD_WITH_ALTERED_SEARCH_PATH: Abhaengigkeiten aus dem Toolkit-Ordner
        if (h == IntPtr.Zero) return (Level.Warn, "Blickdaten (Toolkit-CAPI): DLL konnte nicht geladen werden (Fehler " + Marshal.GetLastWin32Error() + ").");
        T Fn<T>(string n) where T : class { var p = GetProcAddress(h, n); return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(p) as T; }
        var init = Fn<InitD>("psvr2_toolkit_init"); var active = Fn<ActiveD>("psvr2_toolkit_get_driver_active");
        var gaze = Fn<GazeD>("psvr2_toolkit_gaze_status"); var deinit = Fn<DeinitD>("psvr2_toolkit_deinit");
        if (init == null || gaze == null) return (Level.Warn, "Blickdaten (Toolkit-CAPI): Funktionen fehlen (andere Toolkit-Version?).");
        var buf = Marshal.AllocHGlobal(8192);
        bool inited = false;
        try
        {
            inited = init() == 0;
            if (!inited) return (Level.Bad, "Blickdaten (Toolkit-CAPI): Verbindung zum Toolkit-Treiber fehlgeschlagen.");
            bool drv = active?.Invoke() ?? true;
            int okCount = 0;
            for (int i = 0; i < 5; i++) { for (int b = 0; b < 8192; b++) Marshal.WriteByte(buf, b, 0); if (gaze(buf, 500)) okCount++; }
            bool data = false; for (int b = 0; b < 512 && !data; b++) data = Marshal.ReadByte(buf, b) != 0;
            if (!drv) return (Level.Bad, "Blickdaten (Toolkit-CAPI): Toolkit-Treiber nicht aktiv.");
            return okCount >= 4 && data ? (Level.Ok, $"Blickdaten (Toolkit-CAPI): kommen an ({okCount}/5 Abfragen).")
                                        : (Level.Warn, $"Blickdaten (Toolkit-CAPI): unvollständig ({okCount}/5 Abfragen) – Brille aufgesetzt?");
        }
        catch (Exception ex) { return (Level.Warn, "Blickdaten (Toolkit-CAPI): " + ex.Message); }
        finally { try { if (inited) deinit?.Invoke(); } catch { } Marshal.FreeHGlobal(buf); }
    }
}
