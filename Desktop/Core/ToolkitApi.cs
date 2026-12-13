using System.IO;
using System.Runtime.InteropServices;

namespace FramePacer.Core;

/// <summary>Dauerhafte Verbindung zur Toolkit-CAPI (psvr2_toolkit_capi.dll): Headset-Vibration, Blickdaten, Augenkamera-Bild.
/// Nur echte, offizielle CAPI-Funktionen – voll kompatibel mit dem Original-Toolkit.</summary>
public static class ToolkitApi
{
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);
    [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr mod, string name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int InitD();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void DeinitD();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] delegate bool BoolD();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] delegate bool GazeD(IntPtr buf, uint timeoutMs);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] delegate bool ImageD(out IntPtr img, uint timeoutMs);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int RumbleD(byte hz);

    static readonly object Gate = new();
    static IntPtr _mod;
    static InitD _init; static DeinitD _deinit; static BoolD _active; static GazeD _gaze; static ImageD _image; static RumbleD _rumble;
    static int _users;
    static IntPtr _buf;
    public static string LastError { get; private set; }

    /// <summary>Verbindung aufbauen (mit Zaehler – jede Nutzung ruft danach Release).</summary>
    public static bool Acquire()
    {
        lock (Gate)
        {
            if (_users > 0) { _users++; return true; }
            try
            {
                if (_mod == IntPtr.Zero)
                {
                    var dll = Path.Combine(ToolkitGuard.BinDir, "psvr2_toolkit_capi.dll");
                    if (!File.Exists(dll)) { LastError = "psvr2_toolkit_capi.dll nicht gefunden – Toolkit nicht installiert."; return false; }
                    _mod = LoadLibraryExW(dll, IntPtr.Zero, 0x8);
                    if (_mod == IntPtr.Zero) { LastError = "Toolkit-CAPI konnte nicht geladen werden (Fehler " + Marshal.GetLastWin32Error() + ")."; return false; }
                    T Fn<T>(string n) where T : class { var p = GetProcAddress(_mod, n); return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(p) as T; }
                    _init = Fn<InitD>("psvr2_toolkit_init"); _deinit = Fn<DeinitD>("psvr2_toolkit_deinit"); _active = Fn<BoolD>("psvr2_toolkit_get_driver_active");
                    _gaze = Fn<GazeD>("psvr2_toolkit_gaze_status"); _image = Fn<ImageD>("psvr2_toolkit_gaze_image"); _rumble = Fn<RumbleD>("psvr2_toolkit_set_hmd_rumble");
                }
                if (_init == null) { LastError = "Toolkit-CAPI ohne Startfunktion (andere Version?)."; return false; }
                int r = _init();
                if (r != 0) { LastError = r == -2 ? "Alle Toolkit-Plätze belegt (zu viele Programme verbunden)." : "Toolkit-CAPI Start fehlgeschlagen (" + r + ")."; return false; }
                _buf = Marshal.AllocHGlobal(GazeSize);
                _users = 1; LastError = null;
                return true;
            }
            catch (Exception ex) { LastError = ex.Message; return false; }
        }
    }

    public static void Release()
    {
        lock (Gate)
        {
            if (_users == 0 || --_users > 0) return;
            try { _rumble?.Invoke(0); } catch { }
            try { _deinit?.Invoke(); } catch { }
            if (_buf != IntPtr.Zero) { Marshal.FreeHGlobal(_buf); _buf = IntPtr.Zero; }
        }
    }

    /// <summary>Laeuft der Toolkit-Treiber in SteamVR?</summary>
    public static bool DriverActive { get { lock (Gate) { try { return _users > 0 && (_active?.Invoke() ?? false); } catch { return false; } } } }

    /// <summary>Headset-Vibration: 0 = aus, sonst 10..25 Hz (Werte darunter macht die Brille zu 10 Hz).</summary>
    public static int Rumble(int hz)
    {
        lock (Gate)
        {
            if (_users == 0 || _rumble == null) return -99;
            try { return _rumble((byte)Math.Clamp(hz, 0, 25)); } catch { return -98; }
        }
    }

    // ------------------------------------------------------------------ Blickdaten (hmd2_gaze_status_t, 0x148 Bytes)
    const int GazeSize = 0x148;
    public sealed record Eye(bool DirValid, float Dx, float Dy, float Dz, bool PupilValid, float PupilMm, bool BlinkValid, bool Blink);
    public sealed record Gaze(uint Frame, Eye Left, Eye Right, bool CombValid, float Cx, float Cy, float Cz, float LensL, float LensR);

    /// <summary>Neueste Blickdaten (wartet hoechstens timeoutMs auf neue). null = keine Daten.</summary>
    public static Gaze ReadGaze(uint timeoutMs = 50)
    {
        lock (Gate)
        {
            if (_users == 0 || _gaze == null || _buf == IntPtr.Zero) return null;
            try
            {
                if (!_gaze(_buf, timeoutMs)) return null;
                var b = new byte[GazeSize]; Marshal.Copy(_buf, b, 0, GazeSize);
                static bool B(byte[] a, int o) => BitConverter.ToUInt32(a, o) != 0;
                static float F(byte[] a, int o) => BitConverter.ToSingle(a, o);
                Eye E(int o) => new(B(b, o + 16), F(b, o + 20), F(b, o + 24), F(b, o + 28), B(b, o + 32), F(b, o + 36), B(b, o + 64), B(b, o + 68));
                // wearable beginnt bei 80: timestamp(8) frame(4) left(72) right(72) ...
                const int W = 80;
                return new Gaze(BitConverter.ToUInt32(b, W + 8), E(W + 12), E(W + 84), B(b, W + 172), F(b, W + 176), F(b, W + 180), F(b, W + 184),
                                F(b, 36), F(b, 48));   // lens_config.left.x / right.x
            }
            catch { return null; }
        }
    }

    /// <summary>Bild der Augenkameras (400 x 200 Graustufen, beide Augen nebeneinander) oder null.</summary>
    public static byte[] ReadEyeImage(uint timeoutMs = 200)
    {
        lock (Gate)
        {
            if (_users == 0 || _image == null) return null;
            try
            {
                if (!_image(out var p, timeoutMs) && p == IntPtr.Zero) return null;
                if (p == IntPtr.Zero) return null;
                var img = new byte[EyeImageW * EyeImageH];
                Marshal.Copy(p + 0x100, img, 0, img.Length);   // 0x100 Bytes Kopf ueberspringen (wie das Toolkit-Testprogramm)
                return img;
            }
            catch { return null; }
        }
    }
    public const int EyeImageW = 400, EyeImageH = 200;
}
