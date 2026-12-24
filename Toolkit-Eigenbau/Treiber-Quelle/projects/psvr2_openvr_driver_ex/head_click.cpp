#include "head_click.h"

#include "controller_tuning.h"
#include "gaze_controller.h"
#include "head_click_logic.h"
#include "util.h"

#include <windows.h>

#include <atomic>
#include <chrono>
#include <filesystem>
#include <fstream>
#include <iterator>
#include <string>

namespace psvr2_toolkit {

namespace {

vr::VRInputComponentHandle_t g_click = vr::k_ulInvalidInputComponentHandle;
vr::VRInputComponentHandle_t g_menu = vr::k_ulInvalidInputComponentHandle;
vr::VRInputComponentHandle_t g_context = vr::k_ulInvalidInputComponentHandle;
std::atomic<bool> g_clickRequest{false}, g_menuRequest{false}, g_contextRequest{false};

std::atomic<bool> g_realControllers{true};

// Gemeinsamer Speicher mit der Master-Tools-App: [0] App -> Treiber: GetTickCount64()*4 + Menue offen*2 + Freigabe (kein Spiel aktiv,
// SteamVR-Menue offen oder Spiel freigegeben), [1] Treiber -> App: GetTickCount64()*1024 + Ladekreis in Promille.
volatile long long *Shared() {
  static volatile long long *view = [] {
    const HANDLE map = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, 2 * sizeof(long long), L"Local\\PSVR2ToolkitBlick");
    return map ? static_cast<volatile long long *>(MapViewOfFile(map, FILE_MAP_ALL_ACCESS, 0, 0, 2 * sizeof(long long))) : nullptr;
  }();
  return view;
}

// Bleibt die Meldung der App aus, gilt "gesperrt" (nie versehentlich im Spiel klicken).
bool Released() {
  const volatile long long *view = Shared();
  if (!view) return false;
  const long long v = view[0];
  return (v & 1) != 0 && static_cast<long long>(GetTickCount64()) - (v >> 2) < 1000;
}

// Im Menue zeigt die App ihren eigenen Punkt; der Blick-Controller (mit Laserstrahl) meldet sich nur zum Klicken an
bool DashboardOpen() {
  const volatile long long *view = Shared();
  return view && (view[0] & 2) != 0;
}

// „Blinzeln einmessen“ in der App: solange ihr Ereignis existiert, nichts ausloesen (mit dem Ende der App verschwindet es)
bool Measuring() {
  const HANDLE event = OpenEventW(SYNCHRONIZE, FALSE, L"Local\\PSVR2ToolkitEinmessen");
  if (event) CloseHandle(event);
  return event != nullptr;
}

long long NowMs() { return std::chrono::duration_cast<std::chrono::milliseconds>(std::chrono::steady_clock::now().time_since_epoch()).count(); }

// Eigenes Eingabeprofil der Brille neben Sonys Dateien: Sonys Profil plus zwei Tasten, die nur SteamVR (Laserpointer, Menue) nutzt.
const char *kProfile = R"({
  "jsonid": "input_profile",
  "controller_type": "playstation_vr2_hmd",
  "legacy_binding": "{playstation_vr2}/input/legacy_binding_playstation_vr2.json",
  "input_bindingui_mode": "hmd",
  "input_bindingui_right": { "image": "{playstation_vr2}/icons/playstation_vr2_headset.svg" },
  "input_source": {
    "/proximity": { "type": "button", "binding_image_point": [106, 67] },
    "/input/system": { "type": "button", "binding_image_point": [106, 120] },
    "/input/menu": { "type": "button", "binding_image_point": [106, 150] },
    "/input/context": { "type": "button", "binding_image_point": [106, 180] },
    "/pose/raw": { "type": "pose", "binding_image_point": [105, 200] }
  },
  "default_bindings": [ { "app_key": "openvr.component.vrcompositor", "binding_url": "psvr2_toolkit_hmd_vrcompositor.json" } ]
}
)";

const char *kBinding = R"({
  "app_key": "openvr.component.vrcompositor",
  "controller_type": "playstation_vr2_hmd",
  "category": "steamvr_input",
  "name": "PSVR2 Toolkit: Klick am Kopf-Zeiger",
  "bindings": {
    "/actions/lasermouse": {
      "poses": [ { "output": "/actions/lasermouse/in/pointer", "path": "/user/head/pose/raw" } ],
      "sources": [ { "path": "/user/head/input/system", "mode": "button", "inputs": { "click": { "output": "/actions/lasermouse/in/leftclick" } } },
                   { "path": "/user/head/input/context", "mode": "button", "inputs": { "click": { "output": "/actions/lasermouse/in/rightclick" } } } ]
    },
    "/actions/system": {
      "sources": [ { "path": "/user/head/input/menu", "mode": "button", "inputs": { "click": { "output": "/actions/system/in/opendashboard" } } } ]
    }
  }
}
)";

bool WriteIfChanged(const std::filesystem::path &file, const std::string &text) {
  {
    std::ifstream in(file, std::ios::binary);
    if (in && std::string(std::istreambuf_iterator<char>(in), {}) == text) return true;
  }
  std::ofstream out(file, std::ios::binary | std::ios::trunc);
  out << text;
  out.close();
  return !out.fail();
}

// Leeres Modell fuer den Blick-Controller: ohne eigenes zeichnet SteamVR einen weissen Controller vors Gesicht
void WriteEmptyModel(const std::filesystem::path &resources) {
  static const unsigned char png[] = {137,80,78,71,13,10,26,10,0,0,0,13,73,72,68,82,0,0,0,1,0,0,0,1,8,6,0,0,0,31,21,196,137,0,0,0,11,73,68,65,84,120,156,99,96,0,2,0,0,5,0,1,122,94,171,63,0,0,0,0,73,69,78,68,174,66,96,130}; // 1x1, durchsichtig
  const auto dir = resources / "rendermodels" / "psvr2_toolkit_leer";
  std::error_code ec;
  std::filesystem::create_directories(dir, ec);
  if (!WriteIfChanged(dir / "psvr2_toolkit_leer.obj", "mtllib psvr2_toolkit_leer.mtl\nv 0 0 0\nv 0 0 0\nv 0 0 0\nvt 0 0\nvn 0 0 1\nf 1/1/1 2/1/1 3/1/1\n") ||
      !WriteIfChanged(dir / "psvr2_toolkit_leer.mtl", "newmtl leer\nd 0\nmap_Kd psvr2_toolkit_leer.png\n") ||
      !WriteIfChanged(dir / "psvr2_toolkit_leer.png", std::string(reinterpret_cast<const char *>(png), sizeof(png)))) {
    Util::DriverLog("Blick-Controller: leeres Modell nicht schreibbar.");
  }
}

bool WriteProfile() {
  HMODULE module = nullptr;
  wchar_t dll[MAX_PATH];
  if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, reinterpret_cast<LPCWSTR>(&WriteProfile), &module)) return false;
  const DWORD n = GetModuleFileNameW(module, dll, MAX_PATH);
  if (n == 0 || n >= MAX_PATH) return false;
  // <Plug-In>\bin\win64\driver_playstation_vr2.dll -> <Plug-In>\resources\input
  const auto resources = std::filesystem::path(dll).parent_path().parent_path().parent_path() / "resources";
  WriteEmptyModel(resources);
  const auto dir = resources / "input";
  std::error_code ec;
  return std::filesystem::is_directory(dir, ec) && WriteIfChanged(dir / "psvr2_toolkit_hmd_profile.json", kProfile) &&
         WriteIfChanged(dir / "psvr2_toolkit_hmd_vrcompositor.json", kBinding);
}

void SendKey(WORD vk, bool down) {
  INPUT in = {};
  in.type = INPUT_KEYBOARD;
  in.ki.wVk = vk;
  in.ki.wScan = static_cast<WORD>(MapVirtualKeyW(vk, MAPVK_VK_TO_VSC));
  in.ki.dwFlags = (down ? 0 : KEYEVENTF_KEYUP) | (vk >= VK_PRIOR && vk <= VK_DOWN ? KEYEVENTF_EXTENDEDKEY : 0);
  SendInput(1, &in, sizeof(in));
}

// Aktion: 0 = nichts, 1 = Bestaetigen (Trigger / linke Maustaste), 2 = SteamVR-Menue, 4 = Kontextmenue (Griff / rechte Maustaste), 3 = Zentrieren (Strg+Alt+Z der App), ab 8 = Windows-Tastencode
void Run(int action) {
  if (action == 1) g_clickRequest = true;
  else if (action == 2) g_menuRequest = true;
  else if (action == 4) g_contextRequest = true;
  else if (action == 3) {
    SendKey(VK_CONTROL, true); SendKey(VK_MENU, true); SendKey('Z', true);
    SendKey('Z', false); SendKey(VK_MENU, false); SendKey(VK_CONTROL, false);
  } else if (action >= 8 && action <= 254) {
    SendKey(static_cast<WORD>(action), true);
    SendKey(static_cast<WORD>(action), false);
  }
}

// Ein Tastendruck von 120 ms, von OnHmdPose getrieben
void Pulse(vr::VRInputComponentHandle_t handle, std::atomic<bool> &request, long long &until, long long now) {
  if (handle == vr::k_ulInvalidInputComponentHandle) return;
  if (until != 0) {
    if (now < until) return;
    vr::VRDriverInput()->UpdateBooleanComponent(handle, false, 0);
    until = 0;
  } else if (request.exchange(false)) {
    vr::VRDriverInput()->UpdateBooleanComponent(handle, true, 0);
    until = now + 120;
  }
}

} // namespace

void HeadClick::Activate(vr::PropertyContainerHandle_t hmd) {
  // Immer anlegen, auch wenn noch alles aus ist: so wirkt das Einschalten ohne SteamVR-Neustart (ohne Option wird nie geklickt)
  if (!WriteProfile()) {
    Util::DriverLog("Kopf-Klick: Eingabeprofil nicht schreibbar, Klick bleibt aus.");
    return;
  }
  vr::VRProperties()->SetStringProperty(hmd, vr::Prop_InputProfilePath_String, "{playstation_vr2}/input/psvr2_toolkit_hmd_profile.json");
  vr::VRDriverInput()->CreateBooleanComponent(hmd, "/input/system/click", &g_click);
  vr::VRDriverInput()->CreateBooleanComponent(hmd, "/input/menu/click", &g_menu);
  vr::VRDriverInput()->CreateBooleanComponent(hmd, "/input/context/click", &g_context);
  Util::DriverLog("Kopf-Klick bereit.");
}

void HeadClick::OnHmdPose(const vr::DriverPose_t &pose) {
  static Dwell dwell;
  static long long clickUntil = 0, menuUntil = 0;
  const long long now = NowMs();
  const TuningSettings s = ControllerTuning::Settings();

  GazeController *virt = GazeController::Instance();
  // Geraeteabfrage nur, wenn eine Blick-Option an ist
  const GazeController::Others others = s.dwellClick || s.blinkOn ? virt->OthersConnected(now) : GazeController::Others{};
  g_realControllers = others.real;
  const bool released = Released();
  const bool tracking = pose.poseIsValid && pose.result == vr::TrackingResult_Running_OK;
  // Der Blick-Controller ist zustaendig, im Menue aber nur fuer die Dauer eines Klicks angemeldet:
  // anmelden, 300 ms bis SteamVR den Zeiger gesetzt hat, druecken, nach 700 ms wieder abmelden
  const bool gaze = (s.dwellClick || s.blinkOn) && released && !others.any;
  const bool dashboard = DashboardOpen();
  static long long pressAt = 0, offAt = 0;
  if (gaze && dashboard && now >= offAt && (g_clickRequest || g_contextRequest)) {
    pressAt = now + 300;
    offAt = now + 700;
  }
  virt->Update(gaze && (!dashboard || now < offAt), pose, now); // kurze Ortungsluecken schalten ihn nicht ab

  if (s.dwellClick && released && !others.real && tracking && !Measuring()) {
    const vr::HmdQuaternion_t &q = pose.qRotation;
    const double f[3] = {-2 * (q.x * q.z + q.w * q.y), -2 * (q.y * q.z - q.w * q.x), 2 * (q.x * q.x + q.y * q.y) - 1};
    if (dwell.Update(now / 1000.0, f, s.dwellSeconds)) {
      Util::DriverLog("Verweil-Klick.");
      g_clickRequest = true;
    }
  } else {
    dwell.Reset();
  }
  if (volatile long long *view = Shared()) {
    view[1] = static_cast<long long>(GetTickCount64()) * 1024 + static_cast<long long>(dwell.Progress(now / 1000.0, s.dwellSeconds) * 1000);
  }

  // Ohne andere Controller gehen die Tasten an den Blick-Controller, sonst bleibt der Klick am Kopf-Zeiger (nur SteamVR-Menue)
  if (virt->Active() && (!dashboard || now >= pressAt)) {
    if (g_clickRequest.exchange(false)) virt->Confirm();
    if (g_contextRequest.exchange(false)) virt->Context();
  }
  static long long contextUntil = 0;
  static std::atomic<bool> none{false}; // ist der Blick-Controller zustaendig, bleibt der Wunsch fuer ihn liegen
  Pulse(g_context, gaze ? none : g_contextRequest, contextUntil, now);
  Pulse(g_click, gaze ? none : g_clickRequest, clickUntil, now);
  Pulse(g_menu, g_menuRequest, menuUntil, now);
}

void HeadClick::OnGaze(bool eyesClosed) {
  static BlinkCounter counter;
  const TuningSettings s = ControllerTuning::Settings();
  if (!s.blinkOn) {
    counter = {};
    return;
  }
  const int n = counter.Update(NowMs() / 1000.0, eyesClosed, s.blinkGapMs / 1000.0);
  if (n == 0 || Measuring()) return;
  const int action = s.blink[n - 2];
  // Mit echten Controllern ruht das Blinzeln; im nicht freigegebenen Spiel bleibt nur viermal = SteamVR-Menue
  if (g_realControllers || (!Released() && !(n == 4 && action == 2))) return;
  Util::DriverLog("Lidschlag {}x, Aktion {}", n, action);
  Run(action);
}

} // namespace psvr2_toolkit
