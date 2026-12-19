// Prueft die echte Treiber-DLL ohne SteamVR: Haende duerfen nur angemeldet sein, solange Handtracking laeuft.
// Aufruf: test_anmeldung.exe <driver_psvr2hands.dll>   (nicht neben laufendem SteamVR mit aktivem Handtreiber starten)
#include <openvr_driver.h>
#include <windows.h>
#include <cstdio>
#include <cstring>
#include "hand_feed.h"
using namespace vr;
struct Host : IVRServerDriverHost {
  int added = 0; ITrackedDeviceServerDriver *d[2]{}; DriverPose_t p[8]{}; int n[8]{};
  bool TrackedDeviceAdded(const char *, ETrackedDeviceClass, ITrackedDeviceServerDriver *x) override { d[added] = x; ++added; x->Activate(added); return true; }
  void TrackedDevicePoseUpdated(uint32_t i, const DriverPose_t &q, uint32_t) override { if (i < 8) { p[i] = q; ++n[i]; } }
  void VsyncEvent(double) override {} void VendorSpecificEvent(uint32_t, EVREventType, const VREvent_Data_t &, double) override {}
  bool IsExiting() override { return false; } bool PollNextEvent(VREvent_t *, uint32_t) override { return false; }
  void GetRawTrackedDevicePoses(float, TrackedDevicePose_t *a, uint32_t c) override {
    std::memset(a, 0, sizeof(*a) * c); for (int k = 0; k < 3; ++k) a[0].mDeviceToAbsoluteTracking.m[k][k] = 1.f;
    a[0].bPoseIsValid = a[0].bDeviceIsConnected = true; a[0].eTrackingResult = TrackingResult_Running_OK; }
  void RequestRestart(const char *, const char *, const char *, const char *) override {}
  uint32_t GetFrameTimings(Compositor_FrameTiming *, uint32_t) override { return 0; }
  void SetDisplayEyeToHead(uint32_t, const HmdMatrix34_t &, const HmdMatrix34_t &) override {}
  void SetDisplayProjectionRaw(uint32_t, const HmdRect2_t &, const HmdRect2_t &) override {}
  void SetRecommendedRenderTargetSize(uint32_t, uint32_t, uint32_t) override {}
} host;
struct Props : IVRProperties {
  int prio = 0;
  ETrackedPropertyError ReadPropertyBatch(PropertyContainerHandle_t, PropertyRead_t *b, uint32_t n) override { for (uint32_t i = 0; i < n; ++i) b[i].eError = TrackedProp_UnknownProperty; return TrackedProp_UnknownProperty; }
  ETrackedPropertyError WritePropertyBatch(PropertyContainerHandle_t, PropertyWrite_t *b, uint32_t n) override {
    for (uint32_t i = 0; i < n; ++i) { b[i].eError = TrackedProp_Success; if (b[i].prop == Prop_ControllerHandSelectionPriority_Int32) std::memcpy(&prio, b[i].pvBuffer, 4); } return TrackedProp_Success; }
  const char *GetPropErrorNameFromEnum(ETrackedPropertyError) override { return ""; }
  PropertyContainerHandle_t TrackedDeviceToPropertyContainer(TrackedDeviceIndex_t i) override { return i + 1; }
} props;
struct Input : IVRDriverInput {
  VRInputComponentHandle_t h = 0; EVRInputError neu(VRInputComponentHandle_t *p) { *p = ++h; return VRInputError_None; }
  EVRInputError CreateBooleanComponent(PropertyContainerHandle_t, const char *, VRInputComponentHandle_t *p) override { return neu(p); }
  EVRInputError UpdateBooleanComponent(VRInputComponentHandle_t, bool, double) override { return VRInputError_None; }
  EVRInputError CreateScalarComponent(PropertyContainerHandle_t, const char *, VRInputComponentHandle_t *p, EVRScalarType, EVRScalarUnits) override { return neu(p); }
  EVRInputError UpdateScalarComponent(VRInputComponentHandle_t, float, double) override { return VRInputError_None; }
  EVRInputError CreateHapticComponent(PropertyContainerHandle_t, const char *, VRInputComponentHandle_t *p) override { return neu(p); }
  EVRInputError CreateSkeletonComponent(PropertyContainerHandle_t, const char *, const char *, const char *, EVRSkeletalTrackingLevel, const VRBoneTransform_t *, uint32_t, VRInputComponentHandle_t *p) override { return neu(p); }
  EVRInputError UpdateSkeletonComponent(VRInputComponentHandle_t, EVRSkeletalMotionRange, const VRBoneTransform_t *, uint32_t) override { return VRInputError_None; }
  EVRInputError CreatePoseComponent(PropertyContainerHandle_t, const char *, VRInputComponentHandle_t *p) override { return neu(p); }
  EVRInputError UpdatePoseComponent(VRInputComponentHandle_t, const HmdMatrix34_t *, double) override { return VRInputError_None; }
  EVRInputError CreateEyeTrackingComponent(PropertyContainerHandle_t, const char *, VRInputComponentHandle_t *p) override { return neu(p); }
  EVRInputError UpdateEyeTrackingComponent(VRInputComponentHandle_t, const VREyeTrackingData_t *, double) override { return VRInputError_None; }
} input;
struct Protokoll : IVRDriverLog { void Log(const char *s) override { std::printf("    %s\n", s); } } lg;
struct Ctx : IVRDriverContext {
  void *GetGenericInterface(const char *v, EVRInitError *e) override {
    if (e) *e = VRInitError_None;
    if (!std::strcmp(v, IVRServerDriverHost_Version)) return &host; if (!std::strcmp(v, IVRProperties_Version)) return &props;
    if (!std::strcmp(v, IVRDriverInput_Version)) return &input; if (!std::strcmp(v, IVRDriverLog_Version)) return &lg;
    static int dummy; return &dummy; }                                // nur auf "nicht null" geprueft
  DriverHandle_t GetDriverHandle() override { return 1; }
} ctx;
int fehler = 0;
void pruefe(const char *w, bool ok) { std::printf("%s %s\n", ok ? "OK  " : "XX  ", w); if (!ok) ++fehler; }
double jetzt() { LARGE_INTEGER a, f; QueryPerformanceCounter(&a); QueryPerformanceFrequency(&f); return double(a.QuadPart) / double(f.QuadPart); }
int main(int c, char **v) {
  if (c < 2) return 2;
  HANDLE alt = OpenFileMappingA(FILE_MAP_READ, FALSE, "Local\\PSVR2HandTrackingFeed"); if (alt) { std::puts("Feed schon in Benutzung, Abbruch"); return 2; }
  HMODULE m = LoadLibraryA(v[1]); if (!m) { std::printf("DLL nicht geladen %lu\n", GetLastError()); return 2; }
  auto fab = reinterpret_cast<void *(*)(const char *, int *)>(GetProcAddress(m, "HmdDriverFactory"));
  int r = 0; auto *pr = static_cast<IServerTrackedDeviceProvider *>(fab(IServerTrackedDeviceProvider_Version, &r));
  if (!pr || pr->Init(&ctx) != VRInitError_None) { std::puts("Init fehlgeschlagen"); return 2; }
  HANDLE hm = OpenFileMappingA(FILE_MAP_ALL_ACCESS, FALSE, "Local\\PSVR2HandTrackingFeed");
  auto *f = static_cast<HandFeed *>(MapViewOfFile(hm, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(HandFeed))); if (!f) return 2;
  uint32_t seq = 0;
  auto lauf = [&](double s, bool dienst, uint32_t hf) {
    for (double e = jetzt() + s; jetzt() < e; Sleep(10)) {
      if (dienst) { f->seq = seq * 2 + 1; f->magic = kFeedMagic; f->version = 3; f->timestamp = jetzt() - 0.05;
        for (int k = 0; k < 2; ++k) { HandData &h = f->hands[k]; h.valid = 1; h.hflags = hf; h.pos[0] = float(k * 0.2 + 1e-4 * (seq % 7)); h.pos[1] = 1.2f; h.pos[2] = -0.4f; h.quat[3] = 1.f; for (int b = 0; b < 31; ++b) h.bone_pos[b][3] = h.bone_quat[b][3] = 1.f; }
        ++seq; f->seq = seq * 2; }
      pr->RunFrame(); } };
  lauf(1.0, false, 0);      pruefe("ohne Handtracking kein Geraet in SteamVR", host.added == 0 && host.n[1] + host.n[2] == 0);
  lauf(1.0, true, 0x200);   pruefe("Handtracking an: zwei Haende verbunden und gueltig", host.added == 2 && host.p[1].deviceIsConnected && host.p[2].deviceIsConnected && host.p[1].poseIsValid && host.p[2].poseIsValid);
  pruefe("Vorrang gesetzt", props.prio == 1000);
  lauf(2.0, false, 0);      pruefe("2 s Pause: noch angemeldet", host.p[1].deviceIsConnected && host.p[2].deviceIsConnected);
  lauf(1.5, false, 0);      pruefe("Handtracking aus: beide abgemeldet", !host.p[1].deviceIsConnected && !host.p[2].deviceIsConnected && !host.p[1].poseIsValid && !host.p[2].poseIsValid);
  pruefe("Vorrang zurueckgenommen", props.prio == -100);
  int n = host.n[1]; lauf(0.5, false, 0); pruefe("abgemeldet: keine weiteren Meldungen", host.n[1] == n);
  lauf(0.5, true, 0);       pruefe("wieder an: verbunden, nicht doppelt angemeldet", host.added == 2 && host.p[1].deviceIsConnected && host.p[2].poseIsValid);
  for (auto *d : host.d) d->Deactivate();
  UnmapViewOfFile(f); CloseHandle(hm); pr->Cleanup();
  std::printf("ERGEBNIS: %s\n", fehler ? "NICHT BESTANDEN" : "BESTANDEN"); return fehler ? 1 : 0;
}
