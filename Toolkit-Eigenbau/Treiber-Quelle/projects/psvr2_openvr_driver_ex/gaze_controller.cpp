#include "gaze_controller.h"

#include "hmd_math.h"
#include "util.h"

#include <atomic>
#include <mutex>
#include <string>
#include <utility>

namespace psvr2_toolkit {

namespace {

constexpr const char *kSerial = "PSVR2TK-BLICK";
constexpr const char *kModel = "PSVR2 Toolkit Blick-Controller"; // die App erkennt ihn an "Blick-Controller"
constexpr long long kPressMs = 120;
// Zeiger beginnt vor dem Gesicht: ab Augenmitte sieht jedes Auge den Laserstrahl als langen Strich von der Seite.
// Weiter vorn waere er kuerzer, darf aber nicht hinter dem Menue beginnen.
constexpr double kAheadM = 0.5;

std::atomic<uint32_t> g_id{vr::k_unTrackedDeviceIndexInvalid};
bool g_added = false, g_connected = false;
GazeController::Others g_others = {true, true};
long long g_checked = -100000, g_triggerUntil = 0, g_gripUntil = 0;

std::mutex g_poseMutex;
vr::DriverPose_t g_pose = {};

vr::VRInputComponentHandle_t g_r2, g_r2Value, g_r2Touch, g_r1, g_r1Value, g_r1Touch, g_cross, g_crossTouch;

} // namespace

GazeController *GazeController::Instance() {
  static GazeController instance;
  return &instance;
}

GazeController::Others GazeController::OthersConnected(long long nowMs) {
  if (nowMs - g_checked < 250) return g_others;
  g_checked = nowMs;
  static vr::TrackedDevicePose_t poses[vr::k_unMaxTrackedDeviceCount];
  vr::VRServerDriverHost()->GetRawTrackedDevicePoses(0, poses, vr::k_unMaxTrackedDeviceCount);
  g_others = {false, false};
  for (uint32_t i = 1; i < vr::k_unMaxTrackedDeviceCount; i++) {
    if (i == g_id.load() || !poses[i].bDeviceIsConnected) continue;
    const auto container = vr::VRProperties()->TrackedDeviceToPropertyContainer(i);
    if (vr::VRProperties()->GetInt32Property(container, vr::Prop_DeviceClass_Int32) != vr::TrackedDeviceClass_Controller) continue;
    g_others.any = true;
    if (vr::VRProperties()->GetStringProperty(container, vr::Prop_TrackingSystemName_String) != "psvr2hands") g_others.real = true;
  }
  return g_others;
}

vr::EVRInitError GazeController::Activate(uint32_t unObjectId) {
  const auto c = vr::VRProperties()->TrackedDeviceToPropertyContainer(unObjectId);
  auto *props = vr::VRProperties();
  // "psvr2hands": der Handtracking-Dienst zaehlt solche Geraete nicht als echten Controller und koppelt keine Hand daran
  props->SetStringProperty(c, vr::Prop_TrackingSystemName_String, "psvr2hands");
  props->SetStringProperty(c, vr::Prop_ManufacturerName_String, "PSVR2 Toolkit");
  props->SetStringProperty(c, vr::Prop_ModelNumber_String, kModel);
  props->SetStringProperty(c, vr::Prop_SerialNumber_String, kSerial);
  props->SetStringProperty(c, vr::Prop_RenderModelName_String, "{playstation_vr2}/rendermodels/psvr2_toolkit_leer"); // unsichtbar, siehe head_click.cpp
  // Augensymbol aus dem Handtracking-Treiber; fehlt er, bleibt es beim Standardsymbol von SteamVR
  const std::pair<vr::ETrackedDeviceProperty, const char *> icons[] = {
      {vr::Prop_NamedIconPathDeviceOff_String, "off"}, {vr::Prop_NamedIconPathDeviceSearching_String, "searching"},
      {vr::Prop_NamedIconPathDeviceSearchingAlert_String, "searching_alert"}, {vr::Prop_NamedIconPathDeviceReady_String, "ready"},
      {vr::Prop_NamedIconPathDeviceReadyAlert_String, "ready_alert"}, {vr::Prop_NamedIconPathDeviceNotReady_String, "notready"},
      {vr::Prop_NamedIconPathDeviceStandby_String, "standby"}, {vr::Prop_NamedIconPathDeviceStandbyAlert_String, "standby_alert"},
      {vr::Prop_NamedIconPathDeviceAlertLow_String, "alert_low"}};
  for (const auto &[prop, state] : icons) props->SetStringProperty(c, prop, (std::string("{psvr2hands}/icons/auge_") + state + "@2x.png").c_str());
  // Wie ein Sense-Controller, damit die vorhandenen Belegungen der Programme greifen
  props->SetStringProperty(c, vr::Prop_ControllerType_String, "playstation_vr2_sense");
  props->SetStringProperty(c, vr::Prop_InputProfilePath_String, "{playstation_vr2}/input/playstation_vr2_sense_controller_profile.json");
  props->SetInt32Property(c, vr::Prop_ControllerRoleHint_Int32, vr::TrackedControllerRole_RightHand);
  props->SetInt32Property(c, vr::Prop_ControllerHandSelectionPriority_Int32, -1000); // echte Controller haben immer Vorrang

  auto *in = vr::VRDriverInput();
  in->CreateBooleanComponent(c, "/input/r2/click", &g_r2);
  in->CreateBooleanComponent(c, "/input/r2/touch", &g_r2Touch);
  in->CreateScalarComponent(c, "/input/r2/value", &g_r2Value, vr::VRScalarType_Absolute, vr::VRScalarUnits_NormalizedOneSided);
  in->CreateBooleanComponent(c, "/input/r1/click", &g_r1);
  in->CreateBooleanComponent(c, "/input/r1/touch", &g_r1Touch);
  in->CreateScalarComponent(c, "/input/r1/value", &g_r1Value, vr::VRScalarType_Absolute, vr::VRScalarUnits_NormalizedOneSided);
  in->CreateBooleanComponent(c, "/input/cross/click", &g_cross);
  in->CreateBooleanComponent(c, "/input/cross/touch", &g_crossTouch);
  g_id = unObjectId;
  return vr::VRInitError_None;
}

void GazeController::Deactivate() { g_id = vr::k_unTrackedDeviceIndexInvalid; }

vr::DriverPose_t GazeController::GetPose() {
  std::lock_guard<std::mutex> lock(g_poseMutex);
  return g_pose;
}

bool GazeController::Active() const { return g_connected && g_id.load() != vr::k_unTrackedDeviceIndexInvalid; }

void GazeController::Press(bool trigger, bool down) {
  auto *in = vr::VRDriverInput();
  if (trigger) {
    in->UpdateBooleanComponent(g_r2Touch, down, 0);
    in->UpdateScalarComponent(g_r2Value, down ? 1.0f : 0.0f, 0);
    in->UpdateBooleanComponent(g_r2, down, 0);
  } else {
    in->UpdateBooleanComponent(g_crossTouch, down, 0);
    in->UpdateBooleanComponent(g_cross, down, 0);
    in->UpdateBooleanComponent(g_r1Touch, down, 0);
    in->UpdateScalarComponent(g_r1Value, down ? 1.0f : 0.0f, 0);
    in->UpdateBooleanComponent(g_r1, down, 0);
  }
}

void GazeController::Confirm() {
  if (!Active() || g_triggerUntil != 0) return;
  Press(true, true);
  g_triggerUntil = -1; // Endzeit setzt das naechste Update
}

void GazeController::Context() {
  if (!Active() || g_gripUntil != 0) return;
  Press(false, true);
  g_gripUntil = -1;
}

void GazeController::Update(bool wanted, const vr::DriverPose_t &hmd, long long nowMs) {
  if (wanted && !g_added) {
    g_added = true;
    if (!vr::VRServerDriverHost()->TrackedDeviceAdded(kSerial, vr::TrackedDeviceClass_Controller, this)) {
      Util::DriverLog("Blick-Controller: SteamVR hat ihn abgelehnt.");
    }
  }
  const uint32_t id = g_id.load();
  if (id == vr::k_unTrackedDeviceIndexInvalid || (!wanted && !g_connected)) return;

  // Tasten loslassen: nach 120 ms oder beim Abschalten
  for (const bool trigger : {true, false}) {
    long long &until = trigger ? g_triggerUntil : g_gripUntil;
    if (until == -1 && wanted) until = nowMs + kPressMs;
    else if (until != 0 && (!wanted || nowMs >= until)) {
      Press(trigger, false);
      until = 0;
    }
  }

  // Pose = Kopf-Pose (Versatz Treiber->Kopf eingerechnet), auf der Blickachse nach vorn, damit der Zeiger genau in der Blickmitte liegt
  vr::DriverPose_t p = hmd;
  const vr::HmdVector3d_t off = HmdMath::RotateVectorByQuaternion({hmd.vecDriverFromHeadTranslation[0], hmd.vecDriverFromHeadTranslation[1],
                                                                   hmd.vecDriverFromHeadTranslation[2]}, hmd.qRotation);
  for (int i = 0; i < 3; i++) {
    p.vecPosition[i] = hmd.vecPosition[i] + off.v[i];
    p.vecDriverFromHeadTranslation[i] = 0;
  }
  p.qRotation = HmdMath::QuaternionMultiply(hmd.qRotation, hmd.qDriverFromHeadRotation);
  p.qDriverFromHeadRotation = {1, 0, 0, 0};
  const vr::HmdVector3d_t ahead = HmdMath::RotateVectorByQuaternion({0, 0, -kAheadM}, p.qRotation);
  for (int i = 0; i < 3; i++) p.vecPosition[i] += ahead.v[i];
  p.deviceIsConnected = wanted;
  p.poseIsValid = wanted && hmd.poseIsValid;
  {
    std::lock_guard<std::mutex> lock(g_poseMutex);
    g_pose = p;
  }
  if (wanted != g_connected) Util::DriverLog("Blick-Controller {}.", wanted ? "an" : "aus");
  g_connected = wanted;
  vr::VRServerDriverHost()->TrackedDevicePoseUpdated(id, p, sizeof(p));
}

} // namespace psvr2_toolkit
