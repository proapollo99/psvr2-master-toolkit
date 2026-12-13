using FramePacer;

namespace FramePacer.Core;

/// <summary>Zustand eines Geraets fuer die Statussymbole (wie im SteamVR-Statusfenster).</summary>
public enum DevState { Off, Standby, Idle, NoTracking, Active }

public sealed record DeviceInfo(string Name, DevState State, string Detail, float Battery, bool Charging)
{
    public bool HasBattery => !float.IsNaN(Battery);
    public static DeviceInfo Off(string name, string why) => new(name, DevState.Off, why, float.NaN, false);
}

public sealed record DeviceSnapshot(DeviceInfo Hmd, DeviceInfo Left, DeviceInfo Right);

/// <summary>Liest alle paar Sekunden Brille und Controller aus SteamVR. Haelt dafuer eine
/// Hintergrund-Verbindung, solange SteamVR laeuft (verbindet nie im UI-Thread, startet SteamVR nie).</summary>
public static class DeviceMonitor
{
    const int PropCharging = 1011, PropBattery = 1012, PropModel = 1001;
    static bool _held;
    static readonly object Gate = new();   // Poll und Release koennen aus verschiedenen Threads kommen

    public static DeviceSnapshot Poll()
    {
        lock (Gate) return PollCore();
    }

    static DeviceSnapshot PollCore()
    {
        if (!SteamVr.Running || SteamVr.NamespaceBroken)
        {
            ReleaseCore();
            var why = SteamVr.Running ? "SteamVR hängt" : "SteamVR beendet";
            return new(DeviceInfo.Off("Brille", why), DeviceInfo.Off("Links", why), DeviceInfo.Off("Rechts", why));
        }
        if (!_held)
        {
            if (!VrLink.Acquire(out var err)) { var w = "keine Verbindung zu SteamVR"; return new(DeviceInfo.Off("Brille", w), DeviceInfo.Off("Links", w), DeviceInfo.Off("Rechts", w)); }
            _held = true;
        }
        try
        {
            if (!OpenVR.SystemAvailable) throw new InvalidOperationException("IVRSystem fehlt");
            var poses = OpenVR.GetPoses();
            DeviceInfo hmd = DeviceInfo.Off("Brille", "nicht verbunden"), left = DeviceInfo.Off("Links", "aus"), right = DeviceInfo.Off("Rechts", "aus");
            for (uint i = 0; i < OpenVR.MaxDevices; i++)
            {
                int cls = OpenVR.DeviceClass(i);
                if (cls == 1) hmd = Read("Brille", i, poses[i], false);
                else if (cls == OpenVR.ClassController)
                {
                    int role = OpenVR.ControllerRole(i);
                    var model = OpenVR.PropString(i, PropModel);
                    bool isLeft = role == 1 || (role != 2 && model.Contains("Left"));
                    var d = Read(isLeft ? "Links" : "Rechts", i, poses[i], true);
                    if (isLeft) left = d; else right = d;
                }
            }
            // Brille im Standby: der PSVR2-Treiber legt die Controller nach ca. 1 Minute schlafen (sie wachen nicht von selbst auf)
            if (hmd.State == DevState.Standby)
            {
                const string sleep = "schläft – Brille im Standby. Zum Aufwecken PS-Taste drücken.";
                if (left.State == DevState.Off) left = left with { State = DevState.Standby, Detail = sleep };
                if (right.State == DevState.Off) right = right with { State = DevState.Standby, Detail = sleep };
            }
            return new(hmd, left, right);
        }
        catch (Exception ex)
        {
            ReleaseCore();
            var w = "Fehler: " + ex.Message;
            return new(DeviceInfo.Off("Brille", w), DeviceInfo.Off("Links", w), DeviceInfo.Off("Rechts", w));
        }
    }

    static DeviceInfo Read(string name, uint i, DevicePose p, bool battery)
    {
        float bat = battery ? OpenVR.PropFloat(i, PropBattery) : float.NaN;
        bool chg = battery && OpenVR.PropBool(i, PropCharging);
        if (p.DeviceIsConnected == 0) return new(name, DevState.Off, battery ? "aus / nicht verbunden" : "nicht verbunden", float.NaN, false);
        int act = OpenVR.ActivityLevel(i);
        bool tracked = p.PoseIsValid != 0 && p.TrackingResult == OpenVR.TrackingOk;
        if (act == 3) return new(name, DevState.Standby, "Standby", bat, chg);
        if (!battery)   // Brille: Aktivitaet kommt vom Annaeherungssensor
        {
            if (act is 0 or 4) return new(name, DevState.Idle, "verbunden, nicht aufgesetzt", bat, chg);
            return new(name, tracked ? DevState.Active : DevState.NoTracking, tracked ? "aktiv – aufgesetzt, Tracking OK" : "aktiv – kein Tracking", bat, chg);
        }
        if (!tracked) return new(name, DevState.NoTracking, "verbunden, Kameras sehen ihn nicht", bat, chg);
        return new(name, act is 0 or 4 ? DevState.Idle : DevState.Active, act is 0 or 4 ? "verbunden, liegt still" : "aktiv – Tracking OK", bat, chg);
    }

    public static void Release()
    {
        lock (Gate) ReleaseCore();
    }

    static void ReleaseCore()
    {
        if (!_held) return;
        _held = false;
        VrLink.Release();
    }
}
