using System.IO;
using System.Text.Json;

namespace FramePacer.Core;

/// <summary>Zentrieren und Ausrichten des Spielers im virtuellen Raum ueber die offizielle SteamVR-Raumkalibrierung
/// (IVRChaperoneSetup): Blickrichtung, Position, Hoehe und Neigung des Bodens. Wirkt fuer alle Spiele (stehend und sitzend).
/// Vor jeder Aenderung wird der bisherige Stand gemerkt und als Datei gesichert – „Rückgängig“ stellt ihn exakt wieder her.</summary>
public static class Recenter
{
    // 3x4-Matrizen zeilenweise: [r00 r01 r02 tx | r10 r11 r12 ty | r20 r21 r22 tz]
    static float[] Mul(float[] a, float[] b)
    {
        var r = new float[12];
        for (int i = 0; i < 3; i++)
        {
            for (int j = 0; j < 3; j++) r[i * 4 + j] = a[i * 4] * b[j] + a[i * 4 + 1] * b[4 + j] + a[i * 4 + 2] * b[8 + j];
            r[i * 4 + 3] = a[i * 4] * b[3] + a[i * 4 + 1] * b[7] + a[i * 4 + 2] * b[11] + a[i * 4 + 3];
        }
        return r;
    }
    static float[] Translate(double x, double y, double z) => new float[] { 1, 0, 0, (float)x, 0, 1, 0, (float)y, 0, 0, 1, (float)z };
    static float[] RotY(double rad) { float c = (float)Math.Cos(rad), s = (float)Math.Sin(rad); return new float[] { c, 0, s, 0, 0, 1, 0, 0, -s, 0, c, 0 }; }
    static float[] RotAxis(double ax, double ay, double az, double rad)
    {
        double c = Math.Cos(rad), s = Math.Sin(rad), t = 1 - c;
        return new float[]
        {
            (float)(t*ax*ax + c),    (float)(t*ax*ay - s*az), (float)(t*ax*az + s*ay), 0,
            (float)(t*ax*ay + s*az), (float)(t*ay*ay + c),    (float)(t*ay*az - s*ax), 0,
            (float)(t*ax*az - s*ay), (float)(t*ay*az + s*ax), (float)(t*az*az + c),    0,
        };
    }

    public sealed record Snapshot(float[] Standing, float[] Seated, DateTime Time, string What);
    static readonly Stack<Snapshot> Undo = new();
    public static int UndoCount => Undo.Count;
    public static string LastError { get; private set; }

    internal static string ChaperoneFile => Path.Combine(SteamVr.SteamPath, "config", "playstation_vr2", "chaperone_info.vrchap");

    /// <summary>Kopfpose (stehender Raum) und deren waagrechte Blickrichtung.</summary>
    static (double x, double y, double z, double yaw)? Head()
    {
        var p = FramePacer.OpenVR.GetPoses(1)[0];
        if (p.PoseIsValid == 0) return null;
        double fx = -p.M02, fz = -p.M22;
        if (Math.Abs(fx) + Math.Abs(fz) < 1e-4) return null;
        return (p.X, p.Y, p.Z, Math.Atan2(-fx, -fz));
    }

    /// <summary>Wendet eine Aenderung an: neuer Raum = alter Raum * T (T in Koordinaten des alten stehenden Raums).</summary>
    static readonly object Gate = new();   // Hotkeys laufen parallel im Hintergrund: nie zwei Aenderungen gleichzeitig

    static bool Apply(string what, Func<float[]> standingT, Func<float[]> seatedT = null)
    {
        lock (Gate) return ApplyCore(what, standingT, seatedT);
    }

    static bool ApplyCore(string what, Func<float[]> standingT, Func<float[]> seatedT)
    {
        LastError = null;
        if (!VrLink.Acquire(out var err)) { LastError = err; return false; }
        try
        {
            if (!FramePacer.OpenVR.ChaperoneSetupAvailable || !FramePacer.OpenVR.SystemAvailable) { LastError = "SteamVR bietet die Raumkalibrierung nicht an."; return false; }
            FramePacer.OpenVR.ChsRevert();
            var st = FramePacer.OpenVR.ChsGetStanding(); var se = FramePacer.OpenVR.ChsGetSeated();
            if (st == null) { LastError = "SteamVR liefert keine Raumkalibrierung (Raum noch nicht eingerichtet?)."; return false; }
            var t = standingT();
            if (t == null) { LastError ??= "Brille wird gerade nicht getrackt – aufsetzen und umschauen, dann erneut."; return false; }
            BackupFile(what);
            Undo.Push(new Snapshot(st, se, DateTime.Now, what));
            FramePacer.OpenVR.ChsSetStanding(Mul(st, t));
            if (seatedT != null && se != null) { var ts = seatedT(); if (ts != null) FramePacer.OpenVR.ChsSetSeated(Mul(st, ts)); }
            if (!FramePacer.OpenVR.ChsCommit()) { LastError = "SteamVR hat die neue Ausrichtung nicht übernommen."; Undo.Pop(); return false; }
            AppLog.Ok("Ausrichtung: " + what);
            return true;
        }
        catch (Exception ex) { LastError = ex.Message; return false; }
        finally { VrLink.Release(); }
    }

    static DateTime _lastBackup = DateTime.MinValue;
    static readonly TimeSpan BackupPause = TimeSpan.FromMinutes(5);   // hoechstens eine Ausrichtungs-Sicherung je 5 min

    static void BackupFile(string what)
    {
        try
        {
            if (!File.Exists(ChaperoneFile)) return;
            // Hoechstens eine Sicherung je 5 min (der Stand vor einer Serie von Tastendruecken zaehlt) – nicht bei jedem Zentimeter
            if (DateTime.Now - _lastBackup < BackupPause) return;
            var dir = Path.Combine(Paths.Backups, $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss-fff}_ausrichtung");
            Directory.CreateDirectory(dir);
            File.Copy(ChaperoneFile, Path.Combine(dir, Backups.ChaperoneName), true);
            _lastBackup = DateTime.Now;
        }
        catch { }
    }

    /// <summary>Hier zentrieren: Spieler steht in der Raummitte und schaut nach „vorne“. Höhe bleibt. Sitzende Spiele: Kopf = Nullpunkt.</summary>
    public static bool CenterHere() => Apply("zentriert (Position und Blickrichtung)", () =>
    {
        var h = Head(); if (h == null) return null;
        return Mul(Translate(h.Value.x, 0, h.Value.z), RotY(h.Value.yaw));
    }, () =>
    {
        var h = Head(); if (h == null) return null;
        return Mul(Translate(h.Value.x, h.Value.y, h.Value.z), RotY(h.Value.yaw));
    });

    /// <summary>Nur Blickrichtung: dreht den Raum um den Spieler (Position bleibt).</summary>
    public static bool Turn(double deg) => Apply($"um {deg:+0;-0}° gedreht", () =>
    {
        var h = Head(); if (h == null) return null;
        return Mul(Mul(Translate(h.Value.x, 0, h.Value.z), RotY(-deg * Math.PI / 180)), Translate(-h.Value.x, 0, -h.Value.z));
    }, () =>
    {
        var h = Head(); if (h == null) return null;
        return Mul(Mul(Translate(h.Value.x, h.Value.y, h.Value.z), RotY(-deg * Math.PI / 180)), Translate(-h.Value.x, -h.Value.y, -h.Value.z));
    });

    /// <summary>Höhe: plus = du wirst im Spiel größer (Boden wandert nach unten).</summary>
    public static bool Height(double cm) => Apply($"Höhe {cm:+0;-0} cm", () => Translate(0, -cm / 100.0, 0));

    /// <summary>Verschieben in Blickrichtung (vor/zurück) bzw. seitlich, in cm.</summary>
    public static bool Move(double forwardCm, double rightCm) => Apply($"verschoben ({forwardCm:+0;-0} cm vor, {rightCm:+0;-0} cm rechts)", () =>
    {
        var h = Head(); if (h == null) return null;
        double c = Math.Cos(h.Value.yaw), s = Math.Sin(h.Value.yaw);
        // vorne = (-sin yaw, 0, -cos yaw), rechts = (cos yaw, 0, -sin yaw); der Raum wandert entgegengesetzt
        double dx = -s * forwardCm / 100 + c * rightCm / 100, dz = -c * forwardCm / 100 - s * rightCm / 100;
        return Translate(-dx, 0, -dz);
    });

    /// <summary>Neigung des Bodens fein korrigieren: nach vorn (pitch) bzw. seitlich (roll), in Grad, um den Spieler.</summary>
    public static bool Tilt(double pitchDeg, double rollDeg) => Apply($"Boden geneigt ({pitchDeg:+0.0;-0.0}° vorn, {rollDeg:+0.0;-0.0}° seitlich)", () =>
    {
        var h = Head(); if (h == null) return null;
        double c = Math.Cos(h.Value.yaw), s = Math.Sin(h.Value.yaw);
        // Achse fuer "nach vorn" = rechts-Achse des Spielers, fuer "seitlich" = Blickachse
        var pitch = RotAxis(c, 0, -s, pitchDeg * Math.PI / 180);
        var roll = RotAxis(-s, 0, -c, rollDeg * Math.PI / 180);
        return Mul(Mul(Translate(h.Value.x, 0, h.Value.z), Mul(pitch, roll)), Translate(-h.Value.x, 0, -h.Value.z));
    });

    /// <summary>Boden über gemessene Punkte (Controller auf dem Boden): Höhe und – bei 3 Punkten – Neigung über alle Achsen.</summary>
    public static bool FloorFromPoints(List<(double x, double y, double z)> pts, double contactOffsetM)
    {
        if (pts.Count == 0) { LastError = "Keine Bodenpunkte gemessen."; return false; }
        return Apply(pts.Count >= 3 ? "Boden aus 3 Punkten (Höhe und Neigung)" : "Boden-Höhe gemessen", () =>
        {
            double cx = pts.Average(p => p.x), cy = pts.Average(p => p.y) - contactOffsetM, cz = pts.Average(p => p.z);
            var t = Translate(cx, cy, cz);
            if (pts.Count >= 3)
            {
                var a = pts[0]; var b = pts[1]; var c = pts[2];
                double ux = b.x - a.x, uy = b.y - a.y, uz = b.z - a.z, vx = c.x - a.x, vy = c.y - a.y, vz = c.z - a.z;
                double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
                double nl = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                if (nl > 1e-6)
                {
                    nx /= nl; ny /= nl; nz /= nl;
                    if (ny < 0) { nx = -nx; ny = -ny; nz = -nz; }
                    double ang = Math.Acos(Math.Clamp(ny, -1, 1));
                    double tiltDeg = ang * 180 / Math.PI;
                    if (tiltDeg > 10) { LastError = $"Die drei Punkte ergeben {tiltDeg:F1}° Neigung – zu viel, bitte die Punkte weiter auseinander und flach auf den Boden."; return null; }
                    if (tiltDeg >= 0.1)
                    {
                        // Drehung, die die gemessene Bodennormale auf die Senkrechte (0,1,0) legt: Achse = n x Y
                        double axx = nz, axz = -nx, al = Math.Sqrt(axx * axx + axz * axz);
                        t = Mul(t, RotAxis(axx / al, 0, axz / al, ang));
                    }
                }
            }
            // Mittelpunkt der Messung nicht verschieben, nur die Hoehe/Neigung: waagrecht wieder zuruecklegen
            return Mul(t, Translate(-cx, 0, -cz));
        });
    }

    /// <summary>Letzte Änderung zurücknehmen.</summary>
    public static bool UndoLast()
    {
        lock (Gate) return UndoCore();
    }

    static bool UndoCore()
    {
        if (Undo.Count == 0) { LastError = "Nichts zum Rückgängigmachen."; return false; }
        if (!VrLink.Acquire(out var err)) { LastError = err; return false; }
        try
        {
            var s = Undo.Peek();
            FramePacer.OpenVR.ChsRevert();
            FramePacer.OpenVR.ChsSetStanding(s.Standing);
            if (s.Seated != null) FramePacer.OpenVR.ChsSetSeated(s.Seated);
            if (!FramePacer.OpenVR.ChsCommit()) { LastError = "SteamVR hat die Rücknahme nicht übernommen."; return false; }
            Undo.Pop();
            AppLog.Ok("Ausrichtung zurückgenommen: " + s.What);
            return true;
        }
        catch (Exception ex) { LastError = ex.Message; return false; }
        finally { VrLink.Release(); }
    }

    /// <summary>Aktuelle Kopfhöhe über dem Boden (m) und Blickrichtung (Grad), zur Anzeige.</summary>
    public static (double height, double yawDeg, bool ok) Status()
    {
        if (!VrLink.Acquire(out _)) return (0, 0, false);
        try { var h = Head(); return h == null ? (0, 0, false) : (h.Value.y, h.Value.yaw * 180 / Math.PI, true); }
        catch { return (0, 0, false); }
        finally { VrLink.Release(); }
    }
}
