using FramePacer;

namespace FramePacer.Core;

/// <summary>Prueft Eye-Tracking: (1) meldet SteamVR Blicksteuerung fuer OpenXR-Spiele, (2) liefert die Toolkit-CAPI Blickdaten.</summary>
public static class EyeCheck
{
    const int PropSupportsXrEyeGaze = 6009;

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
        if (!ToolkitApi.Acquire()) return (Level.Bad, "Blickdaten (Toolkit-CAPI): " + ToolkitApi.LastError);
        try
        {
            if (!ToolkitApi.DriverActive) return (Level.Bad, "Blickdaten (Toolkit-CAPI): Toolkit-Treiber nicht aktiv.");
            int okCount = 0; bool data = false;
            for (int i = 0; i < 5; i++)
                if (ToolkitApi.ReadGaze(500) is { } g) { okCount++; data |= g.Frame != 0 || g.Left.DirValid || g.Right.DirValid || g.LensL != 0; }
            return okCount >= 4 && data ? (Level.Ok, $"Blickdaten (Toolkit-CAPI): kommen an ({okCount}/5 Abfragen).")
                                        : (Level.Warn, $"Blickdaten (Toolkit-CAPI): unvollständig ({okCount}/5 Abfragen) – Brille aufgesetzt?");
        }
        finally { ToolkitApi.Release(); }
    }
}
