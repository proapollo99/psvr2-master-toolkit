using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace FramePacer.Core;

/// <summary>Daten der Brille fuer den Headset-Test: Geraetedaten aus SteamVR, USB-Anschluss aus Windows,
/// Sensormeldungen (IPD-Rad, Naeherungssensor, Kamera-/IMU-Raten, Tracking) aus dem Protokoll des PS VR2-Treibers.</summary>
public static class HmdProbe
{
    // ------------------------------------------------------------------ Geraetedaten (SteamVR)
    public sealed record Info(bool Connected, string Model, string Serial, string Firmware, string DriverVersion, float DisplayHz, bool ProximitySensor);

    public static Info ReadInfo()
    {
        if (!VrLink.Acquire(out _)) return null;
        try
        {
            if (!FramePacer.OpenVR.SystemAvailable) return null;
            var p = FramePacer.OpenVR.GetPoses()[0];
            return new Info(p.DeviceIsConnected != 0 && FramePacer.OpenVR.DeviceClass(0) == 1,
                FramePacer.OpenVR.PropString(0, 1001), FramePacer.OpenVR.PropString(0, 1002), FramePacer.OpenVR.PropString(0, 1006),
                FramePacer.OpenVR.PropString(0, 1031), FramePacer.OpenVR.PropFloat(0, 2002), FramePacer.OpenVR.PropBool(0, 1025));
        }
        catch { return null; }
        finally { VrLink.Release(); }
    }

    // ------------------------------------------------------------------ USB-Anschluss (Windows)
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] internal static extern int CM_Locate_DevNodeW(out uint devInst, string id, int flags);
    [DllImport("cfgmgr32.dll")] static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, int flags);

    public sealed record UsbPart(string Name, bool Present, uint Problem);

    /// <summary>Alle USB-Teilgeraete der PS VR2 (VID 054C, PID 0CDE): Steuerung, Audio, Status, Daten 1–9.</summary>
    public static List<UsbPart> UsbParts()
    {
        var list = new List<UsbPart>();
        try
        {
            using var usb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
            foreach (var vid in usb?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                if (!vid.StartsWith("VID_054C&PID_0CDE", StringComparison.OrdinalIgnoreCase)) continue;
                using var vk = usb.OpenSubKey(vid);
                foreach (var inst in vk?.GetSubKeyNames() ?? Array.Empty<string>())
                {
                    using var ik = vk.OpenSubKey(inst);
                    var name = (ik?.GetValue("FriendlyName") ?? ik?.GetValue("DeviceDesc")) as string ?? vid;
                    int semi = name.LastIndexOf(';'); if (semi >= 0) name = name[(semi + 1)..];
                    string id = $@"USB\{vid}\{inst}";
                    bool present = CM_Locate_DevNodeW(out var dev, id, 0) == 0;
                    uint problem = 0;
                    if (present && CM_Get_DevNode_Status(out var stat, out var prob, dev, 0) == 0 && (stat & 0x400) != 0) problem = prob;   // DN_HAS_PROBLEM
                    list.Add(new UsbPart(name.Trim(), present, problem));
                }
            }
        }
        catch { }
        // je Teilgeraet nur den Eintrag, der gerade angeschlossen ist (alte Eintraege anderer Ports ignorieren)
        return list.GroupBy(p => p.Name).Select(g => g.OrderByDescending(x => x.Present).First()).OrderBy(p => p.Name).ToList();
    }

    // ------------------------------------------------------------------ Treiberprotokoll (vrserver.txt)
    public static string LogFile => Path.Combine(SteamVr.SteamPath, "logs", "vrserver.txt");

    public sealed record UsbRates(DateTime Time, int Imu, int Img, int Trk, int Led);
    static readonly Regex ReTime = new(@"^\w{3} (\w{3} \d{2} \d{4} \d{2}:\d{2}:\d{2})", RegexOptions.Compiled);
    static readonly Regex ReRates = new(@"\[USB\] fps imu:(\d+) img:(\d+) trk:(\d+) led:(\d+)", RegexOptions.Compiled);
    static readonly Regex ReIpd = new(@"playstation_vr2: ipd: (\d+) -> (\d+)", RegexOptions.Compiled);
    static readonly Regex ReIpdInit = new(@"playstation_vr2: initial ipd: (\d+)", RegexOptions.Compiled);
    static readonly Regex ReProx = new(@"status info proximity (\d) -> (\d)", RegexOptions.Compiled);
    static readonly Regex ReTrk = new(@"\[VrTracker2\] TrackingStatus (\w+) -> (\w+)", RegexOptions.Compiled);
    static readonly Regex ReHmd = new(@"\[HMD\] (Lost|Jump) at", RegexOptions.Compiled);

    static DateTime LineTime(string l)
    {
        var m = ReTime.Match(l);
        return m.Success && DateTime.TryParseExact(m.Groups[1].Value, "MMM dd yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var t) ? t : DateTime.MinValue;
    }

    /// <summary>Letzte Raten-Meldung (kommt einmal pro Minute; nur Meldungen ab „since“) und letzter bekannter IPD-Wert.</summary>
    public static (UsbRates rates, int ipd) ReadLatest(DateTime since = default)
    {
        UsbRates rates = null; int ipd = -1;
        try
        {
            foreach (var l in ReadAll())
            {
                var m = ReRates.Match(l);
                if (m.Success && LineTime(l) >= since) rates = new UsbRates(LineTime(l), int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value), int.Parse(m.Groups[4].Value));
                var i = ReIpd.Match(l);
                if (i.Success) ipd = int.Parse(i.Groups[2].Value);
                else if ((i = ReIpdInit.Match(l)).Success) ipd = int.Parse(i.Groups[1].Value);
            }
        }
        catch { }
        return (rates, ipd);
    }

    static IEnumerable<string> ReadAll()
    {
        if (!File.Exists(LogFile)) yield break;
        using var r = new StreamReader(SteamVr.OpenShared(LogFile));
        string l; while ((l = r.ReadLine()) != null) yield return l;
    }

    /// <summary>Neue vollstaendige Zeilen ab pos (kleinere Datei = neu, dann von vorn). Eine halbe Zeile bleibt fuer das naechste Mal.</summary>
    public static string[] NewLines(string file, ref long pos)
    {
        try
        {
            using var fs = SteamVr.OpenShared(file);
            if (fs.Length < pos) pos = 0;
            fs.Position = pos;
            var buf = new byte[fs.Length - pos];
            fs.ReadExactly(buf);
            int end = Array.LastIndexOf(buf, (byte)'\n') + 1;
            pos += end;
            return System.Text.Encoding.UTF8.GetString(buf, 0, end).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        }
        catch (IOException) { return Array.Empty<string>(); }
        catch (UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    /// <summary>Liest ab jetzt neue Zeilen und wertet die Meldungen der Brille aus.</summary>
    public sealed class Tail
    {
        long _pos;
        public List<int> Ipd { get; } = new();             // neue IPD-Werte (mm)
        public List<(DateTime t, int from, int to)> Proximity { get; } = new();
        public List<UsbRates> Rates { get; } = new();
        public int TrackingUnstable, TrackingLost, HmdLost, HmdJump;

        public Tail() { try { _pos = File.Exists(LogFile) ? new FileInfo(LogFile).Length : 0; } catch { } }

        public void Reset() { Ipd.Clear(); Proximity.Clear(); Rates.Clear(); TrackingUnstable = TrackingLost = HmdLost = HmdJump = 0; }

        public void Poll()
        {
            try
            {
                foreach (var l in NewLines(LogFile, ref _pos))
                {
                    if (!l.Contains("playstation_vr2")) continue;
                    Match m;
                    if ((m = ReIpd.Match(l)).Success) Ipd.Add(int.Parse(m.Groups[2].Value));
                    else if ((m = ReProx.Match(l)).Success) Proximity.Add((LineTime(l), int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)));
                    else if ((m = ReRates.Match(l)).Success) Rates.Add(new UsbRates(LineTime(l), int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value), int.Parse(m.Groups[4].Value)));
                    else if ((m = ReTrk.Match(l)).Success) { if (m.Groups[2].Value == "lost") TrackingLost++; else if (m.Groups[2].Value == "unstable") TrackingUnstable++; }
                    else if ((m = ReHmd.Match(l)).Success) { if (m.Groups[1].Value == "Lost") HmdLost++; else HmdJump++; }
                }
            }
            catch { }
        }
    }
}
