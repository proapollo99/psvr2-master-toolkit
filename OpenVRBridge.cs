// OpenVR-Anbindung fuer den PSVR2 FramePacer.
// Nutzt die openvr_api.dll aus der SteamVR-Installation und die C-Funktionstabellen ("FnTable:").
// Layouts/Reihenfolgen exakt nach ValveSoftware/openvr headers/openvr_capi.h + openvr.h:
//   IVRCompositor_029, IVRApplications_008, IVRSettings_003, IVRSystem_026.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace FramePacer
{
    // Compositor_FrameTiming (192 Bytes, Windows: keine pack-Direktive, Ausrichtung 8 wegen double)
    [StructLayout(LayoutKind.Explicit, Size = 192)]
    public struct FrameTiming
    {
        [FieldOffset(0)]   public uint Size;
        [FieldOffset(4)]   public uint FrameIndex;
        [FieldOffset(8)]   public uint NumFramePresents;
        [FieldOffset(12)]  public uint NumMisPresented;
        [FieldOffset(16)]  public uint NumDroppedFrames;
        [FieldOffset(20)]  public uint ReprojectionFlags;
        [FieldOffset(24)]  public double SystemTimeInSeconds;
        [FieldOffset(32)]  public float PreSubmitGpuMs;
        [FieldOffset(36)]  public float PostSubmitGpuMs;
        [FieldOffset(40)]  public float TotalRenderGpuMs;
        [FieldOffset(44)]  public float CompositorRenderGpuMs;
        [FieldOffset(48)]  public float CompositorRenderCpuMs;
        [FieldOffset(52)]  public float CompositorIdleCpuMs;
        [FieldOffset(56)]  public float ClientFrameIntervalMs;
        [FieldOffset(60)]  public float PresentCallCpuMs;
        [FieldOffset(64)]  public float WaitForPresentCpuMs;
        [FieldOffset(68)]  public float SubmitFrameMs;
        [FieldOffset(72)]  public float WaitGetPosesCalledMs;
        [FieldOffset(76)]  public float NewPosesReadyMs;
        [FieldOffset(80)]  public float NewFrameReadyMs;
        [FieldOffset(84)]  public float CompositorUpdateStartMs;
        [FieldOffset(88)]  public float CompositorUpdateEndMs;
        [FieldOffset(92)]  public float CompositorRenderStartMs;
        // 96..175: TrackedDevicePose_t (80 Bytes) - nicht benoetigt
        [FieldOffset(176)] public uint NumVSyncsReadyForUse;
        [FieldOffset(180)] public uint NumVSyncsToFirstView;
        [FieldOffset(184)] public float TransferLatencyMs;
    }

    // Compositor_CumulativeStats (112 Bytes)
    [StructLayout(LayoutKind.Explicit, Size = 112)]
    public struct CumulativeStats
    {
        [FieldOffset(0)]   public uint Pid;
        [FieldOffset(4)]   public uint NumFramePresents;
        [FieldOffset(8)]   public uint NumDroppedFrames;
        [FieldOffset(12)]  public uint NumReprojectedFrames;
        [FieldOffset(16)]  public uint NumFramePresentsOnStartup;
        [FieldOffset(20)]  public uint NumDroppedFramesOnStartup;
        [FieldOffset(24)]  public uint NumReprojectedFramesOnStartup;
        [FieldOffset(28)]  public uint NumLoading;
        [FieldOffset(32)]  public uint NumFramePresentsLoading;
        [FieldOffset(36)]  public uint NumDroppedFramesLoading;
        [FieldOffset(40)]  public uint NumReprojectedFramesLoading;
        [FieldOffset(44)]  public uint NumTimedOut;
        [FieldOffset(48)]  public uint NumFramePresentsTimedOut;
        [FieldOffset(52)]  public uint NumDroppedFramesTimedOut;
        [FieldOffset(56)]  public uint NumReprojectedFramesTimedOut;
        [FieldOffset(60)]  public uint NumFrameSubmits;
        [FieldOffset(64)]  public double SumCompositorCPUTimeMS;
        [FieldOffset(72)]  public double SumCompositorGPUTimeMS;
        [FieldOffset(80)]  public double SumTargetFrameTimes;
        [FieldOffset(88)]  public double SumApplicationCPUTimeMS;
        [FieldOffset(96)]  public double SumApplicationGPUTimeMS;
        [FieldOffset(104)] public uint NumFramesWithDepth;
    }

    // TrackedDevicePose_t (80 Bytes): Matrix 3x4, Geschwindigkeit, Winkelgeschwindigkeit, Status
    [StructLayout(LayoutKind.Explicit, Size = 80)]
    public struct DevicePose
    {
        [FieldOffset(0)]  public float M00; [FieldOffset(4)]  public float M01; [FieldOffset(8)]  public float M02; [FieldOffset(12)] public float X;
        [FieldOffset(16)] public float M10; [FieldOffset(20)] public float M11; [FieldOffset(24)] public float M12; [FieldOffset(28)] public float Y;
        [FieldOffset(32)] public float M20; [FieldOffset(36)] public float M21; [FieldOffset(40)] public float M22; [FieldOffset(44)] public float Z;
        [FieldOffset(48)] public float VelX; [FieldOffset(52)] public float VelY; [FieldOffset(56)] public float VelZ;
        [FieldOffset(60)] public float AngX; [FieldOffset(64)] public float AngY; [FieldOffset(68)] public float AngZ;
        [FieldOffset(72)] public int TrackingResult;   // 200 = Running_OK
        [FieldOffset(76)] public byte PoseIsValid;
        [FieldOffset(77)] public byte DeviceIsConnected;
    }

    public static class OpenVR
    {
        // Reprojektions-Flags (openvr.h)
        public const uint ReasonCpu = 0x01, ReasonGpu = 0x02, Async = 0x04, Motion = 0x08;

        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)] delegate uint D_InitInternal2(ref int err, int appType, IntPtr startupInfo);
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)] delegate IntPtr D_GetGenericInterface(string ver, ref int err);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void D_Void();
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)] [return: MarshalAs(UnmanagedType.I1)] delegate bool D_IsValid(string ver);

        // IVRCompositor_029
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate uint D_GetFrameTimings(IntPtr p, uint n);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void D_GetCumStats(IntPtr p, uint size);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate uint D_U32();
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] [return: MarshalAs(UnmanagedType.I1)] delegate bool D_Bool();
        // IVRApplications_008
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)] delegate int D_KeyByPid(uint pid, StringBuilder buf, uint len);
        // IVRSettings_003
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)] delegate void D_SetBool(string s, string k, [MarshalAs(UnmanagedType.I1)] bool v, ref int err);
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)] delegate void D_SetInt(string s, string k, int v, ref int err);
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)] delegate void D_SetFloat(string s, string k, float v, ref int err);
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)] delegate void D_RemoveSection(string s, ref int err);
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)] delegate void D_RemoveKey(string s, string k, ref int err);

        // IVRSystem_026 (optional - fuer Controller-Pruefung)
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void D_GetPoses(int origin, float predict, IntPtr poses, uint count);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int D_DevU32(uint dev);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] [return: MarshalAs(UnmanagedType.I1)] delegate bool D_PropBool(uint dev, int prop, ref int err);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate float D_PropFloat(uint dev, int prop, ref int err);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate uint D_PropString(uint dev, int prop, StringBuilder buf, uint len, ref int err);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] [return: MarshalAs(UnmanagedType.I1)] delegate bool D_PollEvent(IntPtr ev, uint size);

        // IVROverlay_028 (optional - Einblendungen in der Brille)
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)] delegate int D_CreateOverlay(string key, string name, ref ulong handle);
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)] delegate int D_FindOverlay(string key, ref ulong handle);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int D_OvHandle(ulong handle);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int D_OvFloat(ulong handle, float v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int D_OvUInt(ulong handle, uint v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int D_OvFlag(ulong handle, int flag, [MarshalAs(UnmanagedType.I1)] bool on);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int D_OvTransform(ulong handle, uint device, float[] matrix34);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int D_OvRaw(ulong handle, IntPtr buffer, uint w, uint h, uint bpp);

        [StructLayout(LayoutKind.Sequential)] struct RayParams { public float Sx, Sy, Sz, Dx, Dy, Dz; public int Origin; }
        [StructLayout(LayoutKind.Sequential)] struct RayHit { public float Px, Py, Pz, Nx, Ny, Nz, U, V, Distance; }
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] [return: MarshalAs(UnmanagedType.I1)] delegate bool D_OvVisible(ulong handle);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] [return: MarshalAs(UnmanagedType.I1)] delegate bool D_OvRay(ulong handle, ref RayParams p, ref RayHit hit);

        // IVRChaperoneSetup_006 (optional - Zentrieren / Raumausrichtung)
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] [return: MarshalAs(UnmanagedType.I1)] delegate bool D_ChsCommit(int configFile);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void D_ChsVoid();
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] [return: MarshalAs(UnmanagedType.I1)] delegate bool D_ChsGetMat([Out] float[] m34);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void D_ChsSetMat([In] float[] m34);

        static IntPtr _lib, _comp, _apps, _set, _sys, _ov, _ov29, _chs;
        static D_Void _shutdown;
        public static bool Connected { get { return _comp != IntPtr.Zero; } }
        /// <summary>SteamVR beendet sich: jeder weitere Aufruf wirft, damit laufende Schleifen abbrechen.</summary>
        public static volatile bool Closing;
        static readonly ConcurrentDictionary<(IntPtr, Type), object> _fns = new ConcurrentDictionary<(IntPtr, Type), object>();
        public static string LastError = "";

        static T Export<T>(string name) where T : class
        {
            return Marshal.GetDelegateForFunctionPointer(NativeLibrary.GetExport(_lib, name), typeof(T)) as T;
        }
        static T Fn<T>(IntPtr table, int index) where T : class
        {
            // Getrennt (oder SteamVR beendet): sauberer Fehler statt Speicherzugriff auf Adresse 0
            if (Closing) throw new InvalidOperationException("SteamVR wird beendet");
            if (table == IntPtr.Zero) throw new InvalidOperationException("Keine Verbindung zu SteamVR (getrennt)");
            IntPtr p = Marshal.ReadIntPtr(table, index * IntPtr.Size);
            if (p == IntPtr.Zero) throw new InvalidOperationException("OpenVR-Funktion " + index + " fehlt");
            return (T)_fns.GetOrAdd((p, typeof(T)), k => Marshal.GetDelegateForFunctionPointer(k.Item1, k.Item2));
        }

        // Verbindet sich als Hintergrund-App (startet SteamVR NICHT selbst).
        public static bool Connect(string dllPath)
        {
            if (Connected) return true;
            try
            {
                if (_lib == IntPtr.Zero) _lib = NativeLibrary.Load(dllPath);
                var isValid = Export<D_IsValid>("VR_IsInterfaceVersionValid");
                var init = Export<D_InitInternal2>("VR_InitInternal2");
                var get = Export<D_GetGenericInterface>("VR_GetGenericInterface");
                _shutdown = Export<D_Void>("VR_ShutdownInternal");
                int err = 0;
                init(ref err, 3 /* VRApplication_Background */, IntPtr.Zero);
                if (err != 0) { LastError = "VR-Init Fehler " + err + (err == 121 ? " (SteamVR laeuft nicht)" : ""); return false; }
                foreach (var v in new[] { "IVRCompositor_029", "IVRApplications_008", "IVRSettings_003" })
                    if (!isValid(v)) { LastError = "SteamVR unterstuetzt " + v + " nicht"; _shutdown(); return false; }
                int e1 = 0, e2 = 0, e3 = 0;
                IntPtr c = get("FnTable:IVRCompositor_029", ref e1);
                IntPtr a = get("FnTable:IVRApplications_008", ref e2);
                IntPtr s = get("FnTable:IVRSettings_003", ref e3);
                if (c == IntPtr.Zero || a == IntPtr.Zero || s == IntPtr.Zero || e1 != 0 || e2 != 0 || e3 != 0)
                { LastError = "Schnittstellen nicht verfuegbar (" + e1 + "/" + e2 + "/" + e3 + ")"; _shutdown(); return false; }
                _comp = c; _apps = a; _set = s;
                _sys = IntPtr.Zero;
                if (isValid("IVRSystem_026")) { int e4 = 0; IntPtr y = get("FnTable:IVRSystem_026", ref e4); if (e4 == 0) _sys = y; }
                _ov = IntPtr.Zero;
                if (isValid("IVROverlay_028")) { int e5 = 0; IntPtr o = get("FnTable:IVROverlay_028", ref e5); if (e5 == 0) _ov = o; }
                _ov29 = IntPtr.Zero;   // nur fuer den Abstand zur Menueflaeche, Indizes mit 029 am laufenden SteamVR geprueft
                if (isValid("IVROverlay_029")) { int e7 = 0; IntPtr o9 = get("FnTable:IVROverlay_029", ref e7); if (e7 == 0) _ov29 = o9; }
                _chs = IntPtr.Zero;
                if (isValid("IVRChaperoneSetup_006")) { int e6 = 0; IntPtr h = get("FnTable:IVRChaperoneSetup_006", ref e6); if (e6 == 0) _chs = h; }
                return true;
            }
            catch (Exception ex) { LastError = ex.Message; return false; }
        }

        public static void Disconnect()
        {
            Closing = false;
            if (!Connected) return;
            _comp = _apps = _set = _sys = _ov = _ov29 = _chs = IntPtr.Zero;
            _fns.Clear();
            try { _shutdown(); } catch { }
        }

        // ---------- Compositor (Indizes aus VR_IVRCompositor_FnTable) ----------
        public static uint SceneProcessId() { return Fn<D_U32>(_comp, 24)(); }          // GetCurrentSceneFocusProcess
        public static bool SceneLoading() { return Fn<D_Bool>(_comp, 47)(); }             // IsCurrentSceneFocusAppLoading

        public static FrameTiming[] GetFrameTimings(int count)                             // GetFrameTimings (11)
        {
            int size = Marshal.SizeOf(typeof(FrameTiming));
            IntPtr buf = Marshal.AllocHGlobal(size * count);
            try
            {
                for (int i = 0; i < count; i++) Marshal.WriteInt32(buf, i * size, size);
                uint got = Fn<D_GetFrameTimings>(_comp, 11)(buf, (uint)count);
                var result = new FrameTiming[got];
                for (int i = 0; i < got; i++) result[i] = Marshal.PtrToStructure<FrameTiming>(buf + i * size);
                return result;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        public static CumulativeStats GetCumulativeStats()                                 // GetCumulativeStats (13)
        {
            int size = Marshal.SizeOf(typeof(CumulativeStats));
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                for (int i = 0; i < size; i++) Marshal.WriteByte(buf, i, 0);
                Fn<D_GetCumStats>(_comp, 13)(buf, (uint)size);
                return Marshal.PtrToStructure<CumulativeStats>(buf);
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        // ---------- Applications ----------
        public static string AppKeyByPid(uint pid)                                         // GetApplicationKeyByProcessId (5)
        {
            var sb = new StringBuilder(128);
            int err = Fn<D_KeyByPid>(_apps, 5)(pid, sb, 128);
            return err == 0 ? sb.ToString() : null;
        }
        public static uint SceneProcessIdApps() { return Fn<D_U32>(_apps, 30)(); }         // GetCurrentSceneProcessId

        // ---------- System (Indizes aus VR_IVRSystem_FnTable, IVRSystem_026) ----------
        public const int MaxDevices = 64, ClassController = 2, TrackingOk = 200;
        /// <summary>Echter Controller (der virtuelle Blick-Controller des Treibers zaehlt nicht).</summary>
        public static bool IsRealController(uint dev) { return DeviceClass(dev) == ClassController && IsRealModel(PropString(dev, 1001)); }
        public static bool IsRealModel(string model) { return model == null || (!model.Contains("Blick-Controller") && !model.StartsWith("PSVR2 Hand")); }
        public static bool SystemAvailable { get { return _sys != IntPtr.Zero; } }

        public static DevicePose[] GetPoses() { return GetPoses(1); }
        /// <summary>origin: 0 Sitzend, 1 Stehend, 2 Roh (unkalibriert).</summary>
        public static DevicePose[] GetPoses(int origin)                                    // GetDeviceToAbsoluteTrackingPose (12)
        {
            int size = Marshal.SizeOf(typeof(DevicePose));
            IntPtr buf = Marshal.AllocHGlobal(size * MaxDevices);
            try
            {
                Fn<D_GetPoses>(_sys, 12)(origin, 0f, buf, MaxDevices);
                var r = new DevicePose[MaxDevices];
                for (int i = 0; i < MaxDevices; i++) r[i] = Marshal.PtrToStructure<DevicePose>(buf + i * size);
                return r;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        public static int ActivityLevel(uint dev) { return Fn<D_DevU32>(_sys, 16)(dev); }    // -1 unbekannt, 0 Ruhe, 1 aktiv, 2 kurz ruhig, 3 Standby, 4 Ruhe (Timeout)
        public static int ControllerRole(uint dev) { return Fn<D_DevU32>(_sys, 19)(dev); }   // 1 links, 2 rechts
        public static int DeviceClass(uint dev) { return Fn<D_DevU32>(_sys, 20)(dev); }
        public static bool PropBool(uint dev, int prop) { int e = 0; bool v = Fn<D_PropBool>(_sys, 22)(dev, prop, ref e); return e == 0 && v; }
        public static float PropFloat(uint dev, int prop) { int e = 0; float v = Fn<D_PropFloat>(_sys, 23)(dev, prop, ref e); return e == 0 ? v : float.NaN; }
        public static string PropString(uint dev, int prop)
        {
            int e = 0; var sb = new StringBuilder(256);
            Fn<D_PropString>(_sys, 28)(dev, prop, sb, 256, ref e);
            return e == 0 ? sb.ToString() : "";
        }

        /// <summary>Liest alle anstehenden Ereignisse. true = SteamVR beendet sich (VREvent_Quit 700), bereits quittiert.</summary>
        public static bool PollQuit()
        {
            if (_sys == IntPtr.Zero || Closing) return false;
            const int size = 64;                                          // VREvent_t unter Windows, eventType bei Offset 0
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                while (Fn<D_PollEvent>(_sys, 30)(buf, size))              // PollNextEvent
                    if (Marshal.ReadInt32(buf) == 700) { Fn<D_Void>(_sys, 47)(); return true; }   // AcknowledgeQuit_Exiting
                return false;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        // ---------- Overlay (Indizes aus VR_IVROverlay_FnTable, IVROverlay_028) ----------
        public static bool OverlayAvailable { get { return _ov != IntPtr.Zero; } }
        public static bool DashboardVisible() { return Fn<D_Bool>(_ov, 68)(); }          // IsDashboardVisible
        public static int OverlayCreate(string key, string name, out ulong handle)
        {
            ulong h = 0; int e = Fn<D_FindOverlay>(_ov, 0)(key, ref h);                 // FindOverlay: schon vorhanden (z. B. nach Neustart der Seite)?
            if (e != 0 || h == 0) { h = 0; e = Fn<D_CreateOverlay>(_ov, 1)(key, name, ref h); }
            handle = h; return e;
        }
        /// <summary>Anlegen mit Breite, Reihenfolge und Sichtbarkeit auch im SteamVR-Menue/Desktop. handle 0 = abgelehnt.</summary>
        public static int OverlaySetup(string key, string name, float width, uint order, out ulong handle)
        {
            int e = OverlayCreate(key, name, out handle);
            if (e != 0 || handle == 0) { handle = 0; return e; }
            OverlayWidth(handle, width);
            OverlayFlag(handle, OverlayFlagSortWithNonSceneOverlays, true);
            OverlayFlag(handle, OverlayFlagVisibleInDashboard, true);
            OverlaySortOrder(handle, order);
            return 0;
        }
        public static int OverlayDestroy(ulong h) { return Fn<D_OvHandle>(_ov, 3)(h); }
        public static int OverlaySortOrder(ulong h, uint order) { return Fn<D_OvUInt>(_ov, 20)(h, order); }
        public const int OverlayFlagSortWithNonSceneOverlays = 1 << 14, OverlayFlagVisibleInDashboard = 1 << 15;
        public static int OverlayFlag(ulong h, int flag, bool on) { return Fn<D_OvFlag>(_ov, 11)(h, flag, on); }
        public static int OverlayWidth(ulong h, float meters) { return Fn<D_OvFloat>(_ov, 22)(h, meters); }
        /// <summary>Position relativ zu einem Geraet (0 = Brille): Zeilenweise 3x4-Matrix.</summary>
        public static int OverlayRelativeTo(ulong h, uint device, float[] m34) { return Fn<D_OvTransform>(_ov, 35)(h, device, m34); }
        public static int OverlayShow(ulong h) { return Fn<D_OvHandle>(_ov, 43)(h); }
        public static int OverlayHide(ulong h) { return Fn<D_OvHandle>(_ov, 44)(h); }
        public static int OverlayRaw(ulong h, byte[] rgba, uint w, uint hgt)
        {
            var pin = GCHandle.Alloc(rgba, GCHandleType.Pinned);
            try { return Fn<D_OvRaw>(_ov, 62)(h, pin.AddrOfPinnedObject(), w, hgt, 4); }
            finally { pin.Free(); }
        }

        static readonly string[] MenuPanels = { "valve.steam.gamepadui.main", "valve.steam.gamepadui.bar", "system.systemui", "system.desktop.1", "system.desktop.2", "system.desktop.3", "system.desktop.4" };

        /// <summary>Meter von der Brille geradeaus bis zur naechsten sichtbaren Menueflaeche; 0 = keine getroffen oder unbekannt.</summary>
        public static float MenuDistance()
        {
            if (_ov29 == IntPtr.Zero || _sys == IntPtr.Zero) return 0;
            var h = GetPoses(1)[0];
            if (h.PoseIsValid == 0) return 0;
            var ray = new RayParams { Sx = h.X, Sy = h.Y, Sz = h.Z, Dx = -h.M02, Dy = -h.M12, Dz = -h.M22, Origin = 1 };
            float best = 0;
            foreach (var key in MenuPanels)
            {
                ulong panel = 0; var hit = new RayHit();
                if (Fn<D_FindOverlay>(_ov29, 0)(key, ref panel) != 0 || !Fn<D_OvVisible>(_ov29, 45)(panel)) continue;
                if (Fn<D_OvRay>(_ov29, 54)(panel, ref ray, ref hit) && hit.Distance > 0 && (best == 0 || hit.Distance < best)) best = hit.Distance;
            }
            return best;
        }

        // ---------- Raumausrichtung (Indizes aus VR_IVRChaperoneSetup_FnTable, IVRChaperoneSetup_006) ----------
        public static bool ChaperoneSetupAvailable { get { return _chs != IntPtr.Zero; } }
        public const int ChaperoneLive = 1;
        public static bool ChsCommit() { return Fn<D_ChsCommit>(_chs, 0)(ChaperoneLive); }
        public static void ChsRevert() { Fn<D_ChsVoid>(_chs, 1)(); }
        public static float[] ChsGetSeated() { var m = new float[12]; return Fn<D_ChsGetMat>(_chs, 6)(m) ? m : null; }
        public static float[] ChsGetStanding() { var m = new float[12]; return Fn<D_ChsGetMat>(_chs, 7)(m) ? m : null; }
        public static void ChsSetSeated(float[] m) { Fn<D_ChsSetMat>(_chs, 11)(m); }
        public static void ChsSetStanding(float[] m) { Fn<D_ChsSetMat>(_chs, 12)(m); }

        // ---------- Settings (Indizes aus VR_IVRSettings_FnTable) ----------
        public static int SetBool(string s, string k, bool v) { int e = 0; Fn<D_SetBool>(_set, 1)(s, k, v, ref e); return e; }
        public static int SetInt(string s, string k, int v) { int e = 0; Fn<D_SetInt>(_set, 2)(s, k, v, ref e); return e; }
        public static int SetFloat(string s, string k, float v) { int e = 0; Fn<D_SetFloat>(_set, 3)(s, k, v, ref e); return e; }
        public static int RemoveSection(string s) { int e = 0; Fn<D_RemoveSection>(_set, 9)(s, ref e); return e; }
        public static int RemoveKey(string s, string k) { int e = 0; Fn<D_RemoveKey>(_set, 10)(s, k, ref e); return e; }
    }
}
