// PSVR2 Handtracking-Treiber: zwei virtuelle Haende (Index-Controller-Profil) mit Skelett und eigenem Handmodell.
// Modus "haende": Pose aus der Kamera. Modus "controller": Pose = echter Controller am Handgelenk * gelernter Versatz, Finger aus der Kamera.
// Die Handdaten kommen von einem Hintergrunddienst ueber Shared Memory und werden als NICHT vertrauenswuerdig behandelt.
#define NOMINMAX
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <openvr_driver.h>
#include <cmath>
#include <cstring>
#include <cstdio>
#include <algorithm>
#include <string>
#include "hand_feed.h"

using namespace vr;

namespace {

struct Quat { double x, y, z, w; };
struct Vec3 { double x, y, z; };

Quat qmul(const Quat &a, const Quat &b) {
  return {a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y, a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x,
          a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w, a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z};
}
// Skelett-Konvention (Valve Driver_API_Documentation.md, "Bone Structure"): Wurzelknochen = Identitaet auf /pose/raw, das Handgelenk
// (Knochen 1) traegt den Versatz. Unser Retargeter liefert dagegen eine um 180 Grad um Y gedrehte Wurzel; Spiele, die die Wurzel
// ignorieren (Hand Lab), zeigten die Hand rueckwaerts ("Arme ueber Kreuz"). Werte W aus Valves handskeletonsimulation/hand_simulation.cpp.
// Gemeldete Pose = Hand * Y180 * W^-1 (ueber qDriverFromHead), Knochen 0 = Identitaet, Knochen 1 = W, Aux = letztes Fingerglied.
constexpr double IDX_T[2][3] = {{-0.034038, 0.036503, 0.164722}, {0.034038, 0.036503, 0.164722}};
constexpr double IDX_Q[2][4] = {{-0.078608, -0.920279, 0.379296, -0.055147}, {-0.078608, 0.920279, -0.379296, -0.055147}};   // x,y,z,w
Vec3 qrot(const Quat &q, const Vec3 &v);
Vec3 qrot(const Quat &q, const Vec3 &v) {
  // v' = q * v * q^-1
  Quat p{v.x, v.y, v.z, 0.0}; Quat qi{-q.x, -q.y, -q.z, q.w};
  Quat r = qmul(qmul(q, p), qi); return {r.x, r.y, r.z};
}
bool finite3(const float *v, int n) { for (int i = 0; i < n; ++i) if (!std::isfinite(v[i])) return false; return true; }
// Live-Test 2 (2026-12-13): Interpolation war ruhig, aber zu spaet (Kameralatenz + 1 Bild). Jetzt Vorhersage bis "jetzt" mit
// geglaetteter Geschwindigkeit; die angezeigte Lage folgt der Vorhersage weich (Zeitkonstante TAU_S) und laeuft mit der Geschwindigkeit
// mit -> keine Treppen bei 30 Hz Kamera, kaum Verzoegerung. In Bildluecken (Bewegungsunschaerfe) gleitet die Hand hoechstens VORAUS_MAX_S weiter.
constexpr double VORAUS_MAX_S = 0.12;
constexpr double TAU_S = 0.040;            // Nachtest 2026-12-19 (Mitschnitt nachgerechnet): 25 -> 40 ms = 20-40 % weniger Ruckeln bei gleichem Lagefehler
constexpr double ANGEMELDET_S = 3.0;        // so lange nach dem letzten Feed-Bild bleiben die Haende in SteamVR angemeldet
constexpr double NEU_S = 0.25;               // Trennzeit beim Wechsel der Handrolle
constexpr double SPRUNG_V = 5.0, SPRUNG_M = 0.08;   // schneller und weiter = Versetzen (Wiedereintritt, Seitentausch), keine Bewegung
constexpr double SKEL_TAU_S = 0.030;      // Nachfuehrzeit der Fingerknochen (Skelett) je Frame
constexpr double HALTE_S = 0.4;           // so lange bleibt die letzte Lage sichtbar (Rand: kurz verloren -> nicht verschwinden)
bool normalize(Quat &q);
Vec3 qlog(Quat q) {   // Einheitsquaternion -> Drehvektor (rad)
  if (q.w < 0) { q.x = -q.x; q.y = -q.y; q.z = -q.z; q.w = -q.w; }
  double s = std::sqrt(q.x * q.x + q.y * q.y + q.z * q.z); if (s < 1e-12) return {0, 0, 0};
  double a = 2.0 * std::atan2(s, q.w) / s; return {q.x * a, q.y * a, q.z * a};
}
Quat qexp(const Vec3 &v) {
  double th = std::sqrt(v.x * v.x + v.y * v.y + v.z * v.z); if (th < 1e-12) return {0, 0, 0, 1};
  double s = std::sin(th / 2) / th; return {v.x * s, v.y * s, v.z * s, std::cos(th / 2)};
}
Quat slerp(Quat a, Quat b, double u) {
  double d = a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;
  if (d < 0) { b = {-b.x, -b.y, -b.z, -b.w}; d = -d; }
  double ka, kb;
  if (d > 0.9995) { ka = 1 - u; kb = u; }
  else { double th = std::acos(std::min(1.0, d)), s = std::sin(th); ka = std::sin((1 - u) * th) / s; kb = std::sin(u * th) / s; }
  Quat r{ka * a.x + kb * b.x, ka * a.y + kb * b.y, ka * a.z + kb * b.z, ka * a.w + kb * b.w}; normalize(r); return r;
}
bool normalize(Quat &q) {
  double n = std::sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
  if (!(n > 1e-6)) return false; q.x /= n; q.y /= n; q.z /= n; q.w /= n; return true;
}
Quat quatFromMatrix(const HmdMatrix34_t &m) {
  double t = m.m[0][0] + m.m[1][1] + m.m[2][2]; Quat q;
  if (t > 0) { double s = std::sqrt(t + 1.0) * 2; q = {(m.m[2][1] - m.m[1][2]) / s, (m.m[0][2] - m.m[2][0]) / s, (m.m[1][0] - m.m[0][1]) / s, 0.25 * s}; }
  else if (m.m[0][0] > m.m[1][1] && m.m[0][0] > m.m[2][2]) { double s = std::sqrt(1.0 + m.m[0][0] - m.m[1][1] - m.m[2][2]) * 2; q = {0.25 * s, (m.m[0][1] + m.m[1][0]) / s, (m.m[0][2] + m.m[2][0]) / s, (m.m[2][1] - m.m[1][2]) / s}; }
  else if (m.m[1][1] > m.m[2][2]) { double s = std::sqrt(1.0 + m.m[1][1] - m.m[0][0] - m.m[2][2]) * 2; q = {(m.m[0][1] + m.m[1][0]) / s, 0.25 * s, (m.m[1][2] + m.m[2][1]) / s, (m.m[0][2] - m.m[2][0]) / s}; }
  else { double s = std::sqrt(1.0 + m.m[2][2] - m.m[0][0] - m.m[1][1]) * 2; q = {(m.m[0][2] + m.m[2][0]) / s, (m.m[1][2] + m.m[2][1]) / s, 0.25 * s, (m.m[1][0] - m.m[0][1]) / s}; }
  normalize(q); return q;
}
double nowSeconds() {
  static LARGE_INTEGER f = [] { LARGE_INTEGER x; QueryPerformanceFrequency(&x); return x; }();
  LARGE_INTEGER c; QueryPerformanceCounter(&c); return double(c.QuadPart) / double(f.QuadPart);
}
void logf_(const char *fmt, ...) {
  char buf[512]; va_list ap; va_start(ap, fmt); vsnprintf(buf, sizeof buf, fmt, ap); va_end(ap);
  if (VRDriverLog()) VRDriverLog()->Log(buf);
}

HANDLE g_map = nullptr; HandFeed *g_feed = nullptr;

// Verlauf der Kopfpose (Treiberraum), damit eine Handpose mit der Kopfpose zum Aufnahmezeitpunkt verrechnet werden kann.
struct HmdSample { double t; Vec3 p; Quat q; };
constexpr int kHist = 256;
HmdSample g_hist[kHist]; int g_histHead = 0, g_histCount = 0;
void pushHist(const TrackedDevicePose_t &hp) {
  if (!hp.bPoseIsValid) return;
  HmdSample s; s.t = nowSeconds(); s.q = quatFromMatrix(hp.mDeviceToAbsoluteTracking);
  s.p = {hp.mDeviceToAbsoluteTracking.m[0][3], hp.mDeviceToAbsoluteTracking.m[1][3], hp.mDeviceToAbsoluteTracking.m[2][3]};
  g_hist[g_histHead] = s; g_histHead = (g_histHead + 1) % kHist; if (g_histCount < kHist) ++g_histCount;
}
// Kopfpose zur Zeit t (linear/nlerp interpoliert, ausserhalb des Verlaufs auf den Rand begrenzt). false bei leerem Verlauf oder zu altem t.
bool histAt(double t, Vec3 &p, Quat &q) {
  if (g_histCount == 0) return false;
  auto at = [&](int i) -> const HmdSample & { return g_hist[(g_histHead - g_histCount + i + kHist) % kHist]; };
  const HmdSample &first = at(0), &last = at(g_histCount - 1);
  if (t < first.t - 0.3) return false;
  if (t <= first.t) { p = first.p; q = first.q; return true; }
  if (t >= last.t) { p = last.p; q = last.q; return true; }
  for (int i = g_histCount - 1; i > 0; --i) {
    const HmdSample &a = at(i - 1), &b = at(i);
    if (a.t <= t && t <= b.t) {
      double f = (b.t > a.t) ? (t - a.t) / (b.t - a.t) : 0.0;
      p = {a.p.x + (b.p.x - a.p.x) * f, a.p.y + (b.p.y - a.p.y) * f, a.p.z + (b.p.z - a.p.z) * f};
      double d = a.q.x * b.q.x + a.q.y * b.q.y + a.q.z * b.q.z + a.q.w * b.q.w; double sg = d < 0 ? -1.0 : 1.0;
      q = {a.q.x + (sg * b.q.x - a.q.x) * f, a.q.y + (sg * b.q.y - a.q.y) * f, a.q.z + (sg * b.q.z - a.q.z) * f, a.q.w + (sg * b.q.w - a.q.w) * f};
      return normalize(q);
    }
  }
  p = last.p; q = last.q; return true;
}

bool openFeed() {
  // Standard-DACL: nur derselbe Benutzer (und Administratoren/SYSTEM) kann das Mapping oeffnen.
  g_map = CreateFileMappingA(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, sizeof(HandFeed), "Local\\PSVR2HandTrackingFeed");
  if (!g_map) return false;
  g_feed = static_cast<HandFeed *>(MapViewOfFile(g_map, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(HandFeed)));
  if (!g_feed) { CloseHandle(g_map); g_map = nullptr; return false; }
  return true;
}

// Seqlock-Lesen mit Kopie. Liefert false bei ungueltigen/gerade geschriebenen Daten.
bool readFeed(HandFeed &out) {
  if (!g_feed) return false;
  for (int tries = 0; tries < 4; ++tries) {
    uint32_t s1 = *reinterpret_cast<volatile uint32_t *>(&g_feed->seq);
    if (s1 & 1u) continue;
    std::memcpy(&out, g_feed, sizeof(HandFeed));
    MemoryBarrier();
    uint32_t s2 = *reinterpret_cast<volatile uint32_t *>(&g_feed->seq);
    if (s1 == s2) return out.magic == kFeedMagic && out.version >= kFeedVersionMin && out.version <= kFeedVersionMax;
  }
  return false;
}

// Aussehen: eigene Rendermodelle (resources/rendermodels) bzw. Index-Controller. Reihenfolge wie steuerung.AUSSEHEN.
// Eigene Stile gibt es je Handform-Variante (handposen.VARIANTEN, Endung _p<k>), weil SteamVR-Rendermodelle statisch sind.
constexpr int kStile = 5, kVarianten = 56;   // handposen.VARIANTEN: 54 Fingerkombinationen + 2 Pinch (Live-Test 3)
std::string renderModel(int stil, int side, int variante) {
  static const char *stilName[kStile] = {"quest3", "hell", "dunkel", nullptr, "unsichtbar"};
  if (stil < 0 || stil >= kStile) stil = 0;
  if (!stilName[stil]) return side ? "{indexcontroller}valve_controller_knu_1_0_right" : "{indexcontroller}valve_controller_knu_1_0_left";
  if (variante < 0 || variante >= kVarianten) variante = 0;
  char buf[96]; std::snprintf(buf, sizeof buf, "{psvr2hands}psvr2hands_%s_%s_p%d", stilName[stil], side ? "right" : "left", variante);
  return buf;
}

class HandDevice : public ITrackedDeviceServerDriver {
 public:
  explicit HandDevice(int side) : m_side(side) {
    m_serial = side == 0 ? "PSVR2HAND_LEFT" : "PSVR2HAND_RIGHT";
  }
  const char *Serial() const { return m_serial.c_str(); }

  EVRInitError Activate(uint32_t id) override {
    m_id = id;
    PropertyContainerHandle_t c = VRProperties()->TrackedDeviceToPropertyContainer(id);
    m_container = c;
    VRProperties()->SetStringProperty(c, Prop_TrackingSystemName_String, "psvr2hands");
    VRProperties()->SetStringProperty(c, Prop_ModelNumber_String, m_side == 0 ? "PSVR2 Hand Left" : "PSVR2 Hand Right");
    VRProperties()->SetStringProperty(c, Prop_SerialNumber_String, m_serial.c_str());
    VRProperties()->SetStringProperty(c, Prop_ManufacturerName_String, "Selfmade");
    VRProperties()->SetStringProperty(c, Prop_RenderModelName_String, renderModel(m_stil, m_side, m_var).c_str());
    VRProperties()->SetStringProperty(c, Prop_ControllerType_String, "knuckles");
    VRProperties()->SetStringProperty(c, Prop_InputProfilePath_String, "{indexcontroller}/input/index_controller_profile.json");
    VRProperties()->SetInt32Property(c, Prop_ControllerRoleHint_Int32, m_side == 0 ? TrackedControllerRole_LeftHand : TrackedControllerRole_RightHand);
    // Eigene Hand-Statussymbole statt der Index-Controller-Symbole (Test 2026-12-23: "die 2 Cs ... verstehe ich nicht"); icons_zeichnen.py
    {
      const std::string h = std::string("{psvr2hands}/icons/hand_") + (m_side == 0 ? "left" : "right") + "_";
      const std::pair<ETrackedDeviceProperty, const char *> icons[] = {
          {Prop_NamedIconPathDeviceOff_String, "off@2x.png"}, {Prop_NamedIconPathDeviceSearching_String, "searching@2x.png"},
          {Prop_NamedIconPathDeviceSearchingAlert_String, "searching_alert@2x.png"}, {Prop_NamedIconPathDeviceReady_String, "ready@2x.png"},
          {Prop_NamedIconPathDeviceReadyAlert_String, "ready_alert@2x.png"}, {Prop_NamedIconPathDeviceNotReady_String, "notready@2x.png"},
          {Prop_NamedIconPathDeviceStandby_String, "standby@2x.png"}, {Prop_NamedIconPathDeviceStandbyAlert_String, "standby_alert@2x.png"},
          {Prop_NamedIconPathDeviceAlertLow_String, "alert_low@2x.png"}};
      for (const auto &i : icons) VRProperties()->SetStringProperty(c, i.first, (h + i.second).c_str());
    }
    // Echte Controller (PS VR2 Sense: Prioritaet 0) haben immer Vorrang: sind sie eingeschaltet, behalten SIE die Handrolle
    // (Menue, Tasten, Spiele). Die Kamerahaende uebernehmen die Rolle nur, wenn kein echter Controller dieser Seite verbunden ist.
    // (Test 2026-12-13: Prioritaet 1000 nahm den Sense-Controllern die Rollen -> kein Menue, keine Tasten.)
    VRProperties()->SetInt32Property(c, Prop_ControllerHandSelectionPriority_Int32, -100);
    VRProperties()->SetInt32Property(c, Prop_DeviceClass_Int32, TrackedDeviceClass_Controller);

    const char *skelName = m_side == 0 ? "/input/skeleton/left" : "/input/skeleton/right";
    const char *skelPath = m_side == 0 ? "/skeleton/hand/left" : "/skeleton/hand/right";
    EVRInputError e = VRDriverInput()->CreateSkeletonComponent(c, skelName, skelPath, "/pose/raw", VRSkeletalTracking_Full, nullptr, 0, &m_skel);
    if (e != VRInputError_None) logf_("psvr2hands: CreateSkeletonComponent Fehler %d", int(e));
    VRDriverInput()->CreateBooleanComponent(c, "/input/trigger/click", &m_trigClick);
    VRDriverInput()->CreateScalarComponent(c, "/input/trigger/value", &m_trigVal, VRScalarType_Absolute, VRScalarUnits_NormalizedOneSided);
    VRDriverInput()->CreateScalarComponent(c, "/input/grip/value", &m_gripVal, VRScalarType_Absolute, VRScalarUnits_NormalizedOneSided);
    VRDriverInput()->CreateBooleanComponent(c, "/input/grip/click", &m_gripClick);
    logf_("psvr2hands: %s aktiviert (id %u)", m_serial.c_str(), id);
    return VRInitError_None;
  }
  void Deactivate() override { m_id = k_unTrackedDeviceIndexInvalid; }
  void EnterStandby() override {}
  void *GetComponent(const char *) override { return nullptr; }
  void DebugRequest(const char *, char *resp, uint32_t n) override { if (n) resp[0] = 0; }
  DriverPose_t GetPose() override { return m_pose; }

  uint32_t Id() const { return m_id; }
  // Stand-by von SteamVR: "Suche"/"nicht bereit" zeigen dann den grauen Mittelfinger statt des farbigen (Test 2026-12-23); nur Symbole, kein Verhalten
  void Ruhe(bool an) {
    if (m_id == k_unTrackedDeviceIndexInvalid) return;
    PropertyContainerHandle_t c = VRProperties()->TrackedDeviceToPropertyContainer(m_id);
    const std::string h = std::string("{psvr2hands}/icons/hand_") + (m_side == 0 ? "left" : "right") + "_";
    VRProperties()->SetStringProperty(c, Prop_NamedIconPathDeviceSearching_String, (h + (an ? "standby@2x.png" : "searching@2x.png")).c_str());
    VRProperties()->SetStringProperty(c, Prop_NamedIconPathDeviceSearchingAlert_String, (h + (an ? "standby_alert@2x.png" : "searching_alert@2x.png")).c_str());
    VRProperties()->SetStringProperty(c, Prop_NamedIconPathDeviceNotReady_String, (h + (an ? "standby@2x.png" : "notready@2x.png")).c_str());
  }
  void SetOther(uint32_t id) { m_otherId = id; }

  // Handtracking laeuft nicht (mehr): Haende in SteamVR als nicht verbunden melden, damit Spiele nur die echten Controller sehen.
  void Abmelden() {
    if (m_id == k_unTrackedDeviceIndexInvalid || !m_verbunden) return;
    releaseInput(); m_cur.ok = m_prev.ok = false; m_ctrlT = m_gemeldetT = m_dispT = -1.0; m_vel = m_vf = m_wf = {0, 0, 0};
    if (m_vorrang) { m_vorrang = false; VRProperties()->SetInt32Property(m_container, Prop_ControllerHandSelectionPriority_Int32, -100); }
    DriverPose_t p = m_pose; p.deviceIsConnected = false; p.poseIsValid = false; p.result = TrackingResult_Uninitialized;
    for (int k = 0; k < 3; ++k) p.vecVelocity[k] = 0.0;
    m_pose = p; m_verbunden = false;
    VRServerDriverHost()->TrackedDevicePoseUpdated(m_id, p, sizeof(DriverPose_t));
    logf_("psvr2hands: %s abgemeldet (Handtracking laeuft nicht)", m_serial.c_str());
  }

  // poses = Raw-Posen aller Geraete (k_unMaxTrackedDeviceCount Eintraege) zum jetzigen Zeitpunkt.
  void Update(const HandFeed *feed, bool feedOk, const TrackedDevicePose_t *poses) {
    if (m_id == k_unTrackedDeviceIndexInvalid) return;
    if (!m_verbunden) { m_verbunden = true; logf_("psvr2hands: %s angemeldet", m_serial.c_str()); }
    const TrackedDevicePose_t *hmd = &poses[k_unTrackedDeviceIndex_Hmd];
    DriverPose_t p; std::memset(&p, 0, sizeof p);
    p.qWorldFromDriverRotation = {1, 0, 0, 0}; p.qDriverFromHeadRotation = {1, 0, 0, 0};
    {
      Quat w{IDX_Q[m_side][0], IDX_Q[m_side][1], IDX_Q[m_side][2], IDX_Q[m_side][3]}; normalize(w); Quat wi{-w.x, -w.y, -w.z, w.w};
      wi = qmul({0, 1, 0, 0}, wi);                                        // Y180 * W^-1
      Vec3 tt = qrot(wi, {IDX_T[m_side][0], IDX_T[m_side][1], IDX_T[m_side][2]});
      p.qDriverFromHeadRotation = {wi.w, wi.x, wi.y, wi.z};
      p.vecDriverFromHeadTranslation[0] = -tt.x; p.vecDriverFromHeadTranslation[1] = -tt.y; p.vecDriverFromHeadTranslation[2] = -tt.z;
    }
    p.qRotation = {1, 0, 0, 0}; p.deviceIsConnected = true; p.poseTimeOffset = 0.0;
    const double now = nowSeconds();
    if (feedOk && feed->seq != m_lastSeq) {
      m_lastSeq = feed->seq;
      const HandData &h = feed->hands[m_side];
      double tc = feed->timestamp, age = now - tc;   // tc = Aufnahmezeit des Kamerabilds (QPC-Sekunden)
      bool frisch = std::isfinite(tc) && age >= 0.0 && age < 0.25;
      // Aussehen (Version 3): Rendermodell bei Aenderung von Stil oder Handform (hflags Bit 16-23, nur bei getrackter Hand) umstellen.
      // Handform hoechstens alle 0,1 s wechseln (der Dienst filtert bereits mit Hysterese).
      if (feed->version >= 3) {
        int stil = int((feed->flags >> 8) & 0xFFu), var = m_var;
        if (h.valid == 1 && stil != 3) { int v = int((h.hflags >> 16) & 0xFFu); if (v < kVarianten) var = v; }
        if (stil < kStile && (stil != m_stil || (var != m_var && now - m_varT > 0.1))) {
          m_stil = stil; m_var = var; m_varT = now;
          VRProperties()->SetStringProperty(m_container, Prop_RenderModelName_String, renderModel(m_stil, m_side, m_var).c_str());
        }
      }
      // Controller-Modus (Version 3): Versatz Handgelenk im Controllerraum uebernehmen
      bool ctrl = false;
      if (feed->version >= 3 && (feed->flags & 1u) && (h.hflags & 0x100u) && frisch) {
        uint32_t idx = (h.hflags & 0xFFu);
        Quat q{h.quat[0], h.quat[1], h.quat[2], h.quat[3]};
        if (idx >= 1 && idx - 1 < k_unMaxTrackedDeviceCount && idx - 1 != m_id && idx - 1 != m_otherId && idx - 1 != k_unTrackedDeviceIndex_Hmd && istController(idx - 1) &&
            finite3(h.pos, 3) && finite3(h.quat, 4) && std::fabs(h.pos[0]) < 0.3f && std::fabs(h.pos[1]) < 0.3f && std::fabs(h.pos[2]) < 0.3f && normalize(q)) {
          m_ctrlIdx = idx - 1; m_offP = {h.pos[0], h.pos[1], h.pos[2]}; m_offQ = q; m_ctrlT = now; ctrl = true;
        }
      }
      if (!ctrl && feed->version >= 3 && !((feed->flags & 1u) && (h.hflags & 0x100u))) m_ctrlT = -1.0;   // Dienst meldet: kein Controller-Modus
      // Handrolle: liegt der echte Controller woanders (Dienst: hflags Bit 9), bekommt die Kamerahand Vorrang, sonst der Controller.
      { const bool vr = feed->version >= 3 && frisch && h.valid == 1 && (h.hflags & 0x200u) != 0;
        if (vr != m_vorrang) {
          m_vorrang = vr; VRProperties()->SetInt32Property(m_container, Prop_ControllerHandSelectionPriority_Int32, vr ? 1000 : -100);
          m_neuBis = now + NEU_S;   // SteamVR wertet den Vorrang nur beim Verbinden aus (Test 2026-12-19): kurz trennen
          logf_("psvr2hands: %s Handrolle %s", m_serial.c_str(), vr ? "Vorrang" : "Controller zuerst"); } }
      if (h.valid == 1 && frisch) m_gemeldetT = now;   // Dienst meldet die Hand weiter (auch nur gehalten): nicht ausblenden
      if (h.valid != 1) { m_cur.ok = false; releaseInput(); }
      else if (ctrl) { if (frisch) pushInput(h); }
      else if (hmd->bPoseIsValid && frisch && finite3(h.pos, 3) && finite3(h.quat, 4) && (std::memcmp(h.pos, m_lastPos, sizeof m_lastPos) != 0 || std::memcmp(h.quat, m_lastQuat, sizeof m_lastQuat) != 0)) {   // gleiche Daten = nur gehalten
        Vec3 lp{h.pos[0], h.pos[1], h.pos[2]}; Quat ql{h.quat[0], h.quat[1], h.quat[2], h.quat[3]};
        Vec3 th; Quat qh;
        if (feed->version >= 2) { th = {0, 0, 0}; qh = {0, 0, 0, 1}; }   // ab Version 2: Pose liegt schon im Treiberraum
        else if (!histAt(tc, th, qh)) { qh = quatFromMatrix(hmd->mDeviceToAbsoluteTracking); th = {hmd->mDeviceToAbsoluteTracking.m[0][3], hmd->mDeviceToAbsoluteTracking.m[1][3], hmd->mDeviceToAbsoluteTracking.m[2][3]}; }
        double dist = feed->version >= 2 ? 0.0 : std::sqrt(lp.x * lp.x + lp.y * lp.y + lp.z * lp.z);   // Treiberraum: Kopfabstand nicht pruefbar
        if (dist < 1.5 && std::fabs(lp.x) < 50 && std::fabs(lp.y) < 50 && std::fabs(lp.z) < 50 && normalize(ql)) {
          Vec3 wp = qrot(qh, lp); Quat qw = qmul(qh, ql); normalize(qw);
          Samp s; s.t = tc; s.p = {th.x + wp.x, th.y + wp.y, th.z + wp.z}; s.q = qw; s.ok = true;
          double dt = s.t - m_cur.t;
          if (m_cur.ok && dt > 0.004 && dt < 0.2) {   // Geschwindigkeit: geglaettet, mit Totzone gegen Messrauschen
            Vec3 v{(s.p.x - m_cur.p.x) / dt, (s.p.y - m_cur.p.y) / dt, (s.p.z - m_cur.p.z) / dt};
            m_vel = {0.7 * m_vel.x + 0.3 * v.x, 0.7 * m_vel.y + 0.3 * v.y, 0.7 * m_vel.z + 0.3 * v.z};
          } else m_vel = {0, 0, 0};
          if (m_cur.ok && s.t > m_cur.t && s.t - m_cur.t < 0.2) {
            m_prev = m_cur; double d = s.t - m_cur.t;
            Vec3 v{(s.p.x - m_cur.p.x) / d, (s.p.y - m_cur.p.y) / d, (s.p.z - m_cur.p.z) / d};
            Quat c{-m_cur.q.x, -m_cur.q.y, -m_cur.q.z, m_cur.q.w}; Vec3 w = qlog(qmul(s.q, c)); w = {w.x / d, w.y / d, w.z / d};
            const double vb = std::sqrt(v.x * v.x + v.y * v.y + v.z * v.z);
            if (vb > SPRUNG_V && vb * d > SPRUNG_M) {   // Nachtest 2026-12-19: Haengelage -> echte Hand wurde als 13 m/s weitergerechnet, Hand schoss ~30 cm uebers Ziel
              m_prev.ok = false; m_vf = {0, 0, 0}; m_wf = {0, 0, 0}; m_vel = {0, 0, 0};
            } else if (std::isfinite(v.x + v.y + v.z + w.x + w.y + w.z)) {
              m_vf = {0.5 * m_vf.x + 0.5 * v.x, 0.5 * m_vf.y + 0.5 * v.y, 0.5 * m_vf.z + 0.5 * v.z};
              m_wf = {0.5 * m_wf.x + 0.5 * w.x, 0.5 * m_wf.y + 0.5 * w.y, 0.5 * m_wf.z + 0.5 * w.z};
            }
          } else { m_prev.ok = false; m_vf = {0, 0, 0}; m_wf = {0, 0, 0}; }
          { double l = now - s.t; if (l >= 0 && l < 0.25) m_lat = m_lat < 0 ? l : 0.9 * m_lat + 0.1 * l; }   // Ankunftslatenz geglaettet
          m_cur = s; std::memcpy(m_lastPos, h.pos, sizeof m_lastPos); std::memcpy(m_lastQuat, h.quat, sizeof m_lastQuat); pushInput(h);
        }
      }
    }
    // Eingaben loslassen, wenn laenger keine Kameradaten kamen (Dienst beendet / Hand weg)
    if (m_inputT > 0 && now - m_inputT > 0.3) releaseInput();
    // Controller-Modus: Pose = aktuelle Controllerpose * Versatz (geringe Latenz), solange der Dienst ihn meldet (max. 1 s alt)
    bool ctrlOk = m_ctrlT > 0 && now - m_ctrlT < 1.0 && m_ctrlIdx < k_unMaxTrackedDeviceCount && poses[m_ctrlIdx].bPoseIsValid &&
                  poses[m_ctrlIdx].eTrackingResult == TrackingResult_Running_OK;
    if (ctrlOk) {
      const HmdMatrix34_t &m = poses[m_ctrlIdx].mDeviceToAbsoluteTracking;
      Quat qc = quatFromMatrix(m); Vec3 pc{m.m[0][3], m.m[1][3], m.m[2][3]};
      Vec3 o = qrot(qc, m_offP); Quat q = qmul(qc, m_offQ);
      if (normalize(q) && std::isfinite(pc.x + pc.y + pc.z + o.x + o.y + o.z)) {
        p.vecPosition[0] = pc.x + o.x; p.vecPosition[1] = pc.y + o.y; p.vecPosition[2] = pc.z + o.z;
        p.qRotation = {q.w, q.x, q.y, q.z};
        const HmdVector3_t &v = poses[m_ctrlIdx].vVelocity;
        if (std::isfinite(v.v[0] + v.v[1] + v.v[2])) { p.vecVelocity[0] = v.v[0]; p.vecVelocity[1] = v.v[1]; p.vecVelocity[2] = v.v[2]; }
      } else ctrlOk = false;
    }
    bool ok = ctrlOk;
    if (!ok && m_cur.ok && (now - m_cur.t < HALTE_S || now - m_gemeldetT < HALTE_S)) {   // Live-Test 2026-12-19: Hand verschwand nach 0,4 s, obwohl der Dienst sie 1,5 s hielt
      ok = true;
      if (m_prev.ok) {
        // Geschwindigkeit mit weicher Totzone (Messrauschen der ruhigen Hand nicht vorausrechnen), begrenzt auf 4 m/s und 6 rad/s
        double sp = std::sqrt(m_vf.x * m_vf.x + m_vf.y * m_vf.y + m_vf.z * m_vf.z), wp = std::sqrt(m_wf.x * m_wf.x + m_wf.y * m_wf.y + m_wf.z * m_wf.z);
        // Live-Test 3: langsame Bewegung "schwer verzoegert" -> Totzone kleiner (voll ab 5 cm/s statt 13 cm/s), Drehung ab 0,4 rad/s
        double kv = std::min(1.0, std::max(0.0, (sp - 0.012) / 0.04)); if (sp > 4.0) kv *= 4.0 / sp;
        double kw = std::min(1.0, std::max(0.0, (wp - 0.12) / 0.3)); if (wp > 6.0) kw *= 6.0 / wp;
        Vec3 v{m_vf.x * kv, m_vf.y * kv, m_vf.z * kv}, w{m_wf.x * kw, m_wf.y * kw, m_wf.z * kw};
        double ahead = std::min(VORAUS_MAX_S, std::max(0.0, now - m_cur.t));
        bool gleitet = now - m_cur.t < VORAUS_MAX_S;   // danach steht die Hand (Geschwindigkeit 0 an SteamVR)
        Vec3 zp{m_cur.p.x + v.x * ahead, m_cur.p.y + v.y * ahead, m_cur.p.z + v.z * ahead};
        Quat zq = qmul(qexp({w.x * ahead, w.y * ahead, w.z * ahead}), m_cur.q); normalize(zq);
        double dt = now - m_dispT;
        double ex = zp.x - m_dp.x, ey = zp.y - m_dp.y, ez = zp.z - m_dp.z;
        if (m_dispT < 0 || dt <= 0 || dt > 0.2 || ex * ex + ey * ey + ez * ez > 0.04) { m_dp = zp; m_dq = zq; }
        else {
          if (gleitet) { m_dp = {m_dp.x + v.x * dt, m_dp.y + v.y * dt, m_dp.z + v.z * dt}; m_dq = qmul(qexp({w.x * dt, w.y * dt, w.z * dt}), m_dq); normalize(m_dq); }
          double a = 1.0 - std::exp(-dt / TAU_S);
          m_dp = {m_dp.x + a * (zp.x - m_dp.x), m_dp.y + a * (zp.y - m_dp.y), m_dp.z + a * (zp.z - m_dp.z)};
          m_dq = slerp(m_dq, zq, a); normalize(m_dq);
        }
        m_dispT = now;
        p.vecPosition[0] = m_dp.x; p.vecPosition[1] = m_dp.y; p.vecPosition[2] = m_dp.z;
        p.qRotation = {m_dq.w, m_dq.x, m_dq.y, m_dq.z};
        if (gleitet) { p.vecVelocity[0] = v.x; p.vecVelocity[1] = v.y; p.vecVelocity[2] = v.z; }
        else { p.vecVelocity[0] = p.vecVelocity[1] = p.vecVelocity[2] = 0.0; }
        p.poseIsValid = true; p.result = TrackingResult_Running_OK; Melde(p); return;
      }
      m_dispT = -1.0;
      double sp = std::sqrt(m_vel.x * m_vel.x + m_vel.y * m_vel.y + m_vel.z * m_vel.z);
      double k = std::min(1.0, std::max(0.0, (sp - 0.08) / 0.12));            // Totzone 0.08 m/s
      if (sp > 4.0) k *= 4.0 / sp;                                          // hoechstens 4 m/s
      double ahead = std::min(0.12, std::max(0.0, now - m_cur.t));           // Latenz bis jetzt ausgleichen
      p.vecPosition[0] = m_cur.p.x + m_vel.x * k * ahead; p.vecPosition[1] = m_cur.p.y + m_vel.y * k * ahead; p.vecPosition[2] = m_cur.p.z + m_vel.z * k * ahead;
      p.qRotation = {m_cur.q.w, m_cur.q.x, m_cur.q.y, m_cur.q.z};           // HmdQuaternion_t: w,x,y,z
    }
    p.poseIsValid = ok; p.result = ok ? TrackingResult_Running_OK : TrackingResult_Running_OutOfRange;
    Melde(p);
  }

 private:
  void Melde(DriverPose_t &p) {
    if (nowSeconds() < m_neuBis) { p.deviceIsConnected = false; p.poseIsValid = false; p.result = TrackingResult_Uninitialized; }
    m_pose = p; VRServerDriverHost()->TrackedDevicePoseUpdated(m_id, p, sizeof(DriverPose_t));
  }
  // Geraeteklasse des Zielgeraets pruefen (nur echte Controller, keine Basisstation/Tracker); Ergebnis je Index zwischengespeichert.
  bool istController(uint32_t idx) {
    if (idx == m_klasseIdx) return m_klasseOk;
    ETrackedPropertyError err = TrackedProp_Success;
    int32_t k = VRProperties()->GetInt32Property(VRProperties()->TrackedDeviceToPropertyContainer(idx), Prop_DeviceClass_Int32, &err);
    m_klasseIdx = idx; m_klasseOk = err == TrackedProp_Success && k == TrackedDeviceClass_Controller; return m_klasseOk;
  }
  void releaseInput() {
    if (!m_inputAktiv) return;
    VRDriverInput()->UpdateScalarComponent(m_trigVal, 0.f, 0.0); VRDriverInput()->UpdateBooleanComponent(m_trigClick, false, 0.0);
    VRDriverInput()->UpdateScalarComponent(m_gripVal, 0.f, 0.0); VRDriverInput()->UpdateBooleanComponent(m_gripClick, false, 0.0);
    m_inputAktiv = false; m_inputT = -1.0;
  }
  void pushInput(const HandData &h) {
    VRBoneTransform_t bones[31];
    for (int i = 0; i < 31; ++i) {
      const float *bp = h.bone_pos[i], *bq = h.bone_quat[i];
      Quat q{bq[0], bq[1], bq[2], bq[3]};
      if (!finite3(bp, 4) || !finite3(bq, 4) || !normalize(q)) return;   // ganzes Skelett verwerfen
      if (std::fabs(bp[0]) > 0.3f || std::fabs(bp[1]) > 0.3f || std::fabs(bp[2]) > 0.3f) return;
      bones[i].position = {bp[0], bp[1], bp[2], 1.0f};
      bones[i].orientation = {float(q.w), float(q.x), float(q.y), float(q.z)};   // HmdQuaternionf_t: w,x,y,z
    }
    {   // Index-Konvention: Handgelenk relativ zur Controller-Wurzel, Aux-Knochen (Index 26-30, Kinder der Wurzel) mitnehmen
      Quat w{IDX_Q[m_side][0], IDX_Q[m_side][1], IDX_Q[m_side][2], IDX_Q[m_side][3]}; normalize(w);
      Vec3 tw{IDX_T[m_side][0], IDX_T[m_side][1], IDX_T[m_side][2]};
      bones[0].position = {0.f, 0.f, 0.f, 1.f}; bones[0].orientation = {1.f, 0.f, 0.f, 0.f};
      auto mal = [&](Vec3 pp, Quat pq, int i, Vec3 &op, Quat &oq) {         // Eltern (pp,pq) * lokaler Knochen i
        Vec3 r = qrot(pq, {bones[i].position.v[0], bones[i].position.v[1], bones[i].position.v[2]}); op = {pp.x + r.x, pp.y + r.y, pp.z + r.z};
        oq = qmul(pq, {bones[i].orientation.x, bones[i].orientation.y, bones[i].orientation.z, bones[i].orientation.w}); normalize(oq);
      };
      auto setze = [&](int i, Vec3 p, Quat q) {
        bones[i].position = {float(p.x), float(p.y), float(p.z), 1.0f}; bones[i].orientation = {float(q.w), float(q.x), float(q.y), float(q.z)};
      };
      Vec3 wp; Quat wq; mal(tw, w, 1, wp, wq); setze(1, wp, wq);
      constexpr int ERSTER[5] = {2, 6, 11, 16, 21}, LETZTER[5] = {4, 9, 14, 19, 24};
      for (int f = 0; f < 5; ++f) {                                         // Aux 26-30: bisher starr in Ruhelage, jetzt wie das letzte Glied
        Vec3 p = wp; Quat q = wq; for (int i = ERSTER[f]; i <= LETZTER[f]; ++i) { Vec3 np; Quat nq; mal(p, q, i, np, nq); p = np; q = nq; }
        setze(26 + f, p, q);
      }
    }
    // Live-Test Hand Lab (2026-12-14): Finger "zittern und ruckeln" - Skelett kam nur mit Kamerarate (30/60 Hz) in Stufen.
    // Jetzt Ziel merken; Skelett() fuehrt die angezeigten Knochen in jedem Frame weich nach (SKEL_TAU_S).
    std::memcpy(m_bt, bones, sizeof m_bt); m_btOk = true;
    float pinch = std::isfinite(h.pinch) ? std::min(1.f, std::max(0.f, h.pinch)) : 0.f;
    float grip = std::isfinite(h.grip) ? std::min(1.f, std::max(0.f, h.grip)) : 0.f;
    VRDriverInput()->UpdateScalarComponent(m_trigVal, pinch, 0.0);
    VRDriverInput()->UpdateBooleanComponent(m_trigClick, pinch > 0.85f, 0.0);
    VRDriverInput()->UpdateScalarComponent(m_gripVal, grip, 0.0);
    VRDriverInput()->UpdateBooleanComponent(m_gripClick, grip > 0.85f, 0.0);
    m_inputAktiv = true; m_inputT = nowSeconds();
  }

public:
  void Skelett() {
    if (!m_btOk || !m_skel) return;
    const double now = nowSeconds(); double dt = now - m_skT; m_skT = now;
    double a = (!m_bdOk || dt <= 0 || dt > 0.2) ? 1.0 : 1.0 - std::exp(-dt / SKEL_TAU_S);
    for (int i = 0; i < 31; ++i) {
      if (a >= 1.0) { m_bd[i] = m_bt[i]; continue; }
      for (int k = 0; k < 3; ++k) { float *d = &m_bd[i].position.v[k]; *d = float(*d + a * (m_bt[i].position.v[k] - *d)); }
      Quat q0{m_bd[i].orientation.x, m_bd[i].orientation.y, m_bd[i].orientation.z, m_bd[i].orientation.w};
      Quat q1{m_bt[i].orientation.x, m_bt[i].orientation.y, m_bt[i].orientation.z, m_bt[i].orientation.w};
      Quat q = slerp(q0, q1, a); normalize(q); m_bd[i].orientation = {float(q.w), float(q.x), float(q.y), float(q.z)};
    }
    m_bdOk = true;
    VRDriverInput()->UpdateSkeletonComponent(m_skel, VRSkeletalMotionRange_WithController, m_bd, 31);
    VRDriverInput()->UpdateSkeletonComponent(m_skel, VRSkeletalMotionRange_WithoutController, m_bd, 31);
  }
private:
  VRBoneTransform_t m_bt[31], m_bd[31]; bool m_btOk = false, m_bdOk = false; double m_skT = -1.0;
  int m_side; std::string m_serial; uint32_t m_id = k_unTrackedDeviceIndexInvalid; PropertyContainerHandle_t m_container = 0;
  VRInputComponentHandle_t m_skel = 0, m_trigClick = 0, m_trigVal = 0, m_gripVal = 0, m_gripClick = 0;
  DriverPose_t m_pose{};
  struct Samp { double t = 0; Vec3 p{0, 0, 0}; Quat q{0, 0, 0, 1}; bool ok = false; };
  Samp m_cur, m_prev; double m_lat = -1.0; Vec3 m_vf{0, 0, 0}, m_wf{0, 0, 0}, m_dp{0, 0, 0}; Quat m_dq{0, 0, 0, 1}; double m_dispT = -1.0; Vec3 m_vel{0, 0, 0}; uint32_t m_lastSeq = 0; float m_lastPos[3] = {0, 0, 0}, m_lastQuat[4] = {0, 0, 0, 0};
  int m_stil = 0, m_var = 0; double m_varT = -1.0; bool m_inputAktiv = false, m_vorrang = false, m_verbunden = false; double m_neuBis = -1.0; double m_inputT = -1.0;
  uint32_t m_otherId = k_unTrackedDeviceIndexInvalid, m_klasseIdx = k_unTrackedDeviceIndexInvalid; bool m_klasseOk = false;
  uint32_t m_ctrlIdx = k_unTrackedDeviceIndexInvalid; double m_ctrlT = -1.0, m_gemeldetT = -1.0; Vec3 m_offP{0, 0, 0}; Quat m_offQ{0, 0, 0, 1};
};

class Provider : public IServerTrackedDeviceProvider {
 public:
  EVRInitError Init(IVRDriverContext *ctx) override {
    VR_INIT_SERVER_DRIVER_CONTEXT(ctx);
    if (!openFeed()) logf_("psvr2hands: Shared Memory konnte nicht angelegt werden");
    else if (g_feed) { std::memset(g_feed, 0, sizeof(HandFeed)); }
    logf_("psvr2hands: Treiber bereit, wartet auf Handtracking");   // test_start.ps1 wartet auf diese Zeile
    for (int s = 0; s < 2; ++s) m_hands[s] = new HandDevice(s);   // angemeldet wird erst, wenn Handtracking laeuft (RunFrame)
    return VRInitError_None;
  }
  void Cleanup() override {
    // Die Geraete gehoeren nach TrackedDeviceAdded SteamVR; hier nur Mapping freigeben.
    if (g_feed) { UnmapViewOfFile(g_feed); g_feed = nullptr; }
    if (g_map) { CloseHandle(g_map); g_map = nullptr; }
    for (int s = 0; s < 2; ++s) { delete m_hands[s]; m_hands[s] = nullptr; }   // Treiber besitzt die Geraeteobjekte; SteamVR ruft Cleanup nach Deactivate
    VR_CLEANUP_SERVER_DRIVER_CONTEXT();
  }
  const char *const *GetInterfaceVersions() override { return k_InterfaceVersions; }
  void RunFrame() override {
    HandFeed feed; bool ok = readFeed(feed);
    const double now = nowSeconds();
    if (ok && feed.seq != m_seq) { m_seq = feed.seq; m_feedT = now; }
    augeSymbol(now);
    if (m_feedT < 0) return;                                        // Handtracking lief noch nie: keine Geraete in SteamVR
    if (now - m_feedT > ANGEMELDET_S) { for (auto *h : m_hands) if (h) h->Abmelden(); return; }
    if (!m_hinzu) {
      m_hinzu = true;
      for (auto *h : m_hands) if (h) VRServerDriverHost()->TrackedDeviceAdded(h->Serial(), TrackedDeviceClass_Controller, h);
    }
    TrackedDevicePose_t poses[k_unMaxTrackedDeviceCount];
    VRServerDriverHost()->GetRawTrackedDevicePoses(0.f, poses, k_unMaxTrackedDeviceCount);
    pushHist(poses[k_unTrackedDeviceIndex_Hmd]);
    if (m_hands[0] && m_hands[1]) { m_hands[0]->SetOther(m_hands[1]->Id()); m_hands[1]->SetOther(m_hands[0]->Id()); }
    for (int s = 0; s < 2; ++s) if (m_hands[s]) { m_hands[s]->Update(&feed, ok, poses); m_hands[s]->Skelett(); }
  }
  bool ShouldBlockStandbyMode() override { return false; }
  void EnterStandby() override { for (auto *h : m_hands) if (h) h->Ruhe(true); }
  void LeaveStandby() override { for (auto *h : m_hands) if (h) h->Ruhe(false); }
 private:
  // Nutzertest 2026-12-24: das Blickgeraet des Toolkits (PSVR2TK-BLICK) setzt kein Statussymbol -> SteamVR zeigt ein graues Sechseck.
  // Nur Symbolpfade auf unser Auge (icons_zeichnen.py) setzen, sonst nichts an dem Geraet; alle 2 s suchen, bis gefunden.
  void augeSymbol(double now) {
    if (m_augeOk || now - m_augeT < 2.0) return;
    m_augeT = now;
    for (TrackedDeviceIndex_t i = 1; i < k_unMaxTrackedDeviceCount; ++i) {
      PropertyContainerHandle_t c = VRProperties()->TrackedDeviceToPropertyContainer(i);
      char sn[64] = {0}; ETrackedPropertyError err = TrackedProp_Success;
      VRProperties()->GetStringProperty(c, Prop_SerialNumber_String, sn, sizeof sn, &err);
      if (err != TrackedProp_Success || std::strcmp(sn, "PSVR2TK-BLICK") != 0) continue;
      const std::pair<ETrackedDeviceProperty, const char *> icons[] = {
          {Prop_NamedIconPathDeviceOff_String, "off@2x.png"}, {Prop_NamedIconPathDeviceSearching_String, "searching@2x.png"},
          {Prop_NamedIconPathDeviceSearchingAlert_String, "searching_alert@2x.png"}, {Prop_NamedIconPathDeviceReady_String, "ready@2x.png"},
          {Prop_NamedIconPathDeviceReadyAlert_String, "ready_alert@2x.png"}, {Prop_NamedIconPathDeviceNotReady_String, "notready@2x.png"},
          {Prop_NamedIconPathDeviceStandby_String, "standby@2x.png"}, {Prop_NamedIconPathDeviceStandbyAlert_String, "standby_alert@2x.png"},
          {Prop_NamedIconPathDeviceAlertLow_String, "alert_low@2x.png"}};
      int fehler = 0;
      for (const auto &k : icons)
        if (VRProperties()->SetStringProperty(c, k.first, (std::string("{psvr2hands}/icons/auge_") + k.second).c_str()) != TrackedProp_Success) ++fehler;
      logf_("psvr2hands: Augensymbol fuer PSVR2TK-BLICK gesetzt (id %u, Fehler %d)", i, fehler);
      m_augeOk = true; return;
    }
  }
  HandDevice *m_hands[2] = {nullptr, nullptr};
  uint32_t m_seq = 0; double m_feedT = -1.0, m_augeT = -10.0; bool m_hinzu = false, m_augeOk = false;
};

Provider g_provider;
}  // namespace

extern "C" __declspec(dllexport) void *HmdDriverFactory(const char *name, int *ret) {
  if (name && std::strcmp(name, IServerTrackedDeviceProvider_Version) == 0) return &g_provider;
  if (ret) *ret = VRInitError_Init_InterfaceNotFound;
  return nullptr;
}
