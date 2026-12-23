#include "controller_tuning.h"

#include "driver_host_proxy.h"
#include "hmd_math.h"
#include "jump_guard.h"
#include "stick_math.h"
#include "utils/driver_settings.h"

#include <windows.h>

#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <map>
#include <mutex>
#include <set>
#include <string>
#include <unordered_map>
#include <vector>

namespace psvr2_toolkit {

namespace {

using Clock = std::chrono::steady_clock;
constexpr double kPi = 3.14159265358979323846;

// ------------------------------------------------------------------ Einstellungen (zwischengespeichert)
std::mutex g_settingsMutex;
TuningSettings g_settings;
Clock::time_point g_settingsRead{};

int Clamp(int v, int lo, int hi) { return std::max(lo, std::min(hi, v)); }

// ------------------------------------------------------------------ Zitterfilter (One-Euro-Filter)
// Langsame, kleine Bewegungen (Handzittern) werden stark geglaettet, schnelle Bewegungen bleiben direkt.
struct PoseFilterState {
  bool init = false;
  Clock::time_point t{};
  double pos[3]{}, vel[3]{}, angVel[3]{};
  vr::HmdQuaternion_t rot{1, 0, 0, 0};
  double raw[3]{};                 // letzte echte Position
  JumpGuard guard;
  Clock::time_point guardT{};
  double dv[3]{}, dw[3]{};         // richtungstreu geglaettete Geschwindigkeiten (Zittern hebt sich auf, echte Bewegung nicht)
};
std::mutex g_poseMutex[2];
std::mutex g_hapticMutex;

// Ausschlag des Beschleunigungssensors (in g ohne Erdbeschleunigung), nach ~0,1 s abklingend: Massstab fuer den Sprungwaechter.
struct ImuPeak {
  std::mutex mutex;
  double peak = 0;
  Clock::time_point t{};
} g_imuPeak[2];
constexpr double kAccelPerG = 5461.0; // Rohwerte je g (Messbereich +-6 g)

void NoteImu(int side, const int16_t (&a)[3]) {
  const double g = std::sqrt(double(a[0]) * a[0] + double(a[1]) * a[1] + double(a[2]) * a[2]) / kAccelPerG;
  const auto now = Clock::now();
  std::lock_guard<std::mutex> lock(g_imuPeak[side].mutex);
  ImuPeak &p = g_imuPeak[side];
  p.peak = std::max(std::fabs(g - 1.0), p.peak * std::exp(-std::chrono::duration<double>(now - p.t).count() / 0.1));
  p.t = now;
}

double RecentImuPeakG(int side) {
  std::lock_guard<std::mutex> lock(g_imuPeak[side].mutex);
  ImuPeak &p = g_imuPeak[side];
  return p.peak * std::exp(-std::chrono::duration<double>(Clock::now() - p.t).count() / 0.1);
}

// Legt die Datei in %LOCALAPPDATA%\\PSVR2-Master-Toolkit neu an (die App liest sie nach dem Test).
bool OpenLog(const char *name, const char *header, FILE **file) {
  char base[MAX_PATH];
  size_t n = 0;
  if (getenv_s(&n, base, sizeof(base), "LOCALAPPDATA") != 0 || n == 0) return false;
  std::string dir = std::string(base) + "\\PSVR2-Master-Toolkit";
  CreateDirectoryA(dir.c_str(), nullptr);
  if (fopen_s(file, (dir + "\\" + name).c_str(), "w") != 0 || !*file) { *file = nullptr; return false; }
  fputs(header, *file);
  return true;
}

// Aufzeichnung der rohen Posen (vor dem Zitterfilter) fuer den Controller-Test der App: nur solange toolsPoseLog an ist.
// Datei je Controller in %LOCALAPPDATA%\\PSVR2-Master-Toolkit, bei jedem Einschalten neu, begrenzt auf 200000 Zeilen.
void LogPose(int side, bool on, const vr::DriverPose_t &p) { // unter g_poseMutex[side]
  static FILE *files[2] = {};
  static int rows[2] = {};
  if (!on) {
    if (files[side]) { fclose(files[side]); files[side] = nullptr; }
    rows[side] = 0;
    return;
  }
  if (rows[side] >= 200000) return;
  if (!files[side]) {
    if (!OpenLog(side ? "psvr2_pose_R.csv" : "psvr2_pose_L.csv", "ms;timeOffset;result;valid;px;py;pz;vx;vy;vz\n", &files[side])) { rows[side] = 200000; return; }
  }
  const double ms = std::chrono::duration_cast<std::chrono::microseconds>(std::chrono::system_clock::now().time_since_epoch()).count() / 1000.0;
  fprintf(files[side], "%.3f;%.6f;%d;%d;%.5f;%.5f;%.5f;%.4f;%.4f;%.4f\n", ms, p.poseTimeOffset, static_cast<int>(p.result), p.poseIsValid ? 1 : 0, p.vecPosition[0],
          p.vecPosition[1], p.vecPosition[2], p.vecVelocity[0], p.vecVelocity[1], p.vecVelocity[2]);
  fflush(files[side]); // die App liest die Datei gleich nach dem Test
  rows[side]++;
}

std::map<vr::PropertyContainerHandle_t, vr::VRInputComponentHandle_t> g_haptics;
PoseFilterState g_pose[2];

double Alpha(double cutoffHz, double dt) {
  double tau = 1.0 / (2.0 * kPi * cutoffHz);
  return 1.0 / (1.0 + tau / dt);
}

vr::HmdQuaternion_t Nlerp(vr::HmdQuaternion_t a, vr::HmdQuaternion_t b, double t) {
  double dot = a.w * b.w + a.x * b.x + a.y * b.y + a.z * b.z;
  if (dot < 0) { b = {-b.w, -b.x, -b.y, -b.z}; }
  vr::HmdQuaternion_t r{a.w + (b.w - a.w) * t, a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t};
  double n = std::sqrt(r.w * r.w + r.x * r.x + r.y * r.y + r.z * r.z);
  if (n < 1e-9) return b;
  return {r.w / n, r.x / n, r.y / n, r.z / n};
}

double AngleBetween(const vr::HmdQuaternion_t &a, const vr::HmdQuaternion_t &b) {
  double dot = std::fabs(a.w * b.w + a.x * b.x + a.y * b.y + a.z * b.z);
  return 2.0 * std::acos(std::min(1.0, dot));
}

} // namespace

TuningSettings ControllerTuning::Settings() {
  std::lock_guard<std::mutex> lock(g_settingsMutex);
  auto now = Clock::now();
  if (g_settingsRead == Clock::time_point{} || now - g_settingsRead > std::chrono::milliseconds(500)) {
    g_settingsRead = now;
    TuningSettings s;
    s.poseSmoothing = Clamp(DriverSettings::GetInt32("toolsPoseSmoothing", 0), 0, 100);
    s.posePitchDeg = Clamp(DriverSettings::GetInt32("toolsPosePitchDeg", 0), -45, 45);
    s.stickDeadzone = Clamp(DriverSettings::GetInt32("toolsStickDeadzone", 0), 0, 50);
    s.stickCurve = Clamp(DriverSettings::GetInt32("toolsStickCurve", 100), 50, 300);
    s.stickMax = Clamp(DriverSettings::GetInt32("toolsStickMax", 100), 20, 100);
    s.triggerStart = Clamp(DriverSettings::GetInt32("toolsTriggerStart", 0), 0, 60);
    s.triggerEnd = Clamp(DriverSettings::GetInt32("toolsTriggerEnd", 100), 40, 100);
    if (s.triggerEnd <= s.triggerStart + 10) s.triggerEnd = std::min(100, s.triggerStart + 10);
    s.fingerGain = Clamp(DriverSettings::GetInt32("toolsFingerGain", 100), 25, 400);
    s.fingerTracking = DriverSettings::GetBool("toolsFingerTracking", true);
    s.hapticPitch = Clamp(DriverSettings::GetInt32("toolsHapticPitch", 100), 25, 150);
    s.hapticStrength = Clamp(DriverSettings::GetInt32("toolsHapticStrength", 100), 0, 200);
    s.enhancedHaptics = DriverSettings::GetBool("useEnhancedHaptics", true);
    s.hapticTest = DriverSettings::GetInt32("toolsHapticTest", 0);
    s.ledExtra = Clamp(DriverSettings::GetInt32("toolsLedExtra", 1), -3, 10); // unter -3 nie: Kameras sehen sonst zu wenig
    s.poseLog = DriverSettings::GetBool("toolsPoseLog", false);
    s.jumpGuard = DriverSettings::GetBool("toolsJumpGuard", false);
    s.dwellClick = DriverSettings::GetBool("toolsDwellClick", false);
    s.dwellSeconds = Clamp(DriverSettings::GetInt32("toolsDwellSeconds", 5), 2, 10);
    s.blinkOn = DriverSettings::GetBool("toolsBlinkOn", false);
    s.blink[0] = DriverSettings::GetInt32("toolsBlink2", 1);
    s.blink[1] = DriverSettings::GetInt32("toolsBlink3", 4);
    s.blink[2] = DriverSettings::GetInt32("toolsBlink4", 2);
    s.blinkGapMs = Clamp(DriverSettings::GetInt32("toolsBlinkGapMs", 300), 250, 800);
    g_settings = s;
  }
  return g_settings;
}

void ControllerTuning::LogImu(bool isLeft, const int16_t (&accel)[3], const int16_t (&gyro)[3]) {
  static std::mutex mutex[2];
  static FILE *files[2] = {};
  static int rows[2] = {};
  const int side = isLeft ? 0 : 1;
  NoteImu(side, accel);
  const bool on = Settings().poseLog;
  std::lock_guard<std::mutex> lock(mutex[side]);
  if (!on) {
    if (files[side]) { fclose(files[side]); files[side] = nullptr; }
    rows[side] = 0;
    return;
  }
  if (rows[side] >= 400000) return;
  if (!files[side]) {
    if (!OpenLog(side ? "psvr2_imu_R.csv" : "psvr2_imu_L.csv", "ms;ax;ay;az;gx;gy;gz\n", &files[side])) { rows[side] = 400000; return; }
  }
  const double ms = std::chrono::duration_cast<std::chrono::microseconds>(std::chrono::system_clock::now().time_since_epoch()).count() / 1000.0;
  fprintf(files[side], "%.3f;%d;%d;%d;%d;%d;%d\n", ms, accel[0], accel[1], accel[2], gyro[0], gyro[1], gyro[2]);
  if (++rows[side] % 100 == 0) fflush(files[side]); // Rest wird beim Ausschalten geschrieben
}

vr::VRInputComponentHandle_t ControllerTuning::HapticComponent(vr::PropertyContainerHandle_t container) {
  std::lock_guard<std::mutex> lock(g_hapticMutex);
  auto it = g_haptics.find(container);
  return it == g_haptics.end() ? vr::k_ulInvalidInputComponentHandle : it->second;
}

vr::DriverPose_t ControllerTuning::FilterPose(int side, const vr::DriverPose_t &pose) {
  TuningSettings s = Settings();
  vr::DriverPose_t p = pose;
  side = side ? 1 : 0;

  // Neigung: lokale Drehung um die Querachse des Controllers (wirkt auf Hand, Zeiger und Laser gleichermassen)
  if (s.posePitchDeg != 0) {
    double a = s.posePitchDeg * kPi / 180.0;
    vr::HmdQuaternion_t off{std::cos(a / 2), std::sin(a / 2), 0, 0};
    p.qDriverFromHeadRotation = HmdMath::QuaternionMultiply(p.qDriverFromHeadRotation, off);
  }

  std::lock_guard<std::mutex> lock(g_poseMutex[side]);
  PoseFilterState &st = g_pose[side];

  LogPose(side, s.poseLog, p);

  // Sprungwaechter: wirkt auf die Position (die Aufzeichnung oben bleibt roh)
  if (s.jumpGuard && p.poseIsValid && p.result == vr::TrackingResult_Running_OK) {
    const auto gNow = Clock::now();
    const double gdt = std::chrono::duration<double>(gNow - st.guardT).count();
    st.guardT = gNow;
    st.guard.Apply(p.vecPosition, p.vecVelocity, gdt, RecentImuPeakG(side));
  } else {
    st.guard.Reset();
  }

  if (s.poseSmoothing <= 0 || !p.poseIsValid || p.result != vr::TrackingResult_Running_OK) {
    st.init = false;
    return p;
  }

  auto now = Clock::now();
  if (!st.init) {
    st.init = true; st.t = now;
    for (int i = 0; i < 3; i++) { st.pos[i] = p.vecPosition[i]; st.vel[i] = p.vecVelocity[i]; st.angVel[i] = p.vecAngularVelocity[i]; }
    st.rot = p.qRotation;
    for (int i = 0; i < 3; i++) { st.raw[i] = p.vecPosition[i]; st.dv[i] = 0; st.dw[i] = 0; }
    return p;
  }
  double dt = std::chrono::duration<double>(now - st.t).count();
  st.t = now;
  dt = std::max(0.0005, std::min(0.1, dt));

  // Sprung (Neuerfassung, Neuausrichtung): sofort uebernehmen statt hinterherzuziehen
  double dx = p.vecPosition[0] - st.pos[0], dy = p.vecPosition[1] - st.pos[1], dz = p.vecPosition[2] - st.pos[2];
  double dist = std::sqrt(dx * dx + dy * dy + dz * dz);
  double ang = AngleBetween(st.rot, p.qRotation);
  if (dist > 0.15 || ang > 0.6) {
    for (int i = 0; i < 3; i++) { st.pos[i] = p.vecPosition[i]; st.vel[i] = p.vecVelocity[i]; st.angVel[i] = p.vecAngularVelocity[i]; }
    st.rot = p.qRotation;
    for (int i = 0; i < 3; i++) { st.raw[i] = p.vecPosition[i]; st.dv[i] = 0; st.dw[i] = 0; }
    return p;
  }

  // Begrenzter Zitterfilter – verfaelscht keine Eingaben:
  //  * Die Ausgabe darf hoechstens posTh / angTh vom echten Wert abweichen (harte Grenze, wird nie ueberschritten).
  //  * Innerhalb dieser Grenze wird geglaettet (das ist das Handzittern), danach laeuft sie zuegig auf den echten Wert zurueck.
  //  * Bei schneller Bewegung steigt die Grenzfrequenz stark an -> praktisch ungefiltert, keine Verzoegerung.
  double k = s.poseSmoothing / 100.0;
  double posTh = 0.0006 + 0.0024 * k;                       // 0,6 .. 3,0 mm
  double angTh = (0.15 + 0.65 * k) * kPi / 180.0;           // 0,15 .. 0,8 Grad
  double minCut = 8.0 * std::pow(0.25, k);                  // 8 .. 2 Hz Rueckkehr zum echten Wert
  double aD = Alpha(1.0, dt);
  for (int i = 0; i < 3; i++) {
    st.dv[i] += aD * ((p.vecPosition[i] - st.raw[i]) / dt - st.dv[i]);
    st.dw[i] += aD * (p.vecAngularVelocity[i] - st.dw[i]);
    st.raw[i] = p.vecPosition[i];
  }
  double speed = std::sqrt(st.dv[0] * st.dv[0] + st.dv[1] * st.dv[1] + st.dv[2] * st.dv[2]);
  double angSpeed = std::sqrt(st.dw[0] * st.dw[0] + st.dw[1] * st.dw[1] + st.dw[2] * st.dw[2]);
  double aPos = Alpha(minCut + 60.0 * speed, dt);   // 0,2 m/s -> +12 Hz
  double aRot = Alpha(minCut + 6.0 * angSpeed, dt); // 2 rad/s -> +12 Hz

  // Position: erst glaetten, dann harte Grenze erzwingen
  double e[3];
  for (int i = 0; i < 3; i++) st.pos[i] += aPos * (p.vecPosition[i] - st.pos[i]);
  for (int i = 0; i < 3; i++) e[i] = p.vecPosition[i] - st.pos[i];
  double eLen = std::sqrt(e[0] * e[0] + e[1] * e[1] + e[2] * e[2]);
  if (eLen > posTh) for (int i = 0; i < 3; i++) st.pos[i] += e[i] * (1.0 - posTh / eLen);

  // Drehung: ebenso
  st.rot = Nlerp(st.rot, p.qRotation, aRot);
  double eAng = AngleBetween(st.rot, p.qRotation);
  if (eAng > angTh) st.rot = Nlerp(st.rot, p.qRotation, 1.0 - angTh / eAng);

  for (int i = 0; i < 3; i++) {
    st.vel[i] += aPos * (p.vecVelocity[i] - st.vel[i]);
    st.angVel[i] += aRot * (p.vecAngularVelocity[i] - st.angVel[i]);
    p.vecPosition[i] = st.pos[i];
    p.vecVelocity[i] = st.vel[i];
    p.vecAngularVelocity[i] = st.angVel[i];
  }
  p.qRotation = st.rot;
  return p;
}

// ==================================================================== Eingaben (Sticks, Trigger, Finger, Skelett)
namespace {

enum class Kind { Other, StickX, StickY, Trigger, FingerSensor, Touch, Skeleton };

struct Component {
  vr::PropertyContainerHandle_t container = vr::k_ulInvalidPropertyContainer;
  Kind kind = Kind::Other;
};

struct ContainerState {
  float stickX = 0, stickY = 0;
  vr::VRInputComponentHandle_t xHandle = vr::k_ulInvalidInputComponentHandle, yHandle = vr::k_ulInvalidInputComponentHandle;
  std::set<vr::VRInputComponentHandle_t> touching;
  std::map<std::pair<vr::VRInputComponentHandle_t, int>, std::vector<vr::VRBoneTransform_t>> relaxed; // offene Hand je Skelett/Bewegungsbereich
};

std::mutex g_inputMutex;
std::unordered_map<vr::VRInputComponentHandle_t, Component> g_components;
std::map<vr::PropertyContainerHandle_t, ContainerState> g_containers;

bool EndsWith(const std::string &s, const char *suffix) {
  size_t n = std::strlen(suffix);
  return s.size() >= n && s.compare(s.size() - n, n, suffix) == 0;
}

Kind Classify(const char *pchName) {
  std::string n = pchName ? pchName : "";
  if (n.find("_stick/") != std::string::npos && EndsWith(n, "/x")) return Kind::StickX;
  if (n.find("_stick/") != std::string::npos && EndsWith(n, "/y")) return Kind::StickY;
  if (n == "/input/l2/value" || n == "/input/r2/value") return Kind::Trigger;
  if (n.find("_sensor/value") != std::string::npos) return Kind::FingerSensor;
  if (EndsWith(n, "/touch")) return Kind::Touch;
  return Kind::Other;
}

void Remember(vr::PropertyContainerHandle_t c, const char *name, vr::VRInputComponentHandle_t *pHandle, Kind kind) {
  if (!pHandle || *pHandle == vr::k_ulInvalidInputComponentHandle) return;
  std::lock_guard<std::mutex> lock(g_inputMutex);
  g_components[*pHandle] = {c, kind};
  auto &cs = g_containers[c];
  if (kind == Kind::StickX) cs.xHandle = *pHandle;
  if (kind == Kind::StickY) cs.yHandle = *pHandle;
}

bool IsController(vr::PropertyContainerHandle_t c) {
  auto t = DriverHostProxy::Instance()->GetDeviceType(c);
  return t == DeviceType::SenseControllerLeft || t == DeviceType::SenseControllerRight;
}

} // namespace

DriverInputProxy *DriverInputProxy::Instance() {
  static DriverInputProxy instance;
  return &instance;
}

vr::EVRInputError DriverInputProxy::CreateBooleanComponent(vr::PropertyContainerHandle_t ulContainer, const char *pchName, vr::VRInputComponentHandle_t *pHandle) {
  auto r = m_pReal->CreateBooleanComponent(ulContainer, pchName, pHandle);
  if (r == vr::VRInputError_None) Remember(ulContainer, pchName, pHandle, Classify(pchName));
  return r;
}

vr::EVRInputError DriverInputProxy::UpdateBooleanComponent(vr::VRInputComponentHandle_t ulComponent, bool bNewValue, double fTimeOffset) {
  {
    std::lock_guard<std::mutex> lock(g_inputMutex);
    auto it = g_components.find(ulComponent);
    if (it != g_components.end() && it->second.kind == Kind::Touch) {
      auto &cs = g_containers[it->second.container];
      if (bNewValue) cs.touching.insert(ulComponent); else cs.touching.erase(ulComponent);
    }
  }
  return m_pReal->UpdateBooleanComponent(ulComponent, bNewValue, fTimeOffset);
}

vr::EVRInputError DriverInputProxy::CreateScalarComponent(vr::PropertyContainerHandle_t ulContainer, const char *pchName, vr::VRInputComponentHandle_t *pHandle,
                                                          vr::EVRScalarType eType, vr::EVRScalarUnits eUnits) {
  auto r = m_pReal->CreateScalarComponent(ulContainer, pchName, pHandle, eType, eUnits);
  if (r == vr::VRInputError_None) Remember(ulContainer, pchName, pHandle, Classify(pchName));
  return r;
}

vr::EVRInputError DriverInputProxy::UpdateScalarComponent(vr::VRInputComponentHandle_t ulComponent, float fNewValue, double fTimeOffset) {
  float v = fNewValue;
  Kind kind = Kind::Other;
  vr::PropertyContainerHandle_t c = vr::k_ulInvalidPropertyContainer;
  {
    std::lock_guard<std::mutex> lock(g_inputMutex);
    auto it = g_components.find(ulComponent);
    if (it != g_components.end()) { kind = it->second.kind; c = it->second.container; }
    if (kind == Kind::StickX || kind == Kind::StickY) {
      auto &cs = g_containers[c];
      if (kind == Kind::StickX) cs.stickX = fNewValue; else cs.stickY = fNewValue;
    }
  }
  if (kind == Kind::Other || !IsController(c)) return m_pReal->UpdateScalarComponent(ulComponent, v, fTimeOffset);

  TuningSettings s = ControllerTuning::Settings();
  switch (kind) {
  case Kind::StickX:
  case Kind::StickY:
    if (s.stickDeadzone > 0 || s.stickCurve != 100 || s.stickMax != 100) {
      float x, y;
      { std::lock_guard<std::mutex> lock(g_inputMutex); auto &cs = g_containers[c]; x = cs.stickX; y = cs.stickY; }
      v = StickAxisValue(s.stickDeadzone, s.stickCurve, s.stickMax, x, y, kind == Kind::StickX);
    }
    break;
  case Kind::Trigger:
    if (s.triggerStart > 0 || s.triggerEnd < 100) {
      double a = s.triggerStart / 100.0, b = s.triggerEnd / 100.0;
      v = float(std::max(0.0, std::min(1.0, (fNewValue - a) / (b - a))));
    }
    break;
  case Kind::FingerSensor:
    if (s.fingerGain != 100) v = std::max(0.0f, std::min(1.0f, fNewValue * s.fingerGain / 100.0f));
    break;
  default:
    break;
  }
  return m_pReal->UpdateScalarComponent(ulComponent, v, fTimeOffset);
}

vr::EVRInputError DriverInputProxy::CreateHapticComponent(vr::PropertyContainerHandle_t ulContainer, const char *pchName, vr::VRInputComponentHandle_t *pHandle) {
  auto r = m_pReal->CreateHapticComponent(ulContainer, pchName, pHandle);
  if (r == vr::VRInputError_None && pHandle) {
    std::lock_guard<std::mutex> lock(g_hapticMutex);
    g_haptics[ulContainer] = *pHandle;
  }
  return r;
}

vr::EVRInputError DriverInputProxy::CreateSkeletonComponent(vr::PropertyContainerHandle_t ulContainer, const char *pchName, const char *pchSkeletonPath,
                                                            const char *pchBasePosePath, vr::EVRSkeletalTrackingLevel eSkeletalTrackingLevel,
                                                            const vr::VRBoneTransform_t *pGripLimitTransforms, uint32_t unGripLimitTransformCount,
                                                            vr::VRInputComponentHandle_t *pHandle) {
  auto r = m_pReal->CreateSkeletonComponent(ulContainer, pchName, pchSkeletonPath, pchBasePosePath, eSkeletalTrackingLevel, pGripLimitTransforms,
                                            unGripLimitTransformCount, pHandle);
  if (r == vr::VRInputError_None) Remember(ulContainer, pchName, pHandle, Kind::Skeleton);
  return r;
}

vr::EVRInputError DriverInputProxy::UpdateSkeletonComponent(vr::VRInputComponentHandle_t ulComponent, vr::EVRSkeletalMotionRange eMotionRange,
                                                            const vr::VRBoneTransform_t *pTransforms, uint32_t unTransformCount) {
  TuningSettings s = ControllerTuning::Settings();
  std::vector<vr::VRBoneTransform_t> frozen;
  {
    std::lock_guard<std::mutex> lock(g_inputMutex);
    auto it = g_components.find(ulComponent);
    if (it != g_components.end() && pTransforms && unTransformCount > 0) {
      auto &cs = g_containers[it->second.container];
      auto key = std::make_pair(ulComponent, int(eMotionRange));
      // Offene Hand merken: kein Finger liegt auf einer Taste/einem Sensor
      if (cs.touching.empty()) cs.relaxed[key].assign(pTransforms, pTransforms + unTransformCount);
      // Fingerbewegung aus: immer die gemerkte offene Hand senden
      if (!s.fingerTracking) {
        auto f = cs.relaxed.find(key);
        if (f != cs.relaxed.end() && f->second.size() == unTransformCount) frozen = f->second;
      }
    }
  }
  if (!frozen.empty()) return m_pReal->UpdateSkeletonComponent(ulComponent, eMotionRange, frozen.data(), unTransformCount);
  return m_pReal->UpdateSkeletonComponent(ulComponent, eMotionRange, pTransforms, unTransformCount);
}

} // namespace psvr2_toolkit
