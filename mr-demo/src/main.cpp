// MR-Demo: minimale OpenXR-Anwendung (Direct3D 11) fuer Mixed Reality mit Passthrough.
//
// Die App ruft Passthrough nicht selbst auf, sondern verlangt vom OpenXR-Runtime/Layer
// den Blend-Modus ALPHA_BLEND (bzw. ADDITIVE). Wenn ein Passthrough-Layer (z. B.
// openxr-steamvr-passthrough) diesen Modus anbietet, scheint die echte Umgebung durch alle
// Pixel mit Alpha < 1. Gerendert wird hier: ein rotierender Wuerfel im Raum, je ein Wuerfel
// an jedem Controller und beliebig viele "Anker"-Wuerfel, die per rechtem Trigger (select/click)
// weltfest abgelegt werden. Rechte Menue-Taste loescht alle Anker. Linke Menue-Taste schaltet die
// Aussparungen an/aus, Dreieck oeffnet das Menue (Bildverbesserung, Aussparungen anlegen und
// verschieben; siehe README.md). Strg+C beendet die Sitzung sauber.

#include <windows.h>
#include <unknwn.h>
#include <d3d11_1.h>
#include <d3dcompiler.h>
#include <dxgi1_4.h>
#include <wrl/client.h>

#include "camera.h"
#include "compositor.h"
#include "menu.h"
#include "region_config.h"

#include <openxr/openxr.h>
#include <openxr/openxr_platform.h>

#include <algorithm>
#include <array>
#include <atomic>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <deque>
#include <fstream>
#include <memory>
#include <stdexcept>
#include <string>
#include <thread>
#include <vector>

using Microsoft::WRL::ComPtr;
using mr::AutoFloor;
using mr::BuildCube;
using mr::Mat4;
using mr::ModelMatrix;
using mr::Multiply;
using mr::ProjectionFov;
using mr::Vertex;
using mr::ViewMatrix;

namespace {

std::atomic<bool> g_quitRequested{false};
std::atomic<bool> g_done{false};

BOOL WINAPI ConsoleHandler(DWORD type) {
    if (type != CTRL_C_EVENT && type != CTRL_BREAK_EVENT && type != CTRL_CLOSE_EVENT) return FALSE;
    // Zweites Strg+C: Standardbehandlung beendet hart, falls die Runtime haengt.
    if (g_quitRequested.exchange(true) && type != CTRL_CLOSE_EVENT) return FALSE;
    // Beim Fenster-Schliessen endet der Prozess mit der Rueckkehr, daher erst das Aufraeumen abwarten.
    if (type == CTRL_CLOSE_EVENT) {
        while (!g_done) Sleep(50);
    }
    return TRUE;
}

[[noreturn]] void Fail(const std::string& msg) { throw std::runtime_error(msg); }

std::string XrResultName(XrInstance instance, XrResult r) {
    char buf[XR_MAX_RESULT_STRING_SIZE] = {};
    if (instance != XR_NULL_HANDLE && XR_SUCCEEDED(xrResultToString(instance, r, buf))) {
        return buf;
    }
    return "XrResult " + std::to_string(static_cast<int>(r));
}

XrInstance g_instanceForErrors = XR_NULL_HANDLE;

void CheckXr(XrResult r, const char* what) {
    if (XR_FAILED(r)) {
        Fail(std::string(what) + " fehlgeschlagen: " + XrResultName(g_instanceForErrors, r));
    }
}

void CheckHr(HRESULT hr, const char* what) {
    if (FAILED(hr)) {
        char buf[32];
        std::snprintf(buf, sizeof(buf), "0x%08lX", static_cast<unsigned long>(hr));
        Fail(std::string(what) + " fehlgeschlagen (HRESULT " + buf + ")");
    }
}

const char* kShaderSource = R"HLSL(
cbuffer PerObject : register(b0) {
    float4x4 model;
    float4x4 viewProj;
    float4 color;
};
struct VSIn  { float3 pos : POSITION; float3 nrm : NORMAL; };
struct VSOut { float4 pos : SV_POSITION; float3 nrm : TEXCOORD0; };

VSOut VSMain(VSIn i) {
    VSOut o;
    float4 world = mul(model, float4(i.pos, 1.0));
    o.pos = mul(viewProj, world);
    o.nrm = normalize(mul((float3x3)model, i.nrm));
    return o;
}

float4 PSMain(VSOut i) : SV_TARGET {
    float3 L = normalize(float3(0.4, 0.9, 0.3));
    float d = saturate(dot(normalize(i.nrm), L));
    float3 c = color.rgb * (0.35 + 0.65 * d);
    return float4(c, 1.0);
}
)HLSL";

struct PerObject {
    Mat4 model;
    Mat4 viewProj;
    float color[4];
};
static_assert(sizeof(PerObject) % 16 == 0, "Konstantenpuffer muss ein Vielfaches von 16 Byte sein");

struct SwapchainInfo {
    XrSwapchain handle = XR_NULL_HANDLE;
    int32_t width = 0;
    int32_t height = 0;
    std::vector<XrSwapchainImageD3D11KHR> images;
    std::vector<ComPtr<ID3D11RenderTargetView>> rtvs;
    ComPtr<ID3D11Texture2D> depth;
    ComPtr<ID3D11DepthStencilView> dsv;
};

struct Anchor {
    XrPosef pose;
};

// Drehung um die Hochachse in Grad.
float Yaw(const XrQuaternionf& q) {
    return std::atan2(2.0f * (q.x * q.z + q.w * q.y), 1.0f - 2.0f * (q.x * q.x + q.y * q.y)) * 57.29578f;
}

// Zielpunkt eines Controllers im gemeinsamen Blickfeld (0..1, y von oben); false, wenn er nach hinten zeigt.
bool AimOnScreen(const XrPosef& hand, const XrPosef& head, const XrFovf& fov, float& u, float& v) {
    const Mat4 h = ModelMatrix(hand, {1, 1, 1}), e = ModelMatrix(head, {1, 1, 1});
    const float forward[3] = {-h.m[8], -h.m[9], -h.m[10]};
    float local[3];
    for (int i = 0; i < 3; ++i) {
        local[i] = e.m[i * 4] * forward[0] + e.m[i * 4 + 1] * forward[1] + e.m[i * 4 + 2] * forward[2];
    }
    if (!(local[2] < -0.1f)) return false;
    const float l = std::tan(fov.angleLeft), r = std::tan(fov.angleRight);
    const float t = std::tan(fov.angleUp), b = std::tan(fov.angleDown);
    u = (local[0] / -local[2] - l) / (r - l);
    v = (t - local[1] / -local[2]) / (t - b);
    return std::isfinite(u) && std::isfinite(v);
}

class App {
public:
    ~App() { Shutdown(); }
    void Run();
    bool RenderSelfTest();
    bool DumpFrames(const std::filesystem::path& folder, const std::string& what);

private:
    void CreateInstance();
    void CreateDevice();
    void CreateSession();
    void CreateSpaces();
    void CreateActions();
    void CreateSwapchains();
    void CreatePipeline();

    void PollEvents();
    void HandleSessionState(XrSessionState state);
    void PollInput(XrTime time);
    void RenderFrame();
    void RenderView(uint32_t viewIndex, const XrView& view, XrTime time);
    void DrawScene(ID3D11RenderTargetView* rtv, ID3D11DepthStencilView* dsv, int32_t width, int32_t height,
                   int eye, const XrView& view, XrTime time);
    void DrawCutouts(const mr::ViewInfo& info);
    void DrawMenu(const mr::ViewInfo& info);
    void LoadRegionConfig();
    bool ReadForUpdate(std::string& text, const char* what);
    void SaveChanges();
    void MarkChanged(int changed);
    void MenuInput(float dt);
    void DrawStroke(bool held, bool started);
    void Grab(bool held);
    region::Region Placement() const;
    std::vector<region::Region> Resolved(region::Mode mode);
    // Form, die fuer alte Dateien ohne Abschnitte gilt.
    region::Mode LegacyMode() const { return activeMode_ == region::Mode::Off ? lastMode_ : activeMode_; }
    void ToggleRegion();
    void EndBoxDrag();
    void MeasureHeadHeight();
    void ReportScene();
    void DrawCheckerboard(ID3D11RenderTargetView* rtv, int32_t width, int32_t height);
    float FloorY() const { return region_.floorAuto ? autoFloorY_ : region_.floorHeight; }
    void DrawCube(const XrPosef& pose, const XrVector3f& scale, const float color[4], const Mat4& viewProj);
    void Shutdown();

    XrInstance instance_ = XR_NULL_HANDLE;
    XrSystemId systemId_ = XR_NULL_SYSTEM_ID;
    XrSession session_ = XR_NULL_HANDLE;
    XrSpace appSpace_ = XR_NULL_HANDLE;
    bool stageSpace_ = false;
    XrSessionState sessionState_ = XR_SESSION_STATE_UNKNOWN;
    bool sessionRunning_ = false;
    bool exitRequested_ = false;
    bool exiting_ = false;
    XrEnvironmentBlendMode blendMode_ = XR_ENVIRONMENT_BLEND_MODE_OPAQUE;
    std::vector<XrViewConfigurationView> viewConfigs_;
    std::vector<SwapchainInfo> swapchains_;
    int64_t colorFormat_ = 0;

    XrActionSet actionSet_ = XR_NULL_HANDLE;
    XrAction poseAction_ = XR_NULL_HANDLE;
    XrAction selectAction_ = XR_NULL_HANDLE;
    XrAction menuAction_ = XR_NULL_HANDLE;
    XrAction editAction_ = XR_NULL_HANDLE;   // Dreieck: Menue auf/zu
    XrAction stickAction_ = XR_NULL_HANDLE;  // Sticks im Menue
    XrPath handPath_[2] = {XR_NULL_PATH, XR_NULL_PATH};
    XrSpace handSpace_[2] = {XR_NULL_HANDLE, XR_NULL_HANDLE};
    bool handActive_[2] = {false, false};
    XrPosef handPose_[2] = {};
    std::deque<Anchor> anchors_;

    ComPtr<ID3D11Device> device_;
    ComPtr<ID3D11DeviceContext> context_;
    ComPtr<ID3D11VertexShader> vs_;
    ComPtr<ID3D11PixelShader> ps_;
    ComPtr<ID3D11InputLayout> layout_;
    ComPtr<ID3D11Buffer> vertexBuffer_;
    ComPtr<ID3D11Buffer> constantBuffer_;
    ComPtr<ID3D11RasterizerState> raster_;
    ComPtr<ID3D11DepthStencilState> depthState_;
    UINT vertexCount_ = 0;
    LUID adapterLuid_{};
    mr::RegionMask mask_;
    menu::Panel panel_;
    menu::State menu_;
    bool menuOpen_ = false;
    bool imageDirty_ = false, regionsDirty_ = false, saveFailed_ = false;
    int saveFailures_ = 0;
    region::Config base_;  // zuletzt gelesener oder geschriebener Stand der Datei
    std::chrono::steady_clock::time_point changedAt_{};
    XrPosef headPose_{{0, 0, 0, 1}, {0, 0, 0}};
    bool grabbing_ = false;
    region::AnchorBook anchorBook_;                // Raumpunkte der im Raum fixierten Formen (nur im Speicher)
    bool drawing_ = false;                        // Freihand zeichnen: rechter Trigger gehalten
    std::vector<std::pair<float, float>> stroke_;  // bisherige Punkte des Umrisses (Blickfeldanteil)
    int grabPoint_ = -1;  // Eckpunkt, der gerade gezogen wird (-1 = ganze Aussparung)
    region::Region grabStart_;
    XrPosef grabHand_{{0, 0, 0, 1}, {0, 0, 0}};
    float grabAim_[2] = {0.5f, 0.5f};
    std::chrono::steady_clock::time_point lastInput_{}, nextStickStep_{};
    bool stickHeld_ = false;
    int frames_ = 0;
    double busyMs_ = 0.0, busyMaxMs_ = 0.0;
    std::chrono::steady_clock::time_point statsSince_{};

    region::Config region_;
    region::Mode activeMode_ = region::Mode::Window;
    region::Mode lastMode_ = region::Mode::Window;
    std::filesystem::path regionPath_;
    std::filesystem::file_time_type regionFileTime_{};
    std::chrono::steady_clock::time_point nextRegionCheck_{};
    XrFovf unionFov_{};  // umschliesst beide Augen, damit das Fenster nicht doppelt erscheint
    bool draggingBox_ = false;
    bool leftBound_ = false, leftDown_ = false;
    float autoFloorY_ = 0.0f;
    bool floorMeasured_ = false;
    std::string scene_;
    std::chrono::steady_clock::time_point trackedSince_{};
    bool regionReadFailed_ = false;
    bool opaqueHintShown_ = false;
    std::unique_ptr<camera::Passthrough> camera_;  // nur wenn die Runtime selbst kein Passthrough bietet

    // Nach einem Fehlstart behalten: VR_Shutdown darf erst nach dem OpenXR-Abbau laufen.
    std::unique_ptr<camera::Passthrough> failedCamera_;

    std::vector<XrView> views_;
    std::vector<XrCompositionLayerProjectionView> projViews_;
    static constexpr size_t kMaxAnchors = 64;
};

void App::CreateInstance() {
    uint32_t extCount = 0;
    CheckXr(xrEnumerateInstanceExtensionProperties(nullptr, 0, &extCount, nullptr),
            "xrEnumerateInstanceExtensionProperties");
    std::vector<XrExtensionProperties> exts(extCount, {XR_TYPE_EXTENSION_PROPERTIES});
    CheckXr(xrEnumerateInstanceExtensionProperties(nullptr, extCount, &extCount, exts.data()),
            "xrEnumerateInstanceExtensionProperties");
    bool hasD3D11 = false;
    for (const auto& e : exts) {
        if (std::strcmp(e.extensionName, XR_KHR_D3D11_ENABLE_EXTENSION_NAME) == 0) hasD3D11 = true;
    }
    if (!hasD3D11) Fail("Die OpenXR-Runtime unterstuetzt XR_KHR_D3D11_enable nicht. Ist SteamVR als OpenXR-Runtime aktiv?");

    const char* enabled[] = {XR_KHR_D3D11_ENABLE_EXTENSION_NAME};
    XrInstanceCreateInfo ci{XR_TYPE_INSTANCE_CREATE_INFO};
    std::strncpy(ci.applicationInfo.applicationName, "MR Demo", XR_MAX_APPLICATION_NAME_SIZE - 1);
    std::strncpy(ci.applicationInfo.engineName, "none", XR_MAX_ENGINE_NAME_SIZE - 1);
    ci.applicationInfo.applicationVersion = 1;
    ci.applicationInfo.apiVersion = XR_API_VERSION_1_0;
    ci.enabledExtensionCount = 1;
    ci.enabledExtensionNames = enabled;
    CheckXr(xrCreateInstance(&ci, &instance_), "xrCreateInstance");
    g_instanceForErrors = instance_;

    XrInstanceProperties props{XR_TYPE_INSTANCE_PROPERTIES};
    if (XR_SUCCEEDED(xrGetInstanceProperties(instance_, &props))) {
        std::printf("OpenXR-Runtime: %s (%u.%u.%u)\n", props.runtimeName,
                    XR_VERSION_MAJOR(props.runtimeVersion), XR_VERSION_MINOR(props.runtimeVersion),
                    XR_VERSION_PATCH(props.runtimeVersion));
    }

    XrSystemGetInfo si{XR_TYPE_SYSTEM_GET_INFO};
    si.formFactor = XR_FORM_FACTOR_HEAD_MOUNTED_DISPLAY;
    CheckXr(xrGetSystem(instance_, &si, &systemId_), "xrGetSystem (Headset nicht gefunden?)");

    uint32_t modeCount = 0;
    CheckXr(xrEnumerateEnvironmentBlendModes(instance_, systemId_, XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO, 0,
                                             &modeCount, nullptr),
            "xrEnumerateEnvironmentBlendModes");
    std::vector<XrEnvironmentBlendMode> modes(modeCount);
    CheckXr(xrEnumerateEnvironmentBlendModes(instance_, systemId_, XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO,
                                             modeCount, &modeCount, modes.data()),
            "xrEnumerateEnvironmentBlendModes");
    std::printf("Angebotene Blend-Modi:");
    for (auto m : modes) {
        std::printf(" %s", m == XR_ENVIRONMENT_BLEND_MODE_OPAQUE        ? "OPAQUE"
                          : m == XR_ENVIRONMENT_BLEND_MODE_ADDITIVE     ? "ADDITIVE"
                          : m == XR_ENVIRONMENT_BLEND_MODE_ALPHA_BLEND  ? "ALPHA_BLEND"
                                                                        : "unbekannt");
    }
    std::printf("\n");
    auto has = [&](XrEnvironmentBlendMode m) { return std::find(modes.begin(), modes.end(), m) != modes.end(); };
    if (has(XR_ENVIRONMENT_BLEND_MODE_ALPHA_BLEND)) {
        blendMode_ = XR_ENVIRONMENT_BLEND_MODE_ALPHA_BLEND;
    } else if (has(XR_ENVIRONMENT_BLEND_MODE_ADDITIVE)) {
        blendMode_ = XR_ENVIRONMENT_BLEND_MODE_ADDITIVE;
    } else if (!modes.empty()) {
        blendMode_ = modes[0];
    }
    if (blendMode_ == XR_ENVIRONMENT_BLEND_MODE_OPAQUE) {
        std::printf("Verwendeter Blend-Modus: OPAQUE (Kamerabild mischt die Demo selbst ein)\n");
    } else {
        std::printf("Verwendeter Blend-Modus: %s\n",
                    blendMode_ == XR_ENVIRONMENT_BLEND_MODE_ALPHA_BLEND ? "ALPHA_BLEND" : "ADDITIVE");
    }
}

void App::CreateDevice() {
    PFN_xrGetD3D11GraphicsRequirementsKHR getReq = nullptr;
    CheckXr(xrGetInstanceProcAddr(instance_, "xrGetD3D11GraphicsRequirementsKHR",
                                  reinterpret_cast<PFN_xrVoidFunction*>(&getReq)),
            "xrGetInstanceProcAddr(xrGetD3D11GraphicsRequirementsKHR)");
    XrGraphicsRequirementsD3D11KHR req{XR_TYPE_GRAPHICS_REQUIREMENTS_D3D11_KHR};
    CheckXr(getReq(instance_, systemId_, &req), "xrGetD3D11GraphicsRequirementsKHR");
    adapterLuid_ = req.adapterLuid;

    ComPtr<IDXGIFactory4> factory;
    CheckHr(CreateDXGIFactory1(IID_PPV_ARGS(&factory)), "CreateDXGIFactory1");
    ComPtr<IDXGIAdapter1> adapter;
    CheckHr(factory->EnumAdapterByLuid(adapterLuid_, IID_PPV_ARGS(&adapter)),
            "EnumAdapterByLuid (GPU des Headsets nicht gefunden)");

    const D3D_FEATURE_LEVEL wanted[] = {D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0};
    D3D_FEATURE_LEVEL minLevel = req.minFeatureLevel;
    std::vector<D3D_FEATURE_LEVEL> levels;
    for (auto l : wanted) {
        if (l >= minLevel) levels.push_back(l);
    }
    if (levels.empty()) Fail("Die Runtime verlangt ein hoeheres Direct3D-Feature-Level als verfuegbar.");

    UINT flags = 0;
#if !defined(NDEBUG) && defined(MR_DEMO_D3D_DEBUG)
    flags |= D3D11_CREATE_DEVICE_DEBUG;
#endif
    CheckHr(D3D11CreateDevice(adapter.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr, flags, levels.data(),
                              static_cast<UINT>(levels.size()), D3D11_SDK_VERSION, &device_, nullptr, &context_),
            "D3D11CreateDevice");
}

void App::CreateSession() {
    XrGraphicsBindingD3D11KHR binding{XR_TYPE_GRAPHICS_BINDING_D3D11_KHR};
    binding.device = device_.Get();
    XrSessionCreateInfo sci{XR_TYPE_SESSION_CREATE_INFO};
    sci.next = &binding;
    sci.systemId = systemId_;
    CheckXr(xrCreateSession(instance_, &sci, &session_), "xrCreateSession");
}

void App::CreateSpaces() {
    uint32_t count = 0;
    CheckXr(xrEnumerateReferenceSpaces(session_, 0, &count, nullptr), "xrEnumerateReferenceSpaces");
    std::vector<XrReferenceSpaceType> types(count);
    CheckXr(xrEnumerateReferenceSpaces(session_, count, &count, types.data()), "xrEnumerateReferenceSpaces");
    stageSpace_ = std::find(types.begin(), types.end(), XR_REFERENCE_SPACE_TYPE_STAGE) != types.end();

    XrReferenceSpaceCreateInfo rci{XR_TYPE_REFERENCE_SPACE_CREATE_INFO};
    rci.referenceSpaceType = stageSpace_ ? XR_REFERENCE_SPACE_TYPE_STAGE : XR_REFERENCE_SPACE_TYPE_LOCAL;
    rci.poseInReferenceSpace.orientation.w = 1.0f;
    CheckXr(xrCreateReferenceSpace(session_, &rci, &appSpace_), "xrCreateReferenceSpace");
    autoFloorY_ = stageSpace_ ? 0.0f : -1.6f;
    std::printf("Bezugsraum: %s\n", stageSpace_ ? "STAGE" : "LOCAL (Nullpunkt auf Kopfhoehe)");
}

void App::CreateActions() {
    XrActionSetCreateInfo asci{XR_TYPE_ACTION_SET_CREATE_INFO};
    std::strncpy(asci.actionSetName, "mr_demo", XR_MAX_ACTION_SET_NAME_SIZE - 1);
    std::strncpy(asci.localizedActionSetName, "MR Demo", XR_MAX_LOCALIZED_ACTION_SET_NAME_SIZE - 1);
    CheckXr(xrCreateActionSet(instance_, &asci, &actionSet_), "xrCreateActionSet");

    CheckXr(xrStringToPath(instance_, "/user/hand/left", &handPath_[0]), "xrStringToPath");
    CheckXr(xrStringToPath(instance_, "/user/hand/right", &handPath_[1]), "xrStringToPath");

    auto makeAction = [&](const char* name, const char* loc, XrActionType type, XrAction* out, bool bothHands) {
        XrActionCreateInfo aci{XR_TYPE_ACTION_CREATE_INFO};
        aci.actionType = type;
        std::strncpy(aci.actionName, name, XR_MAX_ACTION_NAME_SIZE - 1);
        std::strncpy(aci.localizedActionName, loc, XR_MAX_LOCALIZED_ACTION_NAME_SIZE - 1);
        aci.countSubactionPaths = bothHands ? 2 : 0;
        aci.subactionPaths = bothHands ? handPath_ : nullptr;
        CheckXr(xrCreateAction(actionSet_, &aci, out), "xrCreateAction");
    };
    makeAction("hand_pose", "Hand-Pose", XR_ACTION_TYPE_POSE_INPUT, &poseAction_, true);
    makeAction("select", "Anker setzen", XR_ACTION_TYPE_BOOLEAN_INPUT, &selectAction_, true);
    makeAction("menu", "Anker loeschen", XR_ACTION_TYPE_BOOLEAN_INPUT, &menuAction_, true);
    makeAction("edit", "Menue oeffnen", XR_ACTION_TYPE_BOOLEAN_INPUT, &editAction_, false);
    makeAction("stick", "Menue bedienen", XR_ACTION_TYPE_VECTOR2F_INPUT, &stickAction_, true);

    XrPath profile = XR_NULL_PATH;
    CheckXr(xrStringToPath(instance_, "/interaction_profiles/khr/simple_controller", &profile), "xrStringToPath");
    auto path = [&](const char* p) {
        XrPath x = XR_NULL_PATH;
        CheckXr(xrStringToPath(instance_, p, &x), "xrStringToPath");
        return x;
    };
    std::vector<XrActionSuggestedBinding> b = {
        {poseAction_, path("/user/hand/left/input/aim/pose")},
        {poseAction_, path("/user/hand/right/input/aim/pose")},
        {selectAction_, path("/user/hand/left/input/select/click")},
        {selectAction_, path("/user/hand/right/input/select/click")},
        {menuAction_, path("/user/hand/left/input/menu/click")},
        {menuAction_, path("/user/hand/right/input/menu/click")},
    };
    XrInteractionProfileSuggestedBinding sb{XR_TYPE_INTERACTION_PROFILE_SUGGESTED_BINDING};
    sb.interactionProfile = profile;
    sb.countSuggestedBindings = static_cast<uint32_t>(b.size());
    sb.suggestedBindings = b.data();
    CheckXr(xrSuggestInteractionProfileBindings(instance_, &sb), "xrSuggestInteractionProfileBindings");

    // PSVR2 unter SteamVR: das Remapping fuer simple_controller kennt keinen linken select. Ueber das
    // Touch-Profil liegt er auf L2; Menue bleibt wie bisher auf Quadrat (links) und Kreuz (rechts).
    CheckXr(xrStringToPath(instance_, "/interaction_profiles/oculus/touch_controller", &sb.interactionProfile),
            "xrStringToPath");
    b = {
        {poseAction_, path("/user/hand/left/input/aim/pose")},
        {poseAction_, path("/user/hand/right/input/aim/pose")},
        {selectAction_, path("/user/hand/left/input/trigger/value")},
        {selectAction_, path("/user/hand/right/input/trigger/value")},
        {menuAction_, path("/user/hand/left/input/x/click")},
        {menuAction_, path("/user/hand/right/input/a/click")},
        {editAction_, path("/user/hand/left/input/y/click")},
        {stickAction_, path("/user/hand/left/input/thumbstick")},
        {stickAction_, path("/user/hand/right/input/thumbstick")},
    };
    sb.countSuggestedBindings = static_cast<uint32_t>(b.size());
    sb.suggestedBindings = b.data();
    CheckXr(xrSuggestInteractionProfileBindings(instance_, &sb), "xrSuggestInteractionProfileBindings(Touch)");

    for (int h = 0; h < 2; ++h) {
        XrActionSpaceCreateInfo asi{XR_TYPE_ACTION_SPACE_CREATE_INFO};
        asi.action = poseAction_;
        asi.subactionPath = handPath_[h];
        asi.poseInActionSpace.orientation.w = 1.0f;
        CheckXr(xrCreateActionSpace(session_, &asi, &handSpace_[h]), "xrCreateActionSpace");
    }

    XrSessionActionSetsAttachInfo attach{XR_TYPE_SESSION_ACTION_SETS_ATTACH_INFO};
    attach.countActionSets = 1;
    attach.actionSets = &actionSet_;
    CheckXr(xrAttachSessionActionSets(session_, &attach), "xrAttachSessionActionSets");
}

void App::CreateSwapchains() {
    uint32_t viewCount = 0;
    CheckXr(xrEnumerateViewConfigurationViews(instance_, systemId_, XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO, 0,
                                              &viewCount, nullptr),
            "xrEnumerateViewConfigurationViews");
    if (viewCount != 2) Fail("Es werden genau zwei Ansichten (Stereo) erwartet.");
    viewConfigs_.assign(viewCount, {XR_TYPE_VIEW_CONFIGURATION_VIEW});
    CheckXr(xrEnumerateViewConfigurationViews(instance_, systemId_, XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO,
                                              viewCount, &viewCount, viewConfigs_.data()),
            "xrEnumerateViewConfigurationViews");

    uint32_t fmtCount = 0;
    CheckXr(xrEnumerateSwapchainFormats(session_, 0, &fmtCount, nullptr), "xrEnumerateSwapchainFormats");
    std::vector<int64_t> formats(fmtCount);
    CheckXr(xrEnumerateSwapchainFormats(session_, fmtCount, &fmtCount, formats.data()), "xrEnumerateSwapchainFormats");
    const int64_t preferred[] = {DXGI_FORMAT_R8G8B8A8_UNORM_SRGB, DXGI_FORMAT_B8G8R8A8_UNORM_SRGB,
                                 DXGI_FORMAT_R8G8B8A8_UNORM, DXGI_FORMAT_B8G8R8A8_UNORM};
    colorFormat_ = 0;
    for (int64_t p : preferred) {
        if (std::find(formats.begin(), formats.end(), p) != formats.end()) {
            colorFormat_ = p;
            break;
        }
    }
    if (colorFormat_ == 0) Fail("Kein unterstuetztes Swapchain-Farbformat gefunden.");

    swapchains_.resize(viewCount);
    for (uint32_t i = 0; i < viewCount; ++i) {
        SwapchainInfo& sc = swapchains_[i];
        sc.width = static_cast<int32_t>(viewConfigs_[i].recommendedImageRectWidth);
        sc.height = static_cast<int32_t>(viewConfigs_[i].recommendedImageRectHeight);

        XrSwapchainCreateInfo sci{XR_TYPE_SWAPCHAIN_CREATE_INFO};
        sci.usageFlags = XR_SWAPCHAIN_USAGE_SAMPLED_BIT | XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT;
        sci.format = colorFormat_;
        sci.sampleCount = 1;
        sci.width = static_cast<uint32_t>(sc.width);
        sci.height = static_cast<uint32_t>(sc.height);
        sci.faceCount = 1;
        sci.arraySize = 1;
        sci.mipCount = 1;
        CheckXr(xrCreateSwapchain(session_, &sci, &sc.handle), "xrCreateSwapchain");

        uint32_t imgCount = 0;
        CheckXr(xrEnumerateSwapchainImages(sc.handle, 0, &imgCount, nullptr), "xrEnumerateSwapchainImages");
        sc.images.assign(imgCount, {XR_TYPE_SWAPCHAIN_IMAGE_D3D11_KHR});
        CheckXr(xrEnumerateSwapchainImages(sc.handle, imgCount, &imgCount,
                                           reinterpret_cast<XrSwapchainImageBaseHeader*>(sc.images.data())),
                "xrEnumerateSwapchainImages");

        sc.rtvs.resize(imgCount);
        for (uint32_t k = 0; k < imgCount; ++k) {
            D3D11_RENDER_TARGET_VIEW_DESC rd{};
            rd.Format = static_cast<DXGI_FORMAT>(colorFormat_);
            rd.ViewDimension = D3D11_RTV_DIMENSION_TEXTURE2D;
            CheckHr(device_->CreateRenderTargetView(sc.images[k].texture, &rd, &sc.rtvs[k]),
                    "CreateRenderTargetView");
        }

        D3D11_TEXTURE2D_DESC dd{};
        dd.Width = static_cast<UINT>(sc.width);
        dd.Height = static_cast<UINT>(sc.height);
        dd.MipLevels = 1;
        dd.ArraySize = 1;
        dd.Format = DXGI_FORMAT_D32_FLOAT;
        dd.SampleDesc.Count = 1;
        dd.Usage = D3D11_USAGE_DEFAULT;
        dd.BindFlags = D3D11_BIND_DEPTH_STENCIL;
        CheckHr(device_->CreateTexture2D(&dd, nullptr, &sc.depth), "CreateTexture2D(Depth)");
        CheckHr(device_->CreateDepthStencilView(sc.depth.Get(), nullptr, &sc.dsv), "CreateDepthStencilView");
    }
    views_.assign(viewCount, {XR_TYPE_VIEW});
    projViews_.assign(viewCount, {XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW});
}

void App::CreatePipeline() {
    ComPtr<ID3DBlob> vsBlob, psBlob, errors;
    HRESULT hr = D3DCompile(kShaderSource, std::strlen(kShaderSource), "mr_demo.hlsl", nullptr, nullptr, "VSMain",
                            "vs_5_0", 0, 0, &vsBlob, &errors);
    if (FAILED(hr)) {
        Fail(std::string("Vertex-Shader: ") +
             (errors ? static_cast<const char*>(errors->GetBufferPointer()) : "unbekannter Fehler"));
    }
    errors.Reset();
    hr = D3DCompile(kShaderSource, std::strlen(kShaderSource), "mr_demo.hlsl", nullptr, nullptr, "PSMain", "ps_5_0",
                    0, 0, &psBlob, &errors);
    if (FAILED(hr)) {
        Fail(std::string("Pixel-Shader: ") +
             (errors ? static_cast<const char*>(errors->GetBufferPointer()) : "unbekannter Fehler"));
    }
    CheckHr(device_->CreateVertexShader(vsBlob->GetBufferPointer(), vsBlob->GetBufferSize(), nullptr, &vs_),
            "CreateVertexShader");
    CheckHr(device_->CreatePixelShader(psBlob->GetBufferPointer(), psBlob->GetBufferSize(), nullptr, &ps_),
            "CreatePixelShader");

    const D3D11_INPUT_ELEMENT_DESC il[] = {
        {"POSITION", 0, DXGI_FORMAT_R32G32B32_FLOAT, 0, 0, D3D11_INPUT_PER_VERTEX_DATA, 0},
        {"NORMAL", 0, DXGI_FORMAT_R32G32B32_FLOAT, 0, 12, D3D11_INPUT_PER_VERTEX_DATA, 0},
    };
    CheckHr(device_->CreateInputLayout(il, 2, vsBlob->GetBufferPointer(), vsBlob->GetBufferSize(), &layout_),
            "CreateInputLayout");

    const std::vector<Vertex> cube = BuildCube();
    vertexCount_ = static_cast<UINT>(cube.size());
    D3D11_BUFFER_DESC vbd{};
    vbd.ByteWidth = static_cast<UINT>(cube.size() * sizeof(Vertex));
    vbd.Usage = D3D11_USAGE_IMMUTABLE;
    vbd.BindFlags = D3D11_BIND_VERTEX_BUFFER;
    D3D11_SUBRESOURCE_DATA vsd{cube.data(), 0, 0};
    CheckHr(device_->CreateBuffer(&vbd, &vsd, &vertexBuffer_), "CreateBuffer(Vertex)");

    D3D11_BUFFER_DESC cbd{};
    cbd.ByteWidth = sizeof(PerObject);
    cbd.Usage = D3D11_USAGE_DEFAULT;
    cbd.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
    CheckHr(device_->CreateBuffer(&cbd, nullptr, &constantBuffer_), "CreateBuffer(Constant)");

    D3D11_RASTERIZER_DESC rd{};
    rd.FillMode = D3D11_FILL_SOLID;
    rd.CullMode = D3D11_CULL_NONE;
    rd.DepthClipEnable = TRUE;
    CheckHr(device_->CreateRasterizerState(&rd, &raster_), "CreateRasterizerState");

    D3D11_DEPTH_STENCIL_DESC dsd{};
    dsd.DepthEnable = TRUE;
    dsd.DepthWriteMask = D3D11_DEPTH_WRITE_MASK_ALL;
    dsd.DepthFunc = D3D11_COMPARISON_LESS;
    CheckHr(device_->CreateDepthStencilState(&dsd, &depthState_), "CreateDepthStencilState");

    if (!mask_.Create(device_.Get())) Fail("Masken-Shader konnten nicht angelegt werden");
    if (!panel_.Create(device_.Get())) Fail("Menueflaeche konnte nicht angelegt werden");
}

void App::LoadRegionConfig() {
    std::error_code ec;
    if (!std::filesystem::exists(regionPath_, ec) && !ec) {
        if (region::WriteText(regionPath_, region::kDefaultText, false)) {
            std::printf("mr_region.ini mit Standardwerten angelegt.\n");
        }
    }
    const auto stamp = std::filesystem::last_write_time(regionPath_, ec);
    if (!ec && stamp == regionFileTime_) return;
    std::string text;
    if (ec || !region::ReadText(regionPath_, text) || region::Blank(text)) {
        if (!regionReadFailed_) std::printf("mr_region.ini nicht lesbar, bisherige Werte bleiben aktiv.\n");
        regionReadFailed_ = true;
        return;
    }
    regionReadFailed_ = false;
    regionFileTime_ = stamp;
    const region::Mode previous = region_.mode;
    region_ = {};  // eine aus der Datei gestrichene Zeile gilt wieder als Standardwert
    for (const auto& e : region::Parse(text, region_)) std::printf("mr_region.ini: %s\n", e.c_str());
    base_ = region_;
    if (!region_.regions.empty() && !menu::Find(region_.regions, menu_.selected)) {
        menu_.selected = region_.regions.front().id;
    }
    // Nur eine geaenderte mode-Zeile hebt das Umschalten per Controller auf.
    if (region_.mode != previous) activeMode_ = region_.mode;
    if (region_.mode != region::Mode::Off) lastMode_ = region_.mode;
}

void App::ToggleRegion() {
    if (activeMode_ != region::Mode::Off) {
        lastMode_ = activeMode_;
        activeMode_ = region::Mode::Off;
    } else {
        activeMode_ = lastMode_;
    }
}

// Aktuellen Dateiinhalt zum Aendern lesen. Standardtext nur, wenn die Datei sicher fehlt: sonst gingen die
// Nutzerwerte verloren.
bool App::ReadForUpdate(std::string& text, const char* what) {
    if (regionPath_.empty()) return false;
    if (!region::ReadText(regionPath_, text)) {
        std::error_code ec;
        if (std::filesystem::exists(regionPath_, ec) || ec) {
            if (!saveFailed_) std::printf("mr_region.ini nicht lesbar, %s nicht gespeichert.\n", what);
            return false;
        }
        text = region::kDefaultText;
    } else if (region::Blank(text)) {
        if (!saveFailed_) std::printf("mr_region.ini ist leer (wird gerade gespeichert?), %s nicht gespeichert.\n", what);
        return false;
    }
    return true;
}

void App::EndBoxDrag() {
    if (!draggingBox_) return;
    draggingBox_ = false;
    MarkChanged(menu::kRegions);
}

void App::MarkChanged(int changed) {
    if (changed == menu::kNothing) return;
    if (changed & menu::kImage) imageDirty_ = true;
    if (changed & menu::kRegions) regionsDirty_ = true;
    changedAt_ = std::chrono::steady_clock::now();
}

// Schreibt nur, was in der Demo geaendert wurde; alles andere in der Datei bleibt (auch Aenderungen der App).
void App::SaveChanges() {
    if (!imageDirty_ && !regionsDirty_) return;
    changedAt_ = std::chrono::steady_clock::now();  // bei Fehlern spaeter erneut versuchen
    std::string text;
    bool ok = ReadForUpdate(text, "Aenderungen");
    if (ok) {
        // Hat die App die Datei seit dem Lesen geaendert, neu lesen und neu rechnen (bis 3 Versuche), damit nichts von ihr verloren geht.
        // shortcut: eine Luecke von wenigen Millisekunden bleibt (keine Dateisperre zwischen Demo und App).
        std::string next = region::UpdateChanges(text, base_, region_);
        for (int tries = 0; ok && tries < 2; ++tries) {
            std::string again;
            ok = ReadForUpdate(again, "Aenderungen");   // nicht lesbar: nichts schreiben, spaeter erneut
            if (!ok || again == text) break;
            text = std::move(again);
            next = region::UpdateChanges(text, base_, region_);
        }
        if (ok) ok = region::WriteText(regionPath_, next);
        if (!ok && !saveFailed_) std::printf("mr_region.ini konnte nicht gespeichert werden.\n");
    }
    saveFailed_ = !ok;
    if (!ok) {
        if (++saveFailures_ < 5) return;
        // Sonst wuerde eine schreibgeschuetzte Datei das Neuladen fuer immer sperren.
        std::printf("Speichern aufgegeben, Stand der Datei gilt wieder.\n");
        imageDirty_ = regionsDirty_ = saveFailed_ = false;
        saveFailures_ = 0;
        regionFileTime_ = {};
        return;
    }
    saveFailures_ = 0;
    base_ = region_;
    std::printf("Gespeichert (%zu Aussparungen)\n", region::Regions(region_, LegacyMode()).size());
    imageDirty_ = regionsDirty_ = false;
}

void App::HandleSessionState(XrSessionState state) {
    sessionState_ = state;
    switch (state) {
        case XR_SESSION_STATE_READY: {
            XrSessionBeginInfo bi{XR_TYPE_SESSION_BEGIN_INFO};
            bi.primaryViewConfigurationType = XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO;
            CheckXr(xrBeginSession(session_, &bi), "xrBeginSession");
            sessionRunning_ = true;
            std::printf("Sitzung gestartet.\n");
            break;
        }
        case XR_SESSION_STATE_STOPPING:
            EndBoxDrag();
            SaveChanges();
            CheckXr(xrEndSession(session_), "xrEndSession");
            sessionRunning_ = false;
            break;
        case XR_SESSION_STATE_EXITING:
        case XR_SESSION_STATE_LOSS_PENDING:
            exiting_ = true;
            break;
        default:
            break;
    }
}

void App::PollEvents() {
    for (;;) {
        XrEventDataBuffer ev{XR_TYPE_EVENT_DATA_BUFFER};
        XrResult r = xrPollEvent(instance_, &ev);
        if (r == XR_EVENT_UNAVAILABLE) return;
        CheckXr(r, "xrPollEvent");
        switch (ev.type) {
            case XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED:
                HandleSessionState(reinterpret_cast<XrEventDataSessionStateChanged*>(&ev)->state);
                break;
            case XR_TYPE_EVENT_DATA_INSTANCE_LOSS_PENDING:
                exiting_ = true;
                break;
            default:
                break;
        }
    }
}

region::Region App::Placement() const {
    region::Region r;
    if (handActive_[1]) {
        r.x = handPose_[1].position.x;
        r.y = handPose_[1].position.y - FloorY();
        r.z = handPose_[1].position.z;
        r.yawDeg = Yaw(handPose_[1].orientation);
    } else {  // ohne Controller: 1 m vor dem Kopf
        const float yaw = Yaw(headPose_.orientation) / 57.29578f;
        r.x = headPose_.position.x - std::sin(yaw);
        r.y = headPose_.position.y - FloorY() - 0.2f;
        r.z = headPose_.position.z - std::cos(yaw);
        r.yawDeg = yaw * 57.29578f;
    }
    return r;
}

// Aussparungen mit festgelegten Raumpunkten; die Demo legt sofort fest (der Layer wartet einige Sekunden).
std::vector<region::Region> App::Resolved(region::Mode mode) {
    std::vector<region::Region> list = region::Regions(region_, mode);
    const float pos[3] = {headPose_.position.x, headPose_.position.y, headPose_.position.z};
    const float quat[4] = {headPose_.orientation.x, headPose_.orientation.y, headPose_.orientation.z, headPose_.orientation.w};
    const float tans[4] = {std::tan(unionFov_.angleLeft), std::tan(unionFov_.angleRight), std::tan(unionFov_.angleUp),
                           std::tan(unionFov_.angleDown)};
    region::ResolveAnchors(list, anchorBook_, pos, quat, tans, FloorY(), 0.0, 0.0);
    return list;
}

// Linker Trigger im Menue: Quader/Kugel in Reichweite (sonst die gewaehlte Aussparung) mitnehmen.
void App::Grab(bool held) {
    if (!held || !handActive_[0]) {
        grabbing_ = false;
        return;
    }
    const XrPosef& hand = handPose_[0];
    if (!grabbing_) {
        float best = 1e9f;
        int id = menu_.selected;
        for (const region::Region& r : region::Regions(region_, LegacyMode())) {
            if (!region::Spatial(r.shape)) continue;
            const float dx = hand.position.x - r.x, dy = hand.position.y - FloorY() - r.y, dz = hand.position.z - r.z;
            const float d = std::sqrt(dx * dx + dy * dy + dz * dz);
            if (d < best && d <= std::max({r.width, r.height, r.depth}) * 0.75f) {
                best = d;
                id = r.id;
            }
        }
        std::vector<region::Region> list = region::Regions(region_, LegacyMode());
        const region::Region* r = menu::Find(list, id);
        if (!r) return;
        if (r->world && !region::Spatial(r->shape)) return;  // im Raum fixiert: neu platzieren mit "hier fixieren"
        if (!AimOnScreen(hand, headPose_, unionFov_, grabAim_[0], grabAim_[1])) {
            if (!region::Spatial(r->shape)) return;
        }
        menu_.selected = id;
        grabStart_ = *r;
        grabHand_ = hand;
        grabbing_ = true;
        grabPoint_ = -1;
        if (r->shape == region::Shape::Custom) {  // Eckpunkt in Reichweite des Strahls: nur ihn verschieben
            float nearest = 0.05f;
            for (int i = 0; i < r->pointCount; ++i) {
                const float d = std::hypot(r->x + r->px[i] * r->width - grabAim_[0], r->y + r->py[i] * r->height - grabAim_[1]);
                if (d < nearest) {
                    nearest = d;
                    grabPoint_ = i;
                    menu_.point = i;
                }
            }
        }
        return;
    }
    if (menu_.selected != grabStart_.id) {  // Auswahl gewechselt: grabStart_ gehoert zur alten Aussparung
        grabbing_ = false;
        return;
    }
    menu::Migrate(region_, LegacyMode());
    region::Region* r = menu::Find(region_.regions, menu_.selected);
    if (!r) {
        grabbing_ = false;
        return;
    }
    if (region::Spatial(r->shape)) {
        r->x = grabStart_.x + hand.position.x - grabHand_.position.x;
        r->y = grabStart_.y + hand.position.y - grabHand_.position.y;
        r->z = grabStart_.z + hand.position.z - grabHand_.position.z;
        r->yawDeg = std::remainder(grabStart_.yawDeg + Yaw(hand.orientation) - Yaw(grabHand_.orientation), 360.0f);
    } else {
        float u = 0, v = 0;
        if (!AimOnScreen(hand, headPose_, unionFov_, u, v)) return;
        if (grabPoint_ >= 0 && grabPoint_ < r->pointCount) {
            r->px[grabPoint_] = grabStart_.px[grabPoint_] + (u - grabAim_[0]) / r->width;
            r->py[grabPoint_] = grabStart_.py[grabPoint_] + (v - grabAim_[1]) / r->height;
        } else {
            r->x = grabStart_.x + u - grabAim_[0];
            r->y = grabStart_.y + v - grabAim_[1];
        }
    }
    region::Normalize(*r);
    MarkChanged(menu::kRegions);
}

// Zeile "Freihand zeichnen": rechten Trigger halten und den Umriss mit dem Controller nachfahren; beim Loslassen
// wird daraus eine eigene Form (vereinfacht auf hoechstens 16 Punkte).
void App::DrawStroke(bool held, bool started) {
    constexpr size_t kMaxStroke = 300;
    if (!held) {
        if (drawing_) {
            drawing_ = false;
            MarkChanged(menu::AddStroke(region_, menu_, stroke_, LegacyMode()));
            stroke_.clear();
        }
        return;
    }
    if (started && !drawing_ && handActive_[1]) {  // ein schon gehaltener Trigger zeichnet nicht
        drawing_ = true;
        stroke_.clear();
    }
    float u = 0, v = 0;
    if (!drawing_ || !handActive_[1] || !AimOnScreen(handPose_[1], headPose_, unionFov_, u, v)) return;
    if (stroke_.size() < kMaxStroke && (stroke_.empty() || std::hypot(u - stroke_.back().first, v - stroke_.back().second) > 0.015f)) {
        stroke_.emplace_back(u, v);
    }
}

// Sticks im Menue: links waehlen/aendern (mit Wiederholung), rechts Groesse und Drehung.
void App::MenuInput(float dt) {
    XrVector2f stick[2] = {};
    for (int h = 0; h < 2; ++h) {
        XrActionStateGetInfo gi{XR_TYPE_ACTION_STATE_GET_INFO};
        gi.action = stickAction_;
        gi.subactionPath = handPath_[h];
        XrActionStateVector2f state{XR_TYPE_ACTION_STATE_VECTOR2F};
        if (XR_SUCCEEDED(xrGetActionStateVector2f(session_, &gi, &state)) && state.isActive) stick[h] = state.currentState;
    }

    const float ax = std::fabs(stick[0].x), ay = std::fabs(stick[0].y);
    const auto now = std::chrono::steady_clock::now();
    if (std::max(ax, ay) < 0.4f) {
        stickHeld_ = false;
    } else if (std::max(ax, ay) > 0.6f && (!stickHeld_ || now >= nextStickStep_)) {
        nextStickStep_ = now + std::chrono::milliseconds(stickHeld_ ? 120 : 400);
        stickHeld_ = true;
        if (ay > ax) {
            menu_.row = (menu_.row + (stick[0].y > 0 ? -1 : 1) + menu::kItemCount) % menu::kItemCount;
        } else {
            MarkChanged(menu::Change(region_, menu_, menu_.row, stick[0].x > 0 ? 1 : -1, false, Placement(), LegacyMode()));
        }
    }

    const float x = std::fabs(stick[1].x) > 0.3f ? stick[1].x : 0.0f;
    const float y = std::fabs(stick[1].y) > 0.3f ? stick[1].y : 0.0f;
    if ((x == 0.0f && y == 0.0f) || grabbing_) return;
    std::vector<region::Region> list = region::Regions(region_, LegacyMode());
    if (!menu::Find(list, menu_.selected)) return;
    menu::Migrate(region_, LegacyMode());
    region::Region* r = menu::Find(region_.regions, menu_.selected);
    if (!r) return;
    const float grow = std::exp(y * dt * 0.8f);
    if (region::Spatial(r->shape)) {
        r->width *= grow;
        r->height *= grow;
        r->depth *= grow;
        r->yawDeg = std::remainder(r->yawDeg - x * dt * 60.0f, 360.0f);
    } else {
        r->width *= std::exp(x * dt * 0.8f);
        r->height *= grow;
    }
    region::Normalize(*r);
    MarkChanged(menu::kRegions);
}

void App::PollInput(XrTime time) {
    handActive_[0] = handActive_[1] = false;
    const auto now = std::chrono::steady_clock::now();
    const float dt = std::min(std::chrono::duration<float>(now - lastInput_).count(), 0.05f);
    lastInput_ = now;
    if (sessionState_ != XR_SESSION_STATE_FOCUSED) {
        EndBoxDrag();
        grabbing_ = false;
        return;
    }

    XrActiveActionSet active{actionSet_, XR_NULL_PATH};
    XrActionsSyncInfo sync{XR_TYPE_ACTIONS_SYNC_INFO};
    sync.countActiveActionSets = 1;
    sync.activeActionSets = &active;
    if (XR_FAILED(xrSyncActions(session_, &sync))) return;
    for (int h = 0; h < 2; ++h) {
        XrSpaceLocation loc{XR_TYPE_SPACE_LOCATION};
        if (XR_SUCCEEDED(xrLocateSpace(handSpace_[h], appSpace_, time, &loc))) {
            const XrSpaceLocationFlags need = XR_SPACE_LOCATION_POSITION_VALID_BIT | XR_SPACE_LOCATION_ORIENTATION_VALID_BIT;
            if ((loc.locationFlags & need) == need) {
                handActive_[h] = true;
                handPose_[h] = loc.pose;
            }
        }
    }

    auto button = [&](XrAction action, XrPath hand) {
        XrActionStateGetInfo gi{XR_TYPE_ACTION_STATE_GET_INFO};
        gi.action = action;
        gi.subactionPath = hand;
        XrActionStateBoolean state{XR_TYPE_ACTION_STATE_BOOLEAN};
        if (XR_FAILED(xrGetActionStateBoolean(session_, &gi, &state)) || !state.isActive) state.currentState = XR_FALSE;
        return state;
    };
    auto pressed = [](const XrActionStateBoolean& b) { return b.currentState && b.changedSinceLastSync; };

    if (pressed(button(editAction_, XR_NULL_PATH))) {
        menuOpen_ = !menuOpen_;
        std::printf("Menue %s\n", menuOpen_ ? "offen" : "zu");
        if (menuOpen_) {
            EndBoxDrag();
        } else {
            grabbing_ = false;
            SaveChanges();
        }
    }

    const XrActionStateBoolean left = button(selectAction_, handPath_[0]);
    const XrActionStateBoolean right = button(selectAction_, handPath_[1]);
    if (static_cast<bool>(left.isActive) != leftBound_) {
        leftBound_ = left.isActive;
        std::printf("Linker Trigger belegt: %s\n", leftBound_ ? "ja" : "nein");
    }
    const bool leftHeld = left.currentState;
    bool dragNow = false;
    if (menuOpen_) {
        Grab(leftHeld && (grabbing_ || pressed(left)));  // ein schon gehaltener Trigger greift nicht
        if (menu_.row == menu::Draw) {
            DrawStroke(right.currentState, pressed(right));
        } else {
            drawing_ = false;
            if (pressed(right)) {
                MarkChanged(menu::Change(region_, menu_, menu_.row, 0, true, Placement(), LegacyMode()));
            }
        }
        MenuInput(dt);
    } else {
        drawing_ = false;
        if (leftHeld != leftDown_) {
            std::printf("Linker Trigger %s%s\n", leftHeld ? "gedrueckt" : "losgelassen",
                        region_.regionList            ? " (Verschieben im Menue: Dreieck)"
                        : activeMode_ != region::Mode::Box ? " (Verschieben: mode = box oder Menue mit Dreieck)"
                                                      : "");
        }
        // Alte Einzelschluessel: gehaltener linker Trigger zieht den Quader (Position und Yaw).
        if (leftHeld && handActive_[0] && activeMode_ == region::Mode::Box && !region_.regionList) {
            const XrVector3f& at = handPose_[0].position;
            if (region::SetBoxPose(region_, at.x, at.y - FloorY(), at.z, Yaw(handPose_[0].orientation))) {
                draggingBox_ = true;
            }
            dragNow = draggingBox_;
        }
        if (pressed(right) && handActive_[1]) {
            anchors_.push_back({handPose_[1]});
            if (anchors_.size() > kMaxAnchors) anchors_.pop_front();
        }
    }
    leftDown_ = leftHeld;
    if (pressed(button(menuAction_, handPath_[0]))) ToggleRegion();
    if (pressed(button(menuAction_, handPath_[1]))) anchors_.clear();
    if (!dragNow) EndBoxDrag();
}

void App::DrawCube(const XrPosef& pose, const XrVector3f& scale, const float color[4], const Mat4& viewProj) {
    PerObject po{};
    po.model = ModelMatrix(pose, scale);
    po.viewProj = viewProj;
    std::memcpy(po.color, color, sizeof(po.color));
    context_->UpdateSubresource(constantBuffer_.Get(), 0, nullptr, &po, 0, 0);
    context_->Draw(vertexCount_, 0);
}

void App::RenderView(uint32_t viewIndex, const XrView& view, XrTime time) {
    SwapchainInfo& sc = swapchains_[viewIndex];

    uint32_t imageIndex = 0;
    XrSwapchainImageAcquireInfo ai{XR_TYPE_SWAPCHAIN_IMAGE_ACQUIRE_INFO};
    CheckXr(xrAcquireSwapchainImage(sc.handle, &ai, &imageIndex), "xrAcquireSwapchainImage");
    XrSwapchainImageWaitInfo wi{XR_TYPE_SWAPCHAIN_IMAGE_WAIT_INFO};
    wi.timeout = XR_INFINITE_DURATION;
    CheckXr(xrWaitSwapchainImage(sc.handle, &wi), "xrWaitSwapchainImage");
    if (imageIndex >= sc.rtvs.size()) Fail("Ungueltiger Swapchain-Bildindex.");

    DrawScene(sc.rtvs[imageIndex].Get(), sc.dsv.Get(), sc.width, sc.height, static_cast<int>(viewIndex), view, time);

    XrSwapchainImageReleaseInfo ri{XR_TYPE_SWAPCHAIN_IMAGE_RELEASE_INFO};
    CheckXr(xrReleaseSwapchainImage(sc.handle, &ri), "xrReleaseSwapchainImage");

    XrCompositionLayerProjectionView& pv = projViews_[viewIndex];
    pv = {XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW};
    pv.pose = view.pose;
    pv.fov = view.fov;
    pv.subImage.swapchain = sc.handle;
    pv.subImage.imageRect.offset = {0, 0};
    pv.subImage.imageRect.extent = {sc.width, sc.height};
    pv.subImage.imageArrayIndex = 0;
}

void App::DrawScene(ID3D11RenderTargetView* rtv, ID3D11DepthStencilView* dsv, int32_t width, int32_t height,
                    int eye, const XrView& view, XrTime time) {
    context_->OMSetRenderTargets(1, &rtv, dsv);
    context_->OMSetBlendState(nullptr, nullptr, 0xFFFFFFFF);

    // Mit Bereich ist der Hintergrund eine deckende virtuelle Welt, in die das echte Bild
    // ausgestanzt wird. Ohne Bereich bleibt der Hintergrund durchsichtig.
    const bool useCamera = camera_ && region_.ownCamera;
    const bool passthrough = blendMode_ != XR_ENVIRONMENT_BLEND_MODE_OPAQUE || useCamera;
    const bool regionOn = activeMode_ != region::Mode::Off;
    const float clearOff[4] = {passthrough ? 0.0f : 0.02f, passthrough ? 0.0f : 0.02f, passthrough ? 0.0f : 0.03f, 0.0f};
    // Linearwerte! Auf der sRGB-Swapchain erscheint das etwa als (5, 7, 14).
    const float clearOn[4] = {0.0015f, 0.0021f, 0.0044f, 1.0f};
    context_->ClearRenderTargetView(rtv, regionOn ? clearOn : clearOff);
    context_->ClearDepthStencilView(dsv, D3D11_CLEAR_DEPTH, 1.0f, 0);
    const bool debug = regionOn && region_.debugBackground;
    if (debug) DrawCheckerboard(rtv, width, height);

    D3D11_VIEWPORT vp{0.0f, 0.0f, static_cast<float>(width), static_cast<float>(height), 0.0f, 1.0f};
    context_->RSSetViewports(1, &vp);
    context_->RSSetState(raster_.Get());
    context_->OMSetDepthStencilState(depthState_.Get(), 0);
    context_->IASetInputLayout(layout_.Get());
    context_->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    const UINT stride = sizeof(Vertex), offset = 0;
    ID3D11Buffer* vb = vertexBuffer_.Get();
    context_->IASetVertexBuffers(0, 1, &vb, &stride, &offset);
    context_->VSSetShader(vs_.Get(), nullptr, 0);
    context_->PSSetShader(ps_.Get(), nullptr, 0);
    ID3D11Buffer* cb = constantBuffer_.Get();
    context_->VSSetConstantBuffers(0, 1, &cb);
    context_->PSSetConstantBuffers(0, 1, &cb);

    const Mat4 viewProj = Multiply(ProjectionFov(view.fov, 0.05f, 100.0f), ViewMatrix(view.pose));
    const float floorOffset = FloorY();

    if (regionOn && !debug) {  // Boden als Orientierung in der virtuellen Umgebung
        const XrPosef floorPose{{0.0f, 0.0f, 0.0f, 1.0f}, {0.0f, floorOffset - 0.005f, 0.0f}};
        const float floorColor[4] = {0.003f, 0.0037f, 0.006f, 1.0f};
        DrawCube(floorPose, {6.0f, 0.01f, 6.0f}, floorColor, viewProj);
        const float lineColor[4] = {0.013f, 0.061f, 0.19f, 1.0f};
        for (int i = -6; i <= 6; ++i) {  // Gitter im 0,5-m-Raster
            const float at = 0.5f * static_cast<float>(i);
            DrawCube({{0, 0, 0, 1}, {at, floorOffset + 0.002f, 0}}, {0.012f, 0.004f, 6.0f}, lineColor, viewProj);
            DrawCube({{0, 0, 0, 1}, {0, floorOffset + 0.002f, at}}, {6.0f, 0.004f, 0.012f}, lineColor, viewProj);
        }
    }

    // In double reduzieren: XrTime als float wuerde nach einigen Tagen Laufzeit ruckeln.
    const float half = static_cast<float>(std::fmod(static_cast<double>(time) * 1e-9 * 0.3, 6.283185307179586));
    XrPosef cubePose{{0.0f, std::sin(half), 0.0f, std::cos(half)}, {0.0f, 1.2f + floorOffset, -1.0f}};
    const float cubeColor[4] = {0.9f, 0.3f, 0.2f, 1.0f};
    DrawCube(cubePose, {0.2f, 0.2f, 0.2f}, cubeColor, viewProj);

    const float handColor[2][4] = {{0.2f, 0.5f, 1.0f, 1.0f}, {1.0f, 0.7f, 0.1f, 1.0f}};
    for (int h = 0; h < 2; ++h) {
        if (handActive_[h]) DrawCube(handPose_[h], {0.04f, 0.04f, 0.12f}, handColor[h], viewProj);
    }

    const float anchorColor[4] = {0.3f, 0.9f, 0.4f, 1.0f};
    for (const Anchor& a : anchors_) DrawCube(a.pose, {0.06f, 0.06f, 0.06f}, anchorColor, viewProj);

    const mr::ViewInfo info{view.fov, unionFov_, viewProj, static_cast<float>(width), static_cast<float>(height),
                            floorOffset};
    DrawCutouts(info);
    context_->OMSetRenderTargets(1, &rtv, nullptr);  // ab hier ohne Tiefentest
    if (useCamera) {
        const float tans[4] = {std::tan(view.fov.angleLeft), std::tan(view.fov.angleRight),
                               std::tan(view.fov.angleUp), std::tan(view.fov.angleDown)};
        context_->RSSetViewports(1, &vp);
        camera_->Draw(context_.Get(), eye, tans, static_cast<float>(width), static_cast<float>(height),
                      {region_.cameraDistance, region_.cameraFlip, region_.cameraSwap, region::Effective(region_)});
    }
    if (menuOpen_) DrawMenu(info);
    context_->OMSetRenderTargets(0, nullptr, nullptr);
}

// Test-Hintergrund: 8 x 8 Felder in Magenta und Cyan, ohne Shader und Tiefentest.
void App::DrawCheckerboard(ID3D11RenderTargetView* rtv, int32_t width, int32_t height) {
    ComPtr<ID3D11DeviceContext1> context1;
    CheckHr(context_.As(&context1), "ID3D11DeviceContext1");
    const float magenta[4] = {1.0f, 0.0f, 1.0f, 1.0f};
    const float cyan[4] = {0.0f, 1.0f, 1.0f, 1.0f};
    std::vector<D3D11_RECT> odd;
    for (int y = 0; y < 8; ++y) {
        for (int x = 0; x < 8; ++x) {
            if ((x + y) % 2) odd.push_back({x * width / 8, y * height / 8, (x + 1) * width / 8, (y + 1) * height / 8});
        }
    }
    context1->ClearView(rtv, magenta, nullptr, 0);
    context1->ClearView(rtv, cyan, odd.data(), static_cast<UINT>(odd.size()));
}

void App::DrawCutouts(const mr::ViewInfo& info) {
    if (activeMode_ == region::Mode::Off) return;
    if (blendMode_ == XR_ENVIRONMENT_BLEND_MODE_OPAQUE && !(camera_ && region_.ownCamera)) {
        if (!opaqueHintShown_) std::printf("MR-Bereich ohne Wirkung: Blend-Modus ist OPAQUE (kein Passthrough).\n");
        opaqueHintShown_ = true;
        return;
    }
    mask_.Erase(context_.Get(), Resolved(activeMode_), info);
}

// Rahmen um die gewaehlte Aussparung und die Textflaeche links vor dem Kopf.
void App::DrawMenu(const mr::ViewInfo& info) {
    for (const region::Region& r : Resolved(LegacyMode())) {
        const float color[4] = {1.0f, 0.55f, 0.0f, 1.0f};
        if (r.id != menu_.selected) continue;
        mask_.Outline(context_.Get(), r, info, color);
        if (r.shape == region::Shape::Custom && r.pointCount > 0 && !r.world) {  // gewaehlter Eckpunkt als kleines Quadrat
            const int i = std::clamp(menu_.point, 0, r.pointCount - 1);
            region::Region mark = region::DefaultRegion(0, region::Shape::Window);
            mark.x = r.x + r.px[i] * r.width;
            mark.y = r.y + r.py[i] * r.height;
            mark.width = mark.height = 0.02f;
            const float white[4] = {1.0f, 1.0f, 1.0f, 1.0f};
            mask_.Outline(context_.Get(), mark, info, white);
        }
    }
    if (drawing_) {  // gezeichneter Umriss als Punktreihe (jeder dritte Punkt genuegt als Vorschau)
        const float orange[4] = {1.0f, 0.55f, 0.0f, 1.0f};
        for (size_t i = 0; i < stroke_.size(); i += 3) {
            region::Region dot = region::DefaultRegion(0, region::Shape::Window);
            dot.x = stroke_[i].first;
            dot.y = stroke_[i].second;
            dot.width = dot.height = 0.012f;
            mask_.Outline(context_.Get(), dot, info, orange);
        }
    }
    std::vector<std::wstring> lines = menu::Lines(region_, menu_, LegacyMode());
    if (activeMode_ == region::Mode::Off) lines[0] += L" - Aussparungen aus (Quadrat)";
    const Mat4 head = ModelMatrix(headPose_, {1, 1, 1});
    const float offset[3] = {-0.5f, -0.05f, -1.1f};
    XrPosef panel = headPose_;
    panel.position.x += head.m[0] * offset[0] + head.m[4] * offset[1] + head.m[8] * offset[2];
    panel.position.y += head.m[1] * offset[0] + head.m[5] * offset[1] + head.m[9] * offset[2];
    panel.position.z += head.m[2] * offset[0] + head.m[6] * offset[1] + head.m[10] * offset[2];
    constexpr float kWidth = 0.55f;
    const Mat4 mvp = Multiply(info.viewProj,
                              ModelMatrix(panel, {kWidth, kWidth * menu::kPanelHeight / menu::kPanelWidth, 1.0f}));
    context_->RSSetViewports(1, std::array<D3D11_VIEWPORT, 1>{{{0, 0, info.width, info.height, 0, 1}}}.data());
    panel_.Draw(context_.Get(), lines, menu_.row + 1, mvp);
}

// Einmalig nach 1 s Verfolgung: Kopfhoehe ausgeben und den Boden fuer floor_height = auto festlegen.
void App::MeasureHeadHeight() {
    if (floorMeasured_ || sessionState_ != XR_SESSION_STATE_FOCUSED) return;
    const auto now = std::chrono::steady_clock::now();
    if (trackedSince_ == std::chrono::steady_clock::time_point{}) trackedSince_ = now;
    if (now - trackedSince_ < std::chrono::seconds(1)) return;
    floorMeasured_ = true;
    const float headY = 0.5f * (views_[0].pose.position.y + views_[1].pose.position.y);
    autoFloorY_ = AutoFloor(stageSpace_, headY);
    std::printf("Kopfhoehe im Raum %s: %.2f m. Boden bei %.2f m (%s).\n", stageSpace_ ? "STAGE" : "LOCAL",
                headY, FloorY(), region_.floorAuto ? "automatisch" : "aus floor_height");
    if (stageSpace_ && headY <= 0.5f && region_.floorAuto) {
        std::printf("WARNUNG: Der STAGE-Nullpunkt liegt nicht am Boden. Raum-Setup in SteamVR ausfuehren oder "
                    "floor_height in mr_region.ini setzen.\n");
    }
}

void App::ReportScene() {
    const bool on = activeMode_ != region::Mode::Off;
    size_t cutouts = 0;
    for (const region::Region& r : region::Regions(region_, LegacyMode())) cutouts += r.enabled ? 1 : 0;
    std::string scene = std::string("Szene: Aussparungen=") + (on ? std::to_string(cutouts) : std::string("off")) +
                        ", Hintergrund=" +
                        (!on ? "durchsichtig (alles echt)"
                             : region_.debugBackground ? "TEST-Schachbrett Magenta/Cyan" : "dunkle Welt") +
                        ", Kamera=" +
                        (!(camera_ && region_.ownCamera) ? "aus" : camera_->Fresh() ? "Bild" : "kein Bild");
    if (scene == scene_) return;
    scene_ = std::move(scene);
    std::printf("%s\n", scene_.c_str());
}

void App::RenderFrame() {
    XrFrameWaitInfo wi{XR_TYPE_FRAME_WAIT_INFO};
    XrFrameState fs{XR_TYPE_FRAME_STATE};
    CheckXr(xrWaitFrame(session_, &wi, &fs), "xrWaitFrame");
    XrFrameBeginInfo bi{XR_TYPE_FRAME_BEGIN_INFO};
    CheckXr(xrBeginFrame(session_, &bi), "xrBeginFrame");
    const auto frameStart = std::chrono::steady_clock::now();

    PollInput(fs.predictedDisplayTime);

    XrCompositionLayerProjection layer{XR_TYPE_COMPOSITION_LAYER_PROJECTION};
    const XrCompositionLayerBaseHeader* layers[1] = {nullptr};
    uint32_t layerCount = 0;

    if (fs.shouldRender) {
        XrViewState vs{XR_TYPE_VIEW_STATE};
        XrViewLocateInfo li{XR_TYPE_VIEW_LOCATE_INFO};
        li.viewConfigurationType = XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO;
        li.displayTime = fs.predictedDisplayTime;
        li.space = appSpace_;
        uint32_t viewCount = 0;
        CheckXr(xrLocateViews(session_, &li, &vs, static_cast<uint32_t>(views_.size()), &viewCount, views_.data()),
                "xrLocateViews");
        const XrViewStateFlags need = XR_VIEW_STATE_POSITION_VALID_BIT | XR_VIEW_STATE_ORIENTATION_VALID_BIT;
        if ((vs.viewStateFlags & need) == need && viewCount == views_.size()) {
            MeasureHeadHeight();
            unionFov_ = mr::UnionFov(views_[0].fov, views_[1].fov);
            headPose_ = views_[0].pose;
            headPose_.position.x = 0.5f * (views_[0].pose.position.x + views_[1].pose.position.x);
            headPose_.position.y = 0.5f * (views_[0].pose.position.y + views_[1].pose.position.y);
            headPose_.position.z = 0.5f * (views_[0].pose.position.z + views_[1].pose.position.z);
            if (camera_ && region_.ownCamera) {
                camera_->SetImage(region::Effective(region_));
                camera_->Update(context_.Get());
            }
            for (uint32_t i = 0; i < viewCount; ++i) RenderView(i, views_[i], fs.predictedDisplayTime);
            CheckHr(device_->GetDeviceRemovedReason(), "D3D-Geraet verloren (Treiber neu gestartet?)");
            ReportScene();
            layer.space = appSpace_;
            layer.layerFlags = 0;
            if (blendMode_ == XR_ENVIRONMENT_BLEND_MODE_ALPHA_BLEND) {
                layer.layerFlags = XR_COMPOSITION_LAYER_BLEND_TEXTURE_SOURCE_ALPHA_BIT;
            }
            layer.viewCount = viewCount;
            layer.views = projViews_.data();
            layers[0] = reinterpret_cast<XrCompositionLayerBaseHeader*>(&layer);
            layerCount = 1;
        }
    }

    XrFrameEndInfo ei{XR_TYPE_FRAME_END_INFO};
    ei.displayTime = fs.predictedDisplayTime;
    ei.environmentBlendMode = blendMode_;
    ei.layerCount = layerCount;
    ei.layers = layerCount ? layers : nullptr;

    // Bildrate und eigene Rechenzeit (ohne Warten auf das Headset) alle 15 s melden.
    const auto now = std::chrono::steady_clock::now();
    const double ms = std::chrono::duration<double, std::milli>(now - frameStart).count();
    if (statsSince_ == std::chrono::steady_clock::time_point{}) statsSince_ = now;
    ++frames_;
    busyMs_ += ms;
    busyMaxMs_ = std::max(busyMaxMs_, ms);
    const double seconds = std::chrono::duration<double>(now - statsSince_).count();
    if (seconds >= 15.0) {
        std::printf("Bildrate %.0f/s (Headset-Takt %.0f/s), Rechenzeit je Bild %.1f ms, hoechstens %.1f ms\n",
                    frames_ / seconds, fs.predictedDisplayPeriod > 0 ? 1e9 / fs.predictedDisplayPeriod : 0.0,
                    busyMs_ / frames_, busyMaxMs_);
        frames_ = 0;
        busyMs_ = busyMaxMs_ = 0.0;
        statsSince_ = now;
    }
    CheckXr(xrEndFrame(session_, &ei), "xrEndFrame");
}

void App::Run() {
    CreateInstance();
    CreateDevice();
    CreateSession();
    CreateSpaces();
    CreateActions();
    CreateSwapchains();
    CreatePipeline();

    regionPath_ = region::SharedPath();
    if (regionPath_.empty()) Fail("Kein Ordner fuer mr_region.ini (LOCALAPPDATA fehlt)");
    std::error_code ec;
    std::filesystem::create_directories(regionPath_.parent_path(), ec);
    // Datei eines frueheren Stands einmalig uebernehmen (das Original bleibt liegen).
    for (const std::filesystem::path& previous : {region::PreviousSharedPath(), region::DefaultPath()}) {
        if (std::filesystem::exists(regionPath_, ec) || previous.empty() || !std::filesystem::exists(previous, ec)) continue;
        if (std::filesystem::copy_file(previous, regionPath_, ec)) {
            std::printf("Einstellungen uebernommen von %s\n", previous.u8string().c_str());
        }
    }
    LoadRegionConfig();
    activeMode_ = region_.mode;
    std::printf("MR-Bereich: %s\nEinstellungen: %s\n",
                activeMode_ == region::Mode::Off ? "off" : activeMode_ == region::Mode::Box ? "box" : "window",
                regionPath_.u8string().c_str());

    // Test des Layers in der Demo: der Layer holt dann das Kamerabild (nur ein OpenVR-Start je Prozess).
    const bool layerTest = region::EnvironmentValue(L"MR_LAYER_IN_DEMO") == L"1";
    if (blendMode_ == XR_ENVIRONMENT_BLEND_MODE_OPAQUE && region_.ownCamera && !layerTest) {
        auto cam = std::make_unique<camera::Passthrough>();
        if (cam->CreatePipeline(device_.Get()) && cam->Start(device_.Get())) {
            camera_ = std::move(cam);
        } else {
            failedCamera_ = std::move(cam);
            std::printf("Kein Passthrough: reines VR.\n");
        }
    }

    std::printf("Bereit. Dreieck = Menue (Bild, Aussparungen). Quadrat = Aussparungen an/aus. "
                "Rechts: Trigger = Anker setzen, Kreuz = Anker loeschen. Strg+C = Beenden.\n");

    while (!exiting_) {
        PollEvents();
        if (exiting_) break;
        if (std::chrono::steady_clock::now() >= nextRegionCheck_) {
            nextRegionCheck_ = std::chrono::steady_clock::now() + std::chrono::seconds(1);
            if (!draggingBox_ && !imageDirty_ && !regionsDirty_) LoadRegionConfig();
        }
        if ((imageDirty_ || regionsDirty_) && !grabbing_ &&
            std::chrono::steady_clock::now() - changedAt_ >= std::chrono::milliseconds(saveFailed_ ? 3000 : 700)) {
            SaveChanges();
        }
        if (g_quitRequested && !exitRequested_ && sessionRunning_) {
            exitRequested_ = true;
            CheckXr(xrRequestExitSession(session_), "xrRequestExitSession");
        } else if (g_quitRequested && !sessionRunning_) {
            break;
        }
        if (sessionRunning_) {
            RenderFrame();
        } else {
            std::this_thread::sleep_for(std::chrono::milliseconds(100));
        }
    }
}

// Bildziel ohne Headset auf dem Software-Rasterizer, im selben sRGB-Format wie die Swapchain.
struct Offscreen {
    ComPtr<ID3D11Texture2D> color, depth, staging;
    ComPtr<ID3D11RenderTargetView> rtv;
    ComPtr<ID3D11DepthStencilView> dsv;

    Offscreen(ID3D11Device* device, UINT size) {
        D3D11_TEXTURE2D_DESC td{};
        td.Width = td.Height = size;
        td.MipLevels = td.ArraySize = td.SampleDesc.Count = 1;
        td.Format = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
        td.BindFlags = D3D11_BIND_RENDER_TARGET;
        CheckHr(device->CreateTexture2D(&td, nullptr, &color), "CreateTexture2D(Test)");
        CheckHr(device->CreateRenderTargetView(color.Get(), nullptr, &rtv), "CreateRenderTargetView(Test)");
        td.BindFlags = 0;
        td.Usage = D3D11_USAGE_STAGING;
        td.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        CheckHr(device->CreateTexture2D(&td, nullptr, &staging), "CreateTexture2D(Staging)");
        td.Usage = D3D11_USAGE_DEFAULT;
        td.CPUAccessFlags = 0;
        td.Format = DXGI_FORMAT_D32_FLOAT;
        td.BindFlags = D3D11_BIND_DEPTH_STENCIL;
        CheckHr(device->CreateTexture2D(&td, nullptr, &depth), "CreateTexture2D(Testtiefe)");
        CheckHr(device->CreateDepthStencilView(depth.Get(), nullptr, &dsv), "CreateDepthStencilView(Test)");
    }
};

// Schreibt ein 32-Bit-BMP (oben nach unten); rgba wie aus der Textur gelesen.
bool WriteBmp(const std::filesystem::path& path, const std::vector<uint8_t>& rgba, UINT size) {
    BITMAPFILEHEADER file{};
    BITMAPINFOHEADER info{};
    file.bfType = 0x4D42;
    file.bfOffBits = sizeof(file) + sizeof(info);
    file.bfSize = file.bfOffBits + static_cast<DWORD>(rgba.size());
    info.biSize = sizeof(info);
    info.biWidth = static_cast<LONG>(size);
    info.biHeight = -static_cast<LONG>(size);
    info.biPlanes = 1;
    info.biBitCount = 32;
    std::vector<uint8_t> bgra = rgba;
    for (size_t i = 0; i + 3 < bgra.size(); i += 4) std::swap(bgra[i], bgra[i + 2]);
    std::ofstream out(path, std::ios::binary | std::ios::trunc);
    out.write(reinterpret_cast<const char*>(&file), sizeof(file));
    out.write(reinterpret_cast<const char*>(&info), sizeof(info));
    out.write(reinterpret_cast<const char*>(bgra.data()), static_cast<std::streamsize>(bgra.size()));
    out.flush();
    return static_cast<bool>(out);
}

// Linkes Auge mit den Standardwerten offscreen rendern (Kamera durch ein Pruefmuster ersetzt).
bool App::DumpFrames(const std::filesystem::path& folder, const std::string& what) {
    CheckHr(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, nullptr, 0, D3D11_SDK_VERSION, &device_,
                              nullptr, &context_),
            "D3D11CreateDevice(WARP)");
    CreatePipeline();
    blendMode_ = XR_ENVIRONMENT_BLEND_MODE_OPAQUE;  // wie unter SteamVR
    stageSpace_ = true;

    // Kalibrierung der PSVR2 (linke Kamera), Kamerabild als gelb-gruenes Muster.
    camera_ = std::make_unique<camera::Passthrough>();
    camera::Eye eye;
    eye.camToHead = {{{0.9651f, 0.0007f, 0.2617f, -0.0400f},
                      {-0.1320f, 0.8648f, 0.4845f, -0.0392f},
                      {-0.2260f, -0.5021f, 0.8347f, -0.0809f}}};
    eye.eyeToHead.m[0][3] = -0.032f;
    eye.fx = eye.fy = 117.32f / 1016.0f;
    eye.cx = 506.32f / 1016.0f;
    eye.cy = 503.57f / 1016.0f;
    camera_->SetEye(0, eye);
    constexpr uint32_t w = 512, h = 256;
    std::vector<uint8_t> pattern(w * h * 4, 255);
    for (uint32_t i = 0; i < w * h; ++i) {
        const bool odd = ((i % w) / 8 + (i / w) / 8) % 2;
        pattern[i * 4 + 0] = odd ? 230 : 60;
        pattern[i * 4 + 1] = 200;
        pattern[i * 4 + 2] = 40;
    }
    if (!camera_->CreatePipeline(device_.Get()) || !camera_->CreateImage(device_.Get(), w, h)) {
        Fail("Kameramuster nicht anlegbar");
    }

    constexpr UINT size = 900;
    Offscreen target(device_.Get(), size);
    XrView view{XR_TYPE_VIEW};
    const float pitch = -0.35f;  // 20 Grad nach unten, damit der Boden zu sehen ist
    view.pose = {{std::sin(pitch / 2), 0.0f, 0.0f, std::cos(pitch / 2)}, {-0.032f, 1.65f, 0.0f}};
    view.fov = {-0.93f, 0.75f, 0.84f, -0.84f};
    unionFov_ = {-0.93f, 0.93f, 0.84f, -0.84f};
    activeMode_ = what == "box" ? region::Mode::Box : region::Mode::Window;
    if (what == "multi" || what == "menu") {  // vier Formen zugleich
        region::Parse("[region1]\nx=0.22\ny=0.3\nwidth=0.2\nheight=0.18\n"
                      "[region2]\ntype=ellipse\nx=0.8\ny=0.35\nwidth=0.22\nheight=0.3\n"
                      "[region3]\ntype=box\nx=-0.35\ny=0.9\nz=-1\nwidth=0.35\nheight=0.3\ndepth=0.3\nyaw_deg=30\n"
                      "[region4]\ntype=sphere\nx=0.35\ny=0.9\nz=-1\nwidth=0.4\nheight=0.4\ndepth=0.4\n",
                      region_);
    }
    if (what == "custom") {  // Stern und Dreieck, Menue offen mit gewaehltem Eckpunkt
        region::Parse("[region1]\nx=0.3\ny=0.45\nwidth=0.3\nheight=0.4\nfeather=0.01\ntype=custom\n"
                      "points=0,-0.5; 0.12,-0.15; 0.5,-0.15; 0.2,0.1; 0.3,0.5; 0,0.28; -0.3,0.5; -0.2,0.1; -0.5,-0.15; -0.12,-0.15\n"
                      "[region2]\ntype=custom\nx=0.75\ny=0.5\nwidth=0.25\nheight=0.3\nfeather=0.04\npoints=0,-0.5; 0.5,0.5; -0.5,0.5\n",
                      region_);
        menu_.point = 3;
    }
    menuOpen_ = what == "menu" || what == "custom";
    menu_.selected = what == "custom" ? 1 : 3;
    headPose_ = view.pose;
    const std::wstring name = what == "window" ? L"frame" : L"frame_" + std::wstring(what.begin(), what.end());
    bool cameraVisible = true;

    for (const bool debug : {false, true}) {
        region_.debugBackground = debug;
        camera_->Upload(context_.Get(), pattern.data());
        DrawScene(target.rtv.Get(), target.dsv.Get(), size, size, 0, view, 0);
        context_->CopyResource(target.staging.Get(), target.color.Get());
        D3D11_MAPPED_SUBRESOURCE map{};
        CheckHr(context_->Map(target.staging.Get(), 0, D3D11_MAP_READ, 0, &map), "Map");
        std::vector<uint8_t> pixels(size * size * 4);
        for (UINT y = 0; y < size; ++y) {
            std::memcpy(&pixels[y * size * 4], static_cast<const uint8_t*>(map.pData) + y * map.RowPitch, size * 4);
        }
        context_->Unmap(target.staging.Get(), 0);
        size_t dark = 0, cameraPixels = 0, checker = 0;
        for (size_t i = 0; i < pixels.size(); i += 4) {
            const int red = pixels[i], green = pixels[i + 1], blue = pixels[i + 2];
            if (red < 25 && green < 25 && blue < 30) ++dark;
            else if (green > 180 && blue < 80) ++cameraPixels;
            else if (blue > 240 && (red > 240 || green > 240)) ++checker;
        }
        const double all = size * size / 100.0;
        std::printf("%s: dunkel %.1f %%, Kamerafenster %.1f %%, Schachbrett %.1f %%, Rest (Gitter, Wuerfel) %.1f %%\n",
                    debug ? "debug_background=true " : "debug_background=false", dark / all, cameraPixels / all,
                    checker / all, (size * size - dark - cameraPixels - checker) / all);
        cameraVisible = cameraVisible && cameraPixels > size * size / 100;  // mindestens 1 % echtes Bild
        const auto path = folder / (name + (debug ? L"_debug.bmp" : L".bmp"));
        if (!WriteBmp(path, pixels, size)) Fail("Bild konnte nicht geschrieben werden");
    }
    if (!cameraVisible) std::printf("FEHLER: kein Kamerabild im Bereich sichtbar\n");
    return cameraVisible;
}

// Rendert ohne Headset auf dem Software-Rasterizer (WARP) und prueft einzelne Pixel.
bool App::RenderSelfTest() {
    CheckHr(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, nullptr, 0, D3D11_SDK_VERSION, &device_,
                              nullptr, &context_),
            "D3D11CreateDevice(WARP)");
    CreatePipeline();
    blendMode_ = XR_ENVIRONMENT_BLEND_MODE_ALPHA_BLEND;
    stageSpace_ = true;

    constexpr UINT size = 64;
    Offscreen target(device_.Get(), size);
    auto& color = target.color;
    auto& staging = target.staging;
    auto& rtv = target.rtv;
    auto& dsv = target.dsv;

    XrView view{XR_TYPE_VIEW};
    view.pose = {{0.0f, 0.0f, 0.0f, 1.0f}, {0.0f, 1.2f, 0.0f}};
    view.fov = {-0.785f, 0.785f, 0.785f, -0.785f};
    unionFov_ = view.fov;

    bool ok = true;
    // Erwartet: Alpha in der Bildmitte (dort liegt der rote Wuerfel) und in der Ecke oben links.
    auto expect = [&](const char* name, region::Mode mode, bool invert, int centerAlpha, int cornerAlpha) {
        activeMode_ = mode;
        region_.invert = invert;
        DrawScene(rtv.Get(), dsv.Get(), size, size, 0, view, 0);
        context_->CopyResource(staging.Get(), color.Get());
        D3D11_MAPPED_SUBRESOURCE m{};
        CheckHr(context_->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &m), "Map");
        const auto* base = static_cast<const uint8_t*>(m.pData);
        const uint8_t* center = base + (size / 2) * m.RowPitch + (size / 2) * 4;
        const uint8_t* corner = base + m.RowPitch + 4;
        const int c = center[3], k = corner[3], red = center[0];
        context_->Unmap(staging.Get(), 0);
        const bool good = c == centerAlpha && k == cornerAlpha && (c == 0 ? red == 0 : red > 40);
        std::printf("  %s %s (Mitte Alpha %d Rot %d, Ecke Alpha %d)\n", good ? "OK    " : "FEHLER", name, c, red, k);
        ok = ok && good;
    };
    expect("off: Wuerfel farbig, Hintergrund durchsichtig", region::Mode::Off, false, 255, 0);
    expect("window: Fenster ausgespart", region::Mode::Window, false, 0, 255);
    expect("window invertiert: nur Fenster virtuell", region::Mode::Window, true, 255, 0);
    expect("box: Quader verdeckt den Wuerfel dahinter", region::Mode::Box, false, 0, 255);
    region_.boxZ = -2.0f;
    expect("box hinter dem Wuerfel: Wuerfel bleibt sichtbar", region::Mode::Box, false, 255, 255);

    camera_ = std::make_unique<camera::Passthrough>();
    const uint32_t imageW = 8, imageH = 4;
    std::vector<uint8_t> image(imageW * imageH * 4, 0);
    for (uint32_t i = 0; i < imageW * imageH; ++i) {
        image[i * 4 + (i % imageW < imageW / 2 ? 0 : 1)] = 255;
        image[i * 4 + 3] = 255;
    }
    if (!camera_->CreatePipeline(device_.Get()) || !camera_->CreateImage(device_.Get(), imageW, imageH)) return false;
    camera_->Upload(context_.Get(), image.data());
    // Bildmitte (Fenster) = Kamera, Ecke = virtueller Hintergrund (dunkelblau).
    auto cameraPixel = [&](const char* name, int eye, bool swap, int red, int green,
                           region::Mode mode = region::Mode::Window) {
        activeMode_ = mode;
        region_.invert = false;
        region_.cameraSwap = swap;
        DrawScene(rtv.Get(), dsv.Get(), size, size, eye, view, 0);
        context_->CopyResource(staging.Get(), color.Get());
        D3D11_MAPPED_SUBRESOURCE m{};
        CheckHr(context_->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &m), "Map");
        const auto* base = static_cast<const uint8_t*>(m.pData);
        const uint8_t* center = base + (size / 2) * m.RowPitch + (size / 2) * 4;
        const uint8_t* corner = base + m.RowPitch + 4;
        const bool good = center[0] == red && center[1] == green && center[3] == 255 && corner[0] < 20 &&
                          corner[1] < 20 && corner[2] > 10 && corner[3] == 255;
        std::printf("  %s %s (Mitte %d/%d/%d)\n", good ? "OK    " : "FEHLER", name, center[0], center[1],
                    center[2]);
        context_->Unmap(staging.Get(), 0);
        ok = ok && good;
    };
    cameraPixel("Kamera: linkes Auge zeigt linkes Bild", 0, false, 255, 0);
    cameraPixel("Kamera: rechtes Auge zeigt rechtes Bild", 1, false, 0, 255);
    cameraPixel("Kamera: camera_swap vertauscht", 0, true, 0, 255);
    region_.boxZ = -0.8f;
    cameraPixel("Kamera: Quader zeigt echtes Bild, aussen dunkel", 0, false, 255, 0, region::Mode::Box);

    // Anzeigewerte (sRGB) des Hintergrunds ausserhalb des Fensters.
    auto corner = [&](const char* name, bool debug, auto accept) {
        activeMode_ = region::Mode::Window;
        region_.debugBackground = debug;
        DrawScene(rtv.Get(), dsv.Get(), size, size, 0, view, 0);
        context_->CopyResource(staging.Get(), color.Get());
        D3D11_MAPPED_SUBRESOURCE m{};
        CheckHr(context_->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &m), "Map");
        const uint8_t* p = static_cast<const uint8_t*>(m.pData) + m.RowPitch + 4;
        const bool good = accept(p[0], p[1], p[2]) && p[3] == 255;
        std::printf("  %s %s (Ecke %d/%d/%d)\n", good ? "OK    " : "FEHLER", name, p[0], p[1], p[2]);
        context_->Unmap(staging.Get(), 0);
        ok = ok && good;
    };
    corner("Hintergrund in der Anzeige wirklich dunkel", false,
           [](int red, int green, int blue) { return red < 16 && green < 16 && blue < 24; });
    corner("debug_background zeigt Magenta/Cyan", true,
           [](int red, int green, int blue) { return blue == 255 && red + green == 255; });
    region_.debugBackground = false;

    // Einzelnes Pixel (RGBA) nach dem Zeichnen.
    auto pixel = [&](UINT x, UINT y) {
        DrawScene(rtv.Get(), dsv.Get(), size, size, 0, view, 0);
        context_->CopyResource(staging.Get(), color.Get());
        D3D11_MAPPED_SUBRESOURCE m{};
        CheckHr(context_->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &m), "Map");
        std::array<int, 4> p{};
        const uint8_t* at = static_cast<const uint8_t*>(m.pData) + y * m.RowPitch + x * 4;
        for (int i = 0; i < 4; ++i) p[i] = at[i];
        context_->Unmap(staging.Get(), 0);
        return p;
    };
    auto check = [&](const char* name, bool good) {
        std::printf("  %s %s\n", good ? "OK    " : "FEHLER", name);
        ok = ok && good;
    };

    // Bildverbesserung auf dem roten Kamerabild.
    activeMode_ = region::Mode::Window;
    region_.cameraSwap = false;
    region_.image = {};
    region_.image.invert = true;
    std::array<int, 4> p = pixel(32, 32);
    check("Bild: Negativ", p[0] == 0 && p[1] == 255 && p[2] == 255);
    region_.image = {};
    region_.image.brightness = -0.5f;
    p = pixel(32, 32);
    check("Bild: Helligkeit", p[0] > 115 && p[0] < 140 && p[1] == 0);
    region_.image = {};
    region_.image.tint = 2;
    p = pixel(32, 32);
    check("Bild: Toenung gruen", p[1] > 65 && p[1] < 88 && p[0] < p[1]);
    region_.image = {};
    region_.image.sharpness = 1.0f;
    region_.image.denoise = 1.0f;
    region_.image.smooth = true;
    p = pixel(32, 32);
    check("Bild: Schaerfe, Rauschfilter, Glaetten auf glatter Flaeche neutral", p[0] > 250 && p[1] < 5);
    region_.image = {};

    // Zeitlicher Filter: kleine Aenderung wird gemittelt, grosse (Bewegung) sofort uebernommen.
    camera_->SetDenoise(1.0f);
    camera_->Upload(context_.Get(), image.data());
    std::vector<uint8_t> dimmer = image;
    for (uint8_t& v : dimmer) v = v == 255 ? 235 : v;
    camera_->Upload(context_.Get(), dimmer.data());
    p = pixel(32, 32);
    // Sollwert: Gewicht 0.9 * (1 - 6 * 0.0265) = 0.757 fuers vorige Bild, linear 0.959 = sRGB 250.
    check("Zeitfilter mittelt kleines Rauschen", p[0] >= 249 && p[0] <= 251);
    std::vector<uint8_t> black(image.size(), 0);
    camera_->Upload(context_.Get(), black.data());
    p = pixel(32, 32);
    check("Zeitfilter zieht bei Bewegung nicht nach", p[0] < 8);
    camera_->SetDenoise(0.0f);

    // Mehrere Aussparungen ohne Kamera (Alpha).
    camera_.reset();
    check("Abschnitte lesen",
          region::Parse("[region1]\nx=0.25\nwidth=0.2\nheight=0.2\nfeather=0\n"
                        "[region2]\ntype=ellipse\nx=0.75\nwidth=0.3\nheight=0.3\nfeather=0\n",
                        region_).empty() && region_.regions.size() == 2);
    check("Mehrfach: Fenster und Ellipse ausgespart, Rest bleibt",
          pixel(16, 32)[3] == 0 && pixel(48, 32)[3] == 0 && pixel(32, 32)[3] == 255 && pixel(1, 1)[3] == 255);
    check("Ellipse: Ecke ihres Rechtecks bleibt", pixel(39, 23)[3] == 255);
    region_.regions[0].enabled = false;
    check("abgeschaltete Aussparung wirkt nicht", pixel(16, 32)[3] == 255 && pixel(48, 32)[3] == 0);
    region_.regions = {region::DefaultRegion(1, region::Shape::Sphere)};
    check("Kugel verdeckt den Wuerfel dahinter", pixel(32, 32)[3] == 0 && pixel(1, 1)[3] == 255);
    region_.regions[0].z = -2.0f;
    check("Wuerfel vor der Kugel bleibt sichtbar", pixel(32, 32)[3] == 255);
    region_.regions.clear();
    check("ohne Aussparungen bleibt alles virtuell", pixel(32, 32)[3] == 255 && pixel(1, 1)[3] == 255);

    // Eigene Form (Dreieck, Spitze oben): Shader und Parser gemeinsam pruefen.
    check("eigene Form lesen",
          region::Parse("[region1]\ntype=custom\nx=0.5\ny=0.5\nwidth=0.5\nheight=0.8\nfeather=0\npoints=0,-0.5; 0.5,0.5; -0.5,0.5\n",
                        region_).empty() && region_.regions.size() == 1 && region_.regions[0].pointCount == 3);
    check("eigene Form: Dreieck ausgespart, Ecken bleiben",
          pixel(32, 54)[3] == 0 && pixel(32, 10)[3] == 0 && pixel(20, 20)[3] == 255 && pixel(44, 20)[3] == 255 &&
              pixel(1, 1)[3] == 255);
    region_.regions[0].invert = true;
    check("eigene Form: innen/aussen umgedreht", pixel(32, 54)[3] == 255 && pixel(20, 20)[3] == 0);
    region_.regions.clear();

    // Menue: Rahmen und Textflaeche zeichnen.
    region_.regions = {region::DefaultRegion(1, region::Shape::Window)};
    menuOpen_ = true;
    headPose_ = view.pose;
    p = pixel(19, 32);
    menuOpen_ = false;
    check("Menueflaeche sichtbar", p[3] == 255 && p[2] > 18);
    return ok;
}

void App::Shutdown() {
    EndBoxDrag();  // auch nach einem Fehler mitten im Ziehen
    SaveChanges();
    std::printf("Beende OpenXR-Sitzung.\n");
    // camera_ bewusst erst danach (Member-Destruktor): VR_Shutdown vor dem OpenXR-Abbau stuerzt ab.
    for (auto& sc : swapchains_) {
        if (sc.handle != XR_NULL_HANDLE) xrDestroySwapchain(sc.handle);
        sc.handle = XR_NULL_HANDLE;
    }
    swapchains_.clear();
    for (auto& s : handSpace_) {
        if (s != XR_NULL_HANDLE) xrDestroySpace(s);
        s = XR_NULL_HANDLE;
    }
    if (appSpace_ != XR_NULL_HANDLE) xrDestroySpace(appSpace_);
    appSpace_ = XR_NULL_HANDLE;
    if (poseAction_ != XR_NULL_HANDLE) xrDestroyAction(poseAction_);
    if (selectAction_ != XR_NULL_HANDLE) xrDestroyAction(selectAction_);
    if (menuAction_ != XR_NULL_HANDLE) xrDestroyAction(menuAction_);
    if (editAction_ != XR_NULL_HANDLE) xrDestroyAction(editAction_);
    if (stickAction_ != XR_NULL_HANDLE) xrDestroyAction(stickAction_);
    poseAction_ = selectAction_ = menuAction_ = editAction_ = stickAction_ = XR_NULL_HANDLE;
    if (actionSet_ != XR_NULL_HANDLE) xrDestroyActionSet(actionSet_);
    actionSet_ = XR_NULL_HANDLE;
    if (session_ != XR_NULL_HANDLE) xrDestroySession(session_);
    session_ = XR_NULL_HANDLE;
    if (instance_ != XR_NULL_HANDLE) xrDestroyInstance(instance_);
    instance_ = XR_NULL_HANDLE;
    g_instanceForErrors = XR_NULL_HANDLE;
}

// Abschnitte, Zurueckschreiben, Menuelogik und Muell als Eingabe.
bool ConfigSelfTest() {
    bool ok = true;
    auto check = [&](const char* name, bool good) {
        std::printf("  %s %s\n", good ? "OK    " : "FEHLER", name);
        ok = ok && good;
    };
    region::Config c;
    auto errors = region::Parse("[region3]\ntype=box\nx=1,5\nwidth=-1\nheight=nan\n[region1]\n[region1]\ny=7\n"
                                "[region17]\nx=1\n[quatsch]\n",
                                c);
    check("Abschnitte: Komma, Grenzen, doppelt und unbekannt gemeldet",
          errors.size() == 4 && c.regionList && c.regions.size() == 2 && c.regions[0].id == 1 &&
              c.regions[0].y == 1.0f && c.regions[1].shape == region::Shape::Box && c.regions[1].x == 1.5f &&
              c.regions[1].width == 0.01f);
    check("neu gelesene Datei ohne Abschnitte verwirft alte",
          region::Parse("mode=box\n", c).empty() && !c.regionList && c.regions.empty());
    check("alte Schluessel ergeben eine Aussparung",
          region::Regions(c, region::Mode::Box).size() == 1 &&
              region::Regions(c, region::Mode::Box)[0].shape == region::Shape::Box);
    check("neuere schema_version gemeldet", region::Parse("schema_version=2\n", c).size() == 1 &&
                                                region::Parse("schema_version=1\n", c).empty());

    // Eigene Form: Parser, Grenzen, Speichern, Punkt-in-Polygon, Menue.
    region::Config cu;
    errors = region::Parse("[region1]\ntype=custom\nx=0.5\ny=0.5\nwidth=0.4\nheight=0.4\npoints=-0.5,-0.5; 0.5,-0.5; 0.5,0.5; -0.5,0.5\n"
                           "[region2]\ntype=custom\npoints=0,0; 1,1\n[region3]\ntype=custom\npoints=-9,0.2; 0.5,nan; 0,0.5; 7,7\n"
                           "[region4]\ntype=window\npoints=0,0; 1,1; 1,0\n",
                           cu);
    check("eigene Form: Quadrat gelesen", cu.regions.size() == 4 && cu.regions[0].shape == region::Shape::Custom &&
                                              cu.regions[0].pointCount == 4 && cu.regions[0].px[2] == 0.5f);
    check("eigene Form: zu wenige/ungueltige Punkte melden, Sechseck bleibt",
          errors.size() == 3 && cu.regions[1].pointCount == 6 && cu.regions[2].pointCount == 6 &&
              cu.regions[3].pointCount == 0);
    check("eigene Form: Punkte im Einheitsquadrat gehalten", [&] {
        region::Region r = region::DefaultRegion(1, region::Shape::Custom);
        r.pointCount = 3;
        r.px[0] = 9.0f; r.py[0] = -9.0f; r.px[1] = 0.1f; r.py[1] = 0.1f; r.px[2] = -0.1f; r.py[2] = 0.3f;
        region::Normalize(r);
        return r.pointCount == 3 && r.px[0] == 0.5f && r.py[0] == -0.5f;
    }());
    {
        const region::Region sq = cu.regions[0];  // Quadrat um (0.5, 0.5), 0.4 x 0.4
        check("Punkt-in-Polygon: innen und aussen",
              region::Inside(sq, 0.5f, 0.5f) && region::Inside(sq, 0.69f, 0.31f) && !region::Inside(sq, 0.75f, 0.5f) &&
                  !region::Inside(sq, 0.5f, 0.05f));
        region::Region bow = sq;  // Schmetterling: Kreuzung in der Mitte, links/rechts innen, oben/unten aussen
        const float bx[4] = {-0.5f, 0.5f, 0.5f, -0.5f}, by[4] = {-0.5f, 0.5f, -0.5f, 0.5f};
        for (int i = 0; i < 4; ++i) { bow.px[i] = bx[i]; bow.py[i] = by[i]; }
        check("Punkt-in-Polygon: sich selbst schneidend (gerade-ungerade)",
              region::Inside(bow, 0.35f, 0.5f) && region::Inside(bow, 0.65f, 0.5f) && !region::Inside(bow, 0.5f, 0.35f));
        region::Region plain = sq;
        plain.shape = region::Shape::Window;
        check("Punkt-in-Polygon: nur eigene Form", !region::Inside(plain, 0.5f, 0.5f));
    }
    const std::string cutext = region::UpdateChanges("", region::Config{}, cu);
    region::Config cuBack;
    errors = region::Parse(cutext, cuBack);
    check("eigene Form: Speichern und Lesen",
          errors.empty() && cuBack.regions.size() == 4 && cuBack.regions[0].pointCount == 4 &&
              cuBack.regions[0].py[3] == 0.5f && cutext.find("points = -0.500,-0.500;") != std::string::npos);

    // Im Raum fixieren: Schluessel, Festlegen mit Vorlauf, Speichern, Projektion ins Auge.
    {
        region::Config ac;
        errors = region::Parse("[region1]\ntype=custom\nanchor=world\nanchor_req=3\nanchor_dist=2.5\n"
                               "[region2]\ntype=box\nanchor=world\n[region3]\ntype=window\nanchor=quatsch\nanchor_req=-1\n",
                               ac);
        check("fixieren: Schluessel gelesen, Quader bleibt im Raum, Unsinn gemeldet",
              errors.size() == 2 && ac.regions[0].world && ac.regions[0].anchorReq == 3 && ac.regions[0].anchorDist == 2.5f &&
                  !ac.regions[1].world && !ac.regions[2].world && ac.regions[2].anchorReq == 0);
        region::Config back;
        errors = region::Parse(region::UpdateChanges("", region::Config{}, ac), back);
        check("fixieren: Speichern und Lesen",
              errors.empty() && back.regions[0].world && back.regions[0].anchorReq == 3 && back.regions[0].anchorDist == 2.5f &&
                  !back.regions[2].world);

        const float head[3] = {0.0f, 1.6f, 0.0f}, still[4] = {0, 0, 0, 1}, tans[4] = {-1, 1, 1, -1};
        std::vector<region::Region> list = {ac.regions[0]};
        list[0].anchorDist = 1.0f;
        list[0].x = 1.0f;  // rechter Rand des Blickfelds
        region::AnchorBook book;
        bool changed = region::ResolveAnchors(list, book, head, still, tans, 0.0f, 10.0, 5.0);
        check("fixieren: Vorlauf, bis dahin am Kopf", !changed && !list[0].hasAnchor && !book.at(1).fixed);
        list[0].hasAnchor = false;
        changed = region::ResolveAnchors(list, book, head, still, tans, 0.0f, 15.0, 5.0);
        check("fixieren: nach dem Vorlauf Punkt vor dem rechten Blickfeldrand",
              changed && list[0].hasAnchor && std::fabs(list[0].ax - 1.0f) < 1e-4f && std::fabs(list[0].ay - 1.6f) < 1e-4f &&
                  std::fabs(list[0].az + 1.0f) < 1e-4f);
        const float turned[4] = {0.0f, 0.70710678f, 0.0f, 0.70710678f};  // 90 Grad nach links gedreht
        list[0].hasAnchor = false;
        region::ResolveAnchors(list, book, head, turned, tans, 0.0f, 16.0, 5.0);
        check("fixieren: gespeicherter Punkt bleibt beim Kopfdrehen stehen", list[0].hasAnchor && std::fabs(list[0].ax - 1.0f) < 1e-4f);
        region::AnchorBook loaded = region::ParseAnchors(region::FormatAnchors(book));
        check("fixieren: Punkt ueberlebt Speichern und Laden",
              loaded.size() == 1 && loaded.at(1).fixed && loaded.at(1).req == 3 && std::fabs(loaded.at(1).x - 1.0f) < 1e-3f);
        list[0].hasAnchor = false;
        region::ResolveAnchors(list, loaded, head, turned, tans, 0.0f, 100.0, 5.0);
        check("fixieren: geladener Punkt gilt sofort", list[0].hasAnchor && std::fabs(list[0].ax - 1.0f) < 1e-3f);
        list[0].anchorReq = 4;  // neu fixieren: Zaehlung beginnt, alter Punkt entfaellt
        list[0].hasAnchor = false;
        changed = region::ResolveAnchors(list, loaded, head, turned, tans, 0.0f, 101.0, 5.0);
        check("fixieren: neue Nummer startet neu", changed && !list[0].hasAnchor && !loaded.at(1).fixed);
        region::ResolveAnchors(list, loaded, head, turned, tans, 0.0f, 106.0, 5.0);
        check("fixieren: neuer Punkt aus der neuen Kopfhaltung (Blick nach links -> x = -1)",
              list[0].hasAnchor && std::fabs(list[0].ax + 1.0f) < 1e-3f && std::fabs(list[0].az + 1.0f) < 1e-3f);
        list[0].world = false;
        check("fixieren: Wechsel zurueck zum Kopf entfernt den Eintrag", region::ResolveAnchors(list, loaded, head, still, tans, 0.0f, 107.0, 5.0) &&
                                                                         loaded.empty());

        // Projektion ins Auge: Blickfeld +-0.8 rad (rechts/links) und +-0.7 rad (oben/unten), Blick geradeaus.
        const XrFovf fov{-0.8f, 0.8f, 0.7f, -0.7f};
        const XrPosef pose{{0, 0, 0, 1}, {0.0f, 1.6f, 0.0f}};
        const Mat4 viewProj = Multiply(ProjectionFov(fov, 0.05f, 100.0f), ViewMatrix(pose));
        const mr::ViewInfo eye{fov, fov, viewProj, 64.0f, 64.0f, 0.0f};
        region::Region w = region::DefaultRegion(1, region::Shape::Window);
        w.world = w.hasAnchor = true;
        w.ax = 0.0f; w.ay = 1.6f; w.az = -1.0f;
        w.width = 0.2f; w.height = 0.1f;
        region::Region p;
        check("Projektion: Punkt geradeaus erscheint in der Mitte, gleiche Groesse",
              mr::Place(w, eye, p) && std::fabs(p.x - 0.5f) < 1e-3f && std::fabs(p.y - 0.5f) < 1e-3f && std::fabs(p.width - 0.2f) < 1e-3f);
        w.ax = 0.3f; w.ay = 1.9f;
        check("Projektion: rechts und oben vom Blick", mr::Place(w, eye, p) && p.x > 0.5f && p.y < 0.5f);
        w.ax = 0.0f; w.ay = 1.6f; w.az = -2.0f;
        check("Projektion: doppelte Tiefe halbiert die Groesse", mr::Place(w, eye, p) && std::fabs(p.width - 0.1f) < 1e-3f);
        w.az = 1.0f;
        check("Projektion: hinter dem Kopf nicht gezeichnet", !mr::Place(w, eye, p));
        w.world = false;
        check("Projektion: am Kopf haengende Form bleibt unveraendert", mr::Place(w, eye, p) && p.x == w.x && p.width == w.width);
    }

    menu::State s;
    const region::Region at;
    c = {};
    c.regionList = true;  // sonst wird erst die alte Einzelaussparung zu einem Abschnitt
    menu::Change(c, s, menu::NewCustom, 0, true, at, region::Mode::Window);
    check("Menue: neue eigene Form mit Standard-Sechseck",
          c.regions.size() == 1 && c.regions[0].shape == region::Shape::Custom && c.regions[0].pointCount == 6);
    menu::Change(c, s, menu::Anchor, 1, false, at, region::Mode::Window);
    const int req1 = c.regions[0].anchorReq;
    menu::Change(c, s, menu::Fix, 1, false, at, region::Mode::Window);  // Stick allein loest nichts aus
    check("Menue: Position wechselt auf Raum (neue Nummer), Stick fixiert nicht neu",
          c.regions[0].world && req1 == 1 && c.regions[0].anchorReq == req1);
    menu::Change(c, s, menu::Fix, 0, true, at, region::Mode::Window);
    check("Menue: hier fixieren zaehlt die Nummer hoch", c.regions[0].world && c.regions[0].anchorReq == req1 + 1);
    menu::Change(c, s, menu::Anchor, 1, false, at, region::Mode::Window);
    check("Menue: Position zurueck auf Kopf", !c.regions[0].world);
    for (int i = 0; i < 20; ++i) menu::Change(c, s, menu::AddPoint, 0, true, at, region::Mode::Window);
    check("Menue: Punkte einfuegen bis hoechstens 16", c.regions[0].pointCount == region::kMaxPoints);
    for (int i = 0; i < 20; ++i) menu::Change(c, s, menu::DeletePoint, 0, true, at, region::Mode::Window);
    check("Menue: Punkte loeschen bis mindestens 3", c.regions[0].pointCount == region::kMinPoints && s.point < 3);
    s.point = 0;
    menu::Change(c, s, menu::Point, 1, false, at, region::Mode::Window);
    check("Menue: Eckpunkt waehlen laeuft im Kreis", s.point == 1);
    for (int i = 0; i < 5; ++i) menu::Change(c, s, menu::Point, 1, false, at, region::Mode::Window);
    check("Menue: Eckpunkt bleibt im Bereich", s.point >= 0 && s.point < 3);
    // Freihand zeichnen: Kreis aus 200 Punkten -> vereinfachte Form; Kleckse und zu wenige Punkte werden abgelehnt.
    {
        std::vector<std::pair<float, float>> circle, dot = {{0.5f, 0.5f}, {0.505f, 0.5f}, {0.5f, 0.505f}};
        for (int i = 0; i <= 200; ++i) {
            const float a = 6.2831853f * static_cast<float>(i) / 200.0f;
            circle.emplace_back(0.4f + 0.2f * std::cos(a), 0.6f + 0.1f * std::sin(a));
        }
        region::Region r;
        check("Freihand: Kreis wird zur eigenen Form mit passendem Rechteck",
              region::FromStroke(circle, r) && r.shape == region::Shape::Custom && r.pointCount >= 8 &&
                  r.pointCount <= region::kMaxPoints && std::fabs(r.x - 0.4f) < 0.01f && std::fabs(r.y - 0.6f) < 0.01f &&
                  std::fabs(r.width - 0.4f) < 0.01f && std::fabs(r.height - 0.2f) < 0.01f);
        check("Freihand: Klecks, zwei Punkte und NaN abgelehnt",
              !region::FromStroke(dot, r) && !region::FromStroke({{0.1f, 0.1f}, {0.5f, 0.5f}}, r) &&
                  !region::FromStroke({{0.1f, 0.1f}, {0.5f, 0.5f}, {std::nanf(""), 0.2f}}, r));
        std::vector<std::pair<float, float>> zig;  // Zickzack mit 100 Ecken muss auf hoechstens 16 Punkte schrumpfen
        for (int i = 0; i < 100; ++i) zig.emplace_back(0.1f + 0.008f * i, i % 2 ? 0.3f : 0.7f);
        check("Freihand: Zickzack wird auf hoechstens 16 Punkte vereinfacht",
              !region::FromStroke(zig, r) || r.pointCount <= region::kMaxPoints);
        region::Config fc;
        fc.regionList = true;
        menu::State fs;
        check("Menue: Umriss wird neue eigene Form und gewaehlt",
              menu::AddStroke(fc, fs, circle, region::Mode::Window) == menu::kRegions && fc.regions.size() == 1 &&
                  fs.selected == fc.regions[0].id && fc.regions[0].shape == region::Shape::Custom);
        check("Menue: Klecks aendert nichts", menu::AddStroke(fc, fs, dot, region::Mode::Window) == menu::kNothing &&
                                                  fc.regions.size() == 1);
    }
    c = {};
    s = {};
    region::Parse("preset=dunkel\n", c);
    menu::Change(c, s, menu::Brightness, 1, false, at, region::Mode::Window);
    check("Menue: Voreinstellung wird beim Aendern zu eigenen Werten",
          c.preset == 0 && c.image.exposure == 1.0f && std::fabs(c.image.brightness - 0.02f) < 1e-4f);
    for (int i = 0; i < 200; ++i) menu::Change(c, s, menu::Brightness, 1, false, at, region::Mode::Window);
    check("Menue: Werte bleiben in den Grenzen", c.image.brightness == 0.5f);
    check("Menue: Aktionszeile nur mit Trigger",
          menu::Change(c, s, menu::NewBox, 1, false, at, region::Mode::Window) == menu::kNothing && !c.regionList);
    for (int i = 0; i < 20; ++i) menu::Change(c, s, menu::NewBox, 0, true, at, region::Mode::Window);
    check("Menue: hoechstens 16 Aussparungen", c.regions.size() == 16);
    for (int i = 0; i < 20; ++i) menu::Change(c, s, menu::Delete, 0, true, at, region::Mode::Window);
    check("Menue: alle loeschbar", c.regions.empty() && c.regionList);
    check("Menue: Zeilenzahl passt in die Flaeche",
          static_cast<int>(menu::Lines(c, s, region::Mode::Window).size()) * menu::kRowHeight <= menu::kPanelHeight);

    c = {};
    region::Parse("[region2]\ntype=sphere\nx=0.5\nyaw_deg=45\nenabled=false\n", c);
    c.preset = 3;
    c.image.tint = 1;
    std::string text = region::Update(region::kDefaultText, "", region::ImageValues(c));
    region::Config onDisk;
    region::Parse("[region5]\ntype=box\n", onDisk);
    text = region::UpdateChanges(text + "\n[region5]\ntype=box\n", onDisk, c);
    region::Config back;
    check("Speichern und Lesen ergibt dieselben Werte",
          region::Parse(text, back).empty() && back.regions.size() == 1 && back.regions[0].id == 2 &&
              back.regions[0].shape == region::Shape::Sphere && !back.regions[0].enabled &&
              back.regions[0].yawDeg == 45.0f && back.preset == 3 && back.image.tint == 1 &&
              text.find("# Mixed-Reality") == 0);
    const region::Config saved = c;
    c.regions.clear();
    check("geloeschte Aussparungen bleiben geloescht",
          region::Parse(region::UpdateChanges(text, saved, c), back).empty() && back.regionList && back.regions.empty());

    // Fremde Aenderungen (App, Editor) und Tippfehler ueberleben das Speichern aus der Brille.
    region::Config base;
    region::Parse("brightness = 0\n[region1]\nx = 0.2\n", base);
    region::Config edited = base;
    edited.image.contrast = 1.5f;
    edited.regions[0].width = 0.5f;
    const std::string disk = "brightness = 0.2\n[region1]\nx = 0.3O # Tippfehler\n[region4]\ntype = box\n";
    const std::string merged = region::UpdateChanges(disk, base, edited);
    check("Speichern laesst fremde Aenderungen stehen",
          merged.find("brightness = 0.2\n") != std::string::npos && merged.find("x = 0.3O # Tippfehler") != std::string::npos &&
              merged.find("[region4]") != std::string::npos && merged.find("contrast = 1.500") != std::string::npos &&
              merged.find("width = 0.500") != std::string::npos);
    check("ohne Aenderung wird nichts umgeschrieben", region::UpdateChanges(disk, base, base) == disk);
    const std::string bom = region::Update("\xEF\xBB\xBF[region1]\nx = 0.2\n", "", {{"region_list", "true"}});
    check("BOM stoert das Speichern nicht",
          region::Parse(bom, back).empty() && back.regions.size() == 1 && back.enabled);
    check("Loeschen behaelt Kommentare vor dem naechsten Abschnitt",
          region::RemoveSection("[region1]\nx = 1\n# fuer zwei\n[region2]\ny = 1\n", "region1") ==
              "# fuer zwei\n[region2]\ny = 1\n");
    check("leer oder nur Leerraum erkannt", region::Blank("\xEF\xBB\xBF \r\n") && !region::Blank("a=1"));

    std::string noise;
    uint32_t seed = 12345;
    for (int i = 0; i < 60000; ++i) {  // Zufallsbytes mit vielen Sonderzeichen
        seed = seed * 1103515245u + 12345u;
        const char special[] = "[]=#\n.,-region0123456789 ";
        noise += (seed >> 8) % 3 ? special[(seed >> 16) % (sizeof(special) - 1)] : static_cast<char>(seed >> 24);
    }
    const bool bounded = region::Parse(noise, back).size() <= 20 && back.regions.size() <= 16;
    region::UpdateChanges(noise, region::Config{}, back);
    check("Zufallsdaten ohne Absturz", bounded);
    return ok;
}

// Prueft Parser, Dateischreiben und Maske ohne Headset.
bool SelfTest() {
    bool ok = true;
    auto check = [&](const char* name, bool good) {
        std::printf("  %s %s\n", good ? "OK    " : "FEHLER", name);
        ok = ok && good;
    };
    region::Config c;
    check("Standardtext fehlerfrei", region::Parse(region::kDefaultText, c).empty() && c.mode == region::Mode::Window);
    check("gueltige Werte", region::Parse("\xEF\xBB\xBFmode=box\r\ninvert = true # x\r\nbox_x=-1.5\r\n", c).empty() &&
                                c.mode == region::Mode::Box && c.invert && c.boxX == -1.5f);
    const auto bad = region::Parse("mode=quatsch\nbox_x=1,5,0\nbox_y=nan\nbox_z=1e999\ninvert=1\nfoo=2\nohne\n=3\n", c);
    check("ungueltige Werte behalten den alten Wert",
          bad.size() == 8 && c.mode == region::Mode::Box && c.boxX == -1.5f && c.boxY == 1.1f && c.invert);
    check("Werte werden geklammert", region::Parse("window_width=-3\nfeather=9\n", c).empty() &&
                                         c.windowWidth == 0.01f && c.feather == 0.5f);
    check("leere Datei aendert nichts", region::Parse("", c).empty() && c.boxX == -1.5f);
    const std::string updated = region::UpdateText("# bleibt\r\nbox_x = 1\r\n", {{"box_x", 2.5f}, {"box_z", -1.0f}});
    check("Zurueckschreiben erhaelt Kommentare", updated == "# bleibt\nbox_x = 2.500\nbox_z = -1.000\n");

    check("floor_height: Zahl und auto", region::Parse("floor_height=-1.2\n", c).empty() && !c.floorAuto &&
                                             c.floorHeight == -1.2f && region::Parse("floor_height=auto\n", c).empty() &&
                                             c.floorAuto);
    check("Boden automatisch", AutoFloor(true, 1.7f) == 0.0f && AutoFloor(true, 0.0f) == -1.6f &&
                                   AutoFloor(false, 0.1f) == 0.1f - 1.6f);

    region::Config pose;
    check("Controller-Lage: NaN/inf verworfen, Werte begrenzt",
          !region::SetBoxPose(pose, std::nanf(""), 0, 0, 0) && !region::SetBoxPose(pose, 0, 0, 0, HUGE_VALF) &&
              pose.boxX == 0.0f && pose.boxY == 1.1f && region::SetBoxPose(pose, 1e30f, 1, -1, 90) &&
              pose.boxX == 50.0f && pose.boxZ == -1.0f && pose.boxYawDeg == 90.0f);

    wchar_t tempDir[MAX_PATH + 1] = {};
    GetTempPathW(MAX_PATH, tempDir);
    const std::filesystem::path file =
        std::filesystem::path(tempDir) / (L"mr_region_test_" + std::to_wstring(GetCurrentProcessId()) + L".ini");
    check("Kommentar am Zeilenende bleibt",
          region::UpdateText("box_x = 1 # Tisch\n", {{"box_x", 2.0f}}) == "box_x = 2.000 # Tisch\n");

    std::string text;
    check("Schreiben und Lesen", region::WriteText(file, "a") && region::WriteText(file, updated) &&
                                     region::ReadText(file, text) && text == updated);
    check("Anlegen ersetzt keine vorhandene Datei",
          !region::WriteText(file, "neu", false) && region::ReadText(file, text) && text == updated);
    std::ofstream(file, std::ios::binary) << std::string(region::kMaxFileSize + 1, '#');
    check("zu grosse Datei abgelehnt",
          !region::ReadText(file, text) && !region::WriteText(file, std::string(region::kMaxFileSize + 1, '#')));
    std::error_code ec;
    std::filesystem::remove(file, ec);
    check("fehlende Datei und Ordner abgelehnt",
          !region::ReadText(file, text) && !region::ReadText(tempDir, text) &&
              !region::WriteText(file / L"x.ini", "a"));

    ok = ConfigSelfTest() && ok;
    App app;
    ok = app.RenderSelfTest() && ok;
    std::printf("Selbsttest %s\n", ok ? "bestanden" : "FEHLGESCHLAGEN");
    return ok;
}

}  // namespace

int main(int argc, char** argv) {
    std::setvbuf(stdout, nullptr, _IONBF, 0);  // Meldungen auch bei Umleitung oder Absturz sichtbar
    SetConsoleCtrlHandler(ConsoleHandler, TRUE);
    int rc = 0;
    try {
        if (argc > 1 && std::strcmp(argv[1], "--selftest") == 0) return SelfTest() ? 0 : 1;
        if (argc > 1 && std::strcmp(argv[1], "--dump-frame") == 0) {
            const std::string what = argc == 4 && std::strcmp(argv[2], "--mode") == 0 ? argv[3] : argc == 2 ? "window" : "";
            if (what != "window" && what != "box" && what != "multi" && what != "menu" && what != "custom") {
                std::fprintf(stderr, "Aufruf: mr_demo --dump-frame [--mode window|box|multi|menu|custom]\n");
                return 2;
            }
            App dump;
            return dump.DumpFrames(region::DefaultPath().parent_path(), what) ? 0 : 1;
        }
        App app;
        app.Run();
    } catch (const std::exception& e) {
        std::fprintf(stderr, "FEHLER: %s\n", e.what());
        rc = 1;
    }
    g_done = true;
    return rc;
}
