// XR_APILAYER_mr_region: legt das Kamerabild der Brille mit den Aussparungen aus mr_region.ini als
// zusaetzliche Ebene ueber ein fremdes OpenXR-Spiel. Spieltexturen werden nicht angefasst.
// Grundsatz: Bei jedem Fehler wird der Layer still und reicht alle Aufrufe unveraendert durch.

#include <windows.h>
#include <unknwn.h>
#include <d3d11_1.h>
#include <d3d11_4.h>
#include <d3d11on12.h>
#include <d3d12.h>
#include <delayimp.h>

#include "camera.h"
#include "compositor.h"
#include "region_config.h"

#include <openxr/openxr.h>
#include <openxr/openxr_loader_negotiation.h>
#include <openxr/openxr_platform.h>

#include <algorithm>
#include <chrono>
#include <cstdio>
#include <ctime>
#include <map>
#include <memory>
#include <mutex>
#include <string>
#include <vector>

namespace mrlayer {

using Microsoft::WRL::ComPtr;
using Clock = std::chrono::steady_clock;

constexpr const char* kLayerName = "XR_APILAYER_mr_region";
constexpr uint32_t kMaxLayers = XR_MIN_COMPOSITION_LAYERS_SUPPORTED;  // das garantiert jede Runtime

#define MR_NEXT(X)                                                                                                   \
    X(xrDestroyInstance) X(xrCreateSession) X(xrDestroySession) X(xrEndFrame) X(xrEnumerateReferenceSpaces)          \
    X(xrCreateReferenceSpace) X(xrDestroySpace) X(xrLocateViews) X(xrEnumerateSwapchainFormats)                      \
    X(xrCreateSwapchain) X(xrDestroySwapchain) X(xrEnumerateSwapchainImages) X(xrAcquireSwapchainImage)              \
    X(xrWaitSwapchainImage) X(xrReleaseSwapchainImage)

struct Next {
    PFN_xrGetInstanceProcAddr getInstanceProcAddr = nullptr;
#define MR_DECLARE(name) PFN_##name name = nullptr;
    MR_NEXT(MR_DECLARE)
#undef MR_DECLARE
};

inline std::filesystem::path DataFile(const wchar_t* name) {
    const std::filesystem::path ini = region::SharedPath();
    return ini.empty() ? std::filesystem::path() : ini.parent_path() / name;
}

// Kleines Protokoll; ab 256 KiB wird einmal nach .old rotiert. Nur Ereignisse, nie je Bild.
inline void LogUnsafe(const char* text) {
    static std::mutex mutex;
    std::lock_guard<std::mutex> lock(mutex);
    const std::filesystem::path path = DataFile(L"mr_layer.log");
    if (path.empty()) return;
    std::error_code ec;
    std::filesystem::create_directories(path.parent_path(), ec);
    if (std::filesystem::file_size(path, ec) > 256 * 1024 && !ec) {
        std::filesystem::path old = path;
        old += L".old";
        MoveFileExW(path.c_str(), old.c_str(), MOVEFILE_REPLACE_EXISTING);
    }
    FILE* file = _wfsopen(path.c_str(), L"a", _SH_DENYNO);
    if (!file) return;
    SYSTEMTIME t;
    GetLocalTime(&t);
    std::fprintf(file, "%04u-%02u-%02u %02u:%02u:%02u [%lu] %.400s\n", t.wYear, t.wMonth, t.wDay, t.wHour, t.wMinute,
                 t.wSecond, GetCurrentProcessId(), text);
    std::fclose(file);
}
// Eine Ausnahme im Protokoll darf nie ins Spiel gelangen.
inline void Log(const char* text) noexcept {
    try {
        LogUnsafe(text);
    } catch (...) {
    }
}

inline std::filesystem::path ExePath() {
    std::wstring buf(32768, L'\0');
    const DWORD n = GetModuleFileNameW(nullptr, &buf[0], static_cast<DWORD>(buf.size()));
    buf.resize(n < buf.size() ? n : 0);
    return buf;
}

// Fuehrt fn aus; ein Zugriffsfehler (Treiber, OpenVR) wird abgefangen. Keine C++-Objekte in dieser Funktion.
inline bool GuardRaw(void (*fn)(void*), void* argument) {
    __try {
        fn(argument);
        return true;
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}
template <class F>
bool Guard(F&& f) {
    return GuardRaw([](void* p) { (*static_cast<F*>(p))(); }, &f);
}

// Nie in Spielen mit erkennbarem Anti-Cheat, und nicht in der eigenen Demo (die mischt selbst).
inline const char* BlockReason() {
    const std::filesystem::path exe = ExePath();
    if (_wcsicmp(exe.filename().c_str(), L"mr_demo.exe") == 0 && region::EnvironmentValue(L"MR_LAYER_IN_DEMO") != L"1") {
        return "eigene MR-Demo";
    }
    for (const wchar_t* module : {L"EasyAntiCheat_x64.dll", L"EasyAntiCheat_EOS.dll", L"BEClient_x64.dll"}) {
        if (GetModuleHandleW(module)) return "Anti-Cheat geladen";
    }
    std::filesystem::path folder = exe.parent_path();
    for (int up = 0; up < 4 && !folder.empty() && folder != folder.root_path(); ++up, folder = folder.parent_path()) {
        for (const wchar_t* marker : {L"EasyAntiCheat", L"BattlEye", L"start_protected_game.exe"}) {
            std::error_code ec;
            if (std::filesystem::exists(folder / marker, ec)) return "Anti-Cheat im Spielordner";
        }
    }
    return nullptr;
}

struct EyeTarget {
    XrSwapchain handle = XR_NULL_HANDLE;
    int32_t width = 0, height = 0;
    std::vector<ComPtr<ID3D11Texture2D>> textures;  // bei D3D12 die verpackten Ressourcen
    std::vector<ComPtr<ID3D11RenderTargetView>> views;
};

class Layer {
public:
    std::mutex mutex;
    Next next;
    XrInstance instance = XR_NULL_HANDLE;  // die eine Instanz, in die wir eingehaengt sind
    std::map<XrInstance, PFN_xrGetInstanceProcAddr> forwards;  // Kette jeder Instanz (auch fremder Zweitinstanzen)
    PFN_xrGetInstanceProcAddr anyForward = nullptr;
    bool allowed = false;
    bool firstFrameLogged = false;
    XrSession session = XR_NULL_HANDLE;
    Clock::time_point nextConfigCheck{};

    // ---- Sitzung ----
    void Attach(XrSession created, const XrSessionCreateInfo& info) {
        if (session != XR_NULL_HANDLE) return;
        const XrGraphicsBindingD3D11KHR* d3d11 = nullptr;
        const XrGraphicsBindingD3D12KHR* d3d12 = nullptr;
        for (auto* p = static_cast<const XrBaseInStructure*>(info.next); p; p = p->next) {
            if (p->type == XR_TYPE_GRAPHICS_BINDING_D3D11_KHR) d3d11 = reinterpret_cast<const XrGraphicsBindingD3D11KHR*>(p);
            if (p->type == XR_TYPE_GRAPHICS_BINDING_D3D12_KHR) d3d12 = reinterpret_cast<const XrGraphicsBindingD3D12KHR*>(p);
        }
        if (const char* blocked = BlockReason()) {
            session = created;
            return Disable(blocked);
        }
        session = created;
        systemId_ = info.systemId;
        broken_ = false;
        reason_.clear();
        frames_ = 0;
        floorFrames_ = 0;
        if (d3d11 && d3d11->device) {
            api_ = "d3d11";
            if (!UseD3D11(d3d11->device)) return Disable("D3D11-Geraet nicht nutzbar (11.1 noetig)");
        } else if (d3d12 && d3d12->device && d3d12->queue) {
            api_ = "d3d12";
            device12_ = d3d12->device;
            queue12_ = d3d12->queue;
            if (!UseD3D12(d3d12->device, d3d12->queue)) return Disable("D3D11On12 nicht verfuegbar");
        } else {
            api_ = "none";
            return Disable("Grafikschnittstelle nicht unterstuetzt (nur D3D11 und D3D12)");
        }
        mask_ = std::make_unique<mr::RegionMask>();
        if (!mask_->Create(device_.Get())) return Disable("Masken-Shader nicht anlegbar");
        if (!CreateSpace()) return Disable("kein Bezugsraum");
        Log((std::string("Sitzung uebernommen: ") + api_).c_str());
    }

    void Detach() {
        if (session == XR_NULL_HANDLE) return;
        DestroyTargets();
        if (space_ != XR_NULL_HANDLE) next.xrDestroySpace(space_);
        space_ = XR_NULL_HANDLE;
        if (camera_) camera_->ReleaseDevice();
        cameraBound_ = false;
        mask_.reset();
        if (on12_ && context_) {  // eigener Kontext: aufraeumen, bevor das Spielgeraet verschwindet
            context_->ClearState();
            context_->Flush();
        }
        state_.Reset();
        multithread_.Reset();
        fence12_.Reset();
        queue12_.Reset();
        device12_.Reset();
        context1_.Reset();
        on12_.Reset();
        context_.Reset();
        device_.Reset();
        WriteStatus("closed", 0);
        session = XR_NULL_HANDLE;
        Log("Sitzung beendet.");
    }

    // Im fremden Prozess wird OpenVR nie heruntergefahren (das Spiel kann es selbst benutzen). Nach dem Ende
    // der Instanz sind die OpenVR-Zeiger nicht mehr verlaesslich.
    // shortcut: legt ein Spiel nach dem ersten Kamerabild eine neue Instanz an, bleibt der Layer bis zum
    // Neustart aus; erst aendern, wenn ein Spiel das tut.
    void RetireCamera() {
        if (cameraTried_) cameraStarted_ = false;
        cameraBound_ = false;
    }

    void Disable(const char* why) noexcept {
        broken_ = true;
        try {
            reason_ = why;
            Log((std::string("Layer inaktiv: ") + why).c_str());
        } catch (...) {
        }
        WriteStatus("disabled", 0);
    }

    // Standard: kein Spiel. Nur was in allowed_apps steht (Dateiname, getrennt durch , oder ;) oder "*".
    bool AppAllowed() const {
        const std::string exe = ExePath().filename().string();
        std::string name;
        for (char ch : exe) name += static_cast<char>(std::tolower(static_cast<unsigned char>(ch)));
        std::string list = config_.apps + ",", item;
        for (char ch : list) {
            if (ch != ',' && ch != ';') {
                item += ch;
                continue;
            }
            item = region::Trim(item);
            if (item == "*" || item == name) return true;
            item.clear();
        }
        return false;
    }

    // ---- Bild ----
    // true: layer/views sind gefuellt und sollen zusaetzlich angezeigt werden.
    bool Render(XrTime time, const XrCompositionLayerProjectionView* game, XrCompositionLayerProjection& layer,
                XrCompositionLayerProjectionView* out) {
        if (broken_ || !device_) return false;
        const auto start = Clock::now();
        PollConfig();
        if (configured_ && config_.enabled && !AppAllowed()) {
            Why("Programm steht nicht in allowed_apps");
            return false;
        }
        std::vector<region::Region> regions = region::Regions(config_, config_.mode);
        const bool any = std::any_of(regions.begin(), regions.end(), [](const region::Region& r) { return r.enabled; });
        if (!configured_ || !config_.enabled || config_.mode == region::Mode::Off || !config_.ownCamera || !any) {
            Why(!configured_ ? "keine Einstellungsdatei" : "in den Einstellungen abgeschaltet oder leer");
            return false;
        }
        if (!EnsureCamera()) return false;

        XrViewLocateInfo li{XR_TYPE_VIEW_LOCATE_INFO};
        li.viewConfigurationType = XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO;
        li.displayTime = time;
        li.space = space_;
        XrViewState viewState{XR_TYPE_VIEW_STATE};
        XrView views[2] = {{XR_TYPE_VIEW}, {XR_TYPE_VIEW}};
        uint32_t count = 0;
        const XrViewStateFlags need = XR_VIEW_STATE_POSITION_VALID_BIT | XR_VIEW_STATE_ORIENTATION_VALID_BIT;
        if (XR_FAILED(next.xrLocateViews(session, &li, &viewState, 2, &count, views)) || count != 2 ||
            (viewState.viewStateFlags & need) != need) {
            return false;
        }
        // Boden erst nach etwa einer Sekunde Verfolgung festlegen.
        const float headY = 0.5f * (views[0].pose.position.y + views[1].pose.position.y);
        if (floorFrames_ < 90) {
            ++floorFrames_;
            autoFloor_ = mr::AutoFloor(stage_, headY);
        }
        const float floorY = config_.floorAuto ? autoFloor_ : config_.floorHeight;
        ResolveAnchors(regions, views, floorY);
        if (!EnsureTargets(game)) return false;

        if (!Draw(regions, views, floorY, out)) return false;

        layer = {XR_TYPE_COMPOSITION_LAYER_PROJECTION};
        layer.layerFlags = XR_COMPOSITION_LAYER_BLEND_TEXTURE_SOURCE_ALPHA_BIT;
        layer.space = space_;
        layer.viewCount = 2;
        layer.views = out;
        regionCount_ = static_cast<int>(
            std::count_if(regions.begin(), regions.end(), [](const region::Region& r) { return r.enabled; }));
        busyMs_ += std::chrono::duration<double, std::milli>(Clock::now() - start).count();
        reason_.clear();
        return true;
    }

    // Alle 2 s fuer die App: laeuft der Layer, wie schnell, was fehlt.
    void Heartbeat(bool active) {
        if (broken_) return;
        ++frames_;
        if (active) ++activeFrames_;
        const auto now = Clock::now();
        if (statsSince_ == Clock::time_point{}) statsSince_ = now;
        const double seconds = std::chrono::duration<double>(now - statsSince_).count();
        if (seconds < 2.0) return;
        WriteStatus(active ? "active" : "idle", seconds);
        frames_ = activeFrames_ = 0;
        busyMs_ = 0;
        statsSince_ = now;
    }

private:
    bool UseD3D11(ID3D11Device* device) {
        device_ = device;
        device_->GetImmediateContext(&context_);
        ComPtr<ID3D11Device1> device1;
        if (FAILED(device_.As(&device1)) || FAILED(context_.As(&context1_))) return false;
        device_.As(&multithread_);  // optional: schuetzt die Zeichenfolge vor Aufrufen anderer Threads des Spiels
        const D3D_FEATURE_LEVEL level = device_->GetFeatureLevel();
        const UINT flags = (device_->GetCreationFlags() & D3D11_CREATE_DEVICE_SINGLETHREADED)
                               ? D3D11_1_CREATE_DEVICE_CONTEXT_STATE_SINGLETHREADED
                               : 0;
        return SUCCEEDED(device1->CreateDeviceContextState(flags, &level, 1, D3D11_SDK_VERSION, __uuidof(ID3D11Device1),
                                                           nullptr, &state_));
    }

    // D3D12-Spiele: ein D3D11-Geraet auf der Warteschlange des Spiels, damit derselbe Zeichencode reicht.
    bool UseD3D12(ID3D12Device* device, ID3D12CommandQueue* queue) {
        IUnknown* queues[] = {queue};
        if (FAILED(D3D11On12CreateDevice(device, D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, queues, 1, 0, &device_,
                                         &context_, nullptr))) {
            return false;
        }
        return SUCCEEDED(device_.As(&on12_));
    }

    bool CreateSpace() {
        uint32_t count = 0;
        if (XR_FAILED(next.xrEnumerateReferenceSpaces(session, 0, &count, nullptr)) || count == 0) return false;
        std::vector<XrReferenceSpaceType> types(count);
        if (XR_FAILED(next.xrEnumerateReferenceSpaces(session, count, &count, types.data()))) return false;
        stage_ = std::find(types.begin(), types.end(), XR_REFERENCE_SPACE_TYPE_STAGE) != types.end();
        XrReferenceSpaceCreateInfo info{XR_TYPE_REFERENCE_SPACE_CREATE_INFO};
        info.referenceSpaceType = stage_ ? XR_REFERENCE_SPACE_TYPE_STAGE : XR_REFERENCE_SPACE_TYPE_LOCAL;
        info.poseInReferenceSpace.orientation.w = 1.0f;
        return XR_SUCCEEDED(next.xrCreateReferenceSpace(session, &info, &space_));
    }

    // Im Raum fixierte Formen: Punkte aus mr_anchor.ini (neben der Einstellungsdatei) laden, neue nach 5 s Vorlauf
    // aus der Kopfhaltung festlegen und speichern. Beim Vorlauf haengt die Form noch am Kopf.
    void ResolveAnchors(std::vector<region::Region>& regions, const XrView* views, float floorY) {
        const std::filesystem::path ini = region::SharedPath();
        if (ini.empty() || std::none_of(regions.begin(), regions.end(), [](const region::Region& r) { return r.world; })) {
            return;
        }
        const std::filesystem::path path = ini.parent_path() / L"mr_anchor.ini";
        if (!anchorsLoaded_) {
            anchorsLoaded_ = true;
            std::string text;
            if (region::ReadText(path, text)) anchors_ = region::ParseAnchors(text);
        }
        const XrFovf u = mr::UnionFov(views[0].fov, views[1].fov);
        const float pos[3] = {0.5f * (views[0].pose.position.x + views[1].pose.position.x),
                              0.5f * (views[0].pose.position.y + views[1].pose.position.y),
                              0.5f * (views[0].pose.position.z + views[1].pose.position.z)};
        const XrQuaternionf& q = views[0].pose.orientation;
        const float quat[4] = {q.x, q.y, q.z, q.w}, tans[4] = {std::tan(u.angleLeft), std::tan(u.angleRight), std::tan(u.angleUp), std::tan(u.angleDown)};
        const double now = std::chrono::duration<double>(Clock::now().time_since_epoch()).count();
        if (region::ResolveAnchors(regions, anchors_, pos, quat, tans, floorY, now, 5.0)) {
            region::WriteText(path, region::FormatAnchors(anchors_), true, false);
            Log("Raumpunkt einer Aussparung festgelegt.");
        }
    }

    void PollConfig() {
        const auto now = Clock::now();
        if (now < nextConfigCheck) return;
        nextConfigCheck = now + std::chrono::seconds(1);
        const std::filesystem::path path = region::SharedPath();
        std::error_code ec;
        const auto stamp = std::filesystem::last_write_time(path, ec);
        if (ec) {
            configured_ = false;
            configStamp_ = {};
            return;
        }
        if (configured_ && stamp == configStamp_) return;
        std::string text;
        if (!region::ReadText(path, text) || region::Blank(text)) return;  // wird gerade geschrieben: naechstes Mal
        config_ = {};  // eine aus der Datei gestrichene Zeile gilt wieder als Standardwert
        for (const std::string& e : region::Parse(text, config_)) Log(("mr_region.ini: " + e).c_str());
        configStamp_ = stamp;
        configured_ = true;
    }

    // Ein Versuch je Prozess; ein Fehlstart wird nicht abgebaut (VR_Shutdown in laufender Sitzung stuerzt ab).
    bool EnsureCamera() {
        if (!cameraTried_) {
            cameraTried_ = true;
            camera_ = std::make_unique<camera::Passthrough>();
            bool started = false;
            cameraStarted_ = Guard([&] { started = StartCamera(); }) && started;
            cameraBound_ = cameraStarted_;
        } else if (cameraStarted_ && !cameraBound_) {
            cameraBound_ = camera_->Rebind(device_.Get());
        }
        if (!cameraBound_) Why("Kamera nicht verfuegbar");
        return cameraBound_;
    }

#ifdef MR_LAYER_TEST
    bool StartCamera();  // Pruefmuster statt OpenVR (layer_test.cpp)
    void UpdateCamera();
#else
    bool StartCamera() {
        // Ein zweites VR_Init im selben Prozess (Spiel nutzt OpenVR selbst) stuerzt in vrclient_x64.dll ab.
        // shortcut: erkennt nur eine geladene openvr_api.dll, kein einkompiliertes OpenVR; Spiel dann per
        // enabled = false ausnehmen.
        const bool ownDemo = _wcsicmp(ExePath().filename().c_str(), L"mr_demo.exe") == 0;
        if (GetModuleHandleW(L"openvr_api.dll") && !ownDemo) {
            Log("Spiel nutzt selbst OpenVR: Kamera wird nicht gestartet.");
            return false;
        }
        if (!LoadOpenVr()) {
            Log("openvr_api.dll neben dem Layer fehlt.");
            return false;
        }
        return camera_->CreatePipeline(device_.Get()) && camera_->Start(device_.Get());
    }
    void UpdateCamera() { camera_->Update(context_.Get()); }

public:
    // Immer die openvr_api.dll aus dem Ordner des Layers, nie eine aus dem Spielordner.
    static HMODULE LoadOpenVr() {
        HMODULE self = nullptr;
        if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                                reinterpret_cast<LPCWSTR>(&Log), &self)) {
            return nullptr;
        }
        std::wstring path(32768, L'\0');
        const DWORD n = GetModuleFileNameW(self, &path[0], static_cast<DWORD>(path.size()));
        if (n == 0 || n >= path.size()) return nullptr;
        path.resize(n);
        const std::filesystem::path dll = std::filesystem::path(path).parent_path() / L"openvr_api.dll";
        return LoadLibraryExW(dll.c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
    }

private:
#endif

    bool EnsureTargets(const XrCompositionLayerProjectionView* game) {
        if (eyes_[0].handle != XR_NULL_HANDLE) return true;
        uint32_t count = 0;
        if (XR_FAILED(next.xrEnumerateSwapchainFormats(session, 0, &count, nullptr)) || count == 0) return Broken("keine Bildformate");
        std::vector<int64_t> formats(count);
        if (XR_FAILED(next.xrEnumerateSwapchainFormats(session, count, &count, formats.data()))) return Broken("keine Bildformate");
        int64_t format = 0;
        for (int64_t wanted : {DXGI_FORMAT_R8G8B8A8_UNORM_SRGB, DXGI_FORMAT_B8G8R8A8_UNORM_SRGB}) {
            if (std::find(formats.begin(), formats.end(), wanted) != formats.end()) {
                format = wanted;
                break;
            }
        }
        if (format == 0) return Broken("kein sRGB-Bildformat");
        for (int e = 0; e < 2; ++e) {
            EyeTarget& t = eyes_[e];
            // Groesse wie das Spiel, aber begrenzt: das Kamerabild ist ohnehin grob.
            t.width = std::clamp<int32_t>(game[e].subImage.imageRect.extent.width, 256, 2048);
            t.height = std::clamp<int32_t>(game[e].subImage.imageRect.extent.height, 256, 2048);
            XrSwapchainCreateInfo info{XR_TYPE_SWAPCHAIN_CREATE_INFO};
            info.usageFlags = XR_SWAPCHAIN_USAGE_SAMPLED_BIT | XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT;
            info.format = format;
            info.sampleCount = info.faceCount = info.arraySize = info.mipCount = 1;
            info.width = static_cast<uint32_t>(t.width);
            info.height = static_cast<uint32_t>(t.height);
            if (XR_FAILED(next.xrCreateSwapchain(session, &info, &t.handle))) {
                t.handle = XR_NULL_HANDLE;
                return Broken("xrCreateSwapchain fehlgeschlagen");
            }
            if (!CollectImages(t, static_cast<DXGI_FORMAT>(format))) return Broken("Swapchain-Bilder nicht nutzbar");
        }
        return true;
    }

    bool CollectImages(EyeTarget& t, DXGI_FORMAT format) {
        uint32_t count = 0;
        if (XR_FAILED(next.xrEnumerateSwapchainImages(t.handle, 0, &count, nullptr)) || count == 0) return false;
        t.textures.assign(count, nullptr);
        if (on12_) {
            std::vector<XrSwapchainImageD3D12KHR> images(count, {XR_TYPE_SWAPCHAIN_IMAGE_D3D12_KHR});
            if (XR_FAILED(next.xrEnumerateSwapchainImages(t.handle, count, &count,
                    reinterpret_cast<XrSwapchainImageBaseHeader*>(images.data())))) return false;
            const D3D11_RESOURCE_FLAGS flags{D3D11_BIND_RENDER_TARGET, 0, 0, 0};
            for (uint32_t i = 0; i < count; ++i) {
                // Farbbilder sind zwischen Warten und Freigeben im Zustand RENDER_TARGET (XR_KHR_D3D12_enable).
                if (FAILED(on12_->CreateWrappedResource(images[i].texture, &flags, D3D12_RESOURCE_STATE_RENDER_TARGET,
                                                        D3D12_RESOURCE_STATE_RENDER_TARGET,
                                                        IID_PPV_ARGS(&t.textures[i])))) return false;
            }
        } else {
            std::vector<XrSwapchainImageD3D11KHR> images(count, {XR_TYPE_SWAPCHAIN_IMAGE_D3D11_KHR});
            if (XR_FAILED(next.xrEnumerateSwapchainImages(t.handle, count, &count,
                    reinterpret_cast<XrSwapchainImageBaseHeader*>(images.data())))) return false;
            for (uint32_t i = 0; i < count; ++i) t.textures[i] = images[i].texture;
        }
        D3D11_RENDER_TARGET_VIEW_DESC desc{};
        desc.Format = format;
        desc.ViewDimension = D3D11_RTV_DIMENSION_TEXTURE2D;
        t.views.assign(count, nullptr);
        for (uint32_t i = 0; i < count; ++i) {
            if (FAILED(device_->CreateRenderTargetView(t.textures[i].Get(), &desc, &t.views[i]))) return false;
        }
        return true;
    }

    void DestroyTargets() {
        for (EyeTarget& t : eyes_) {
            t.views.clear();
            t.textures.clear();
        }
        WaitIdle();  // xrDestroySwapchain verlangt, dass alle Befehle mit diesen Bildern fertig sind
        for (EyeTarget& t : eyes_) {
            if (t.handle != XR_NULL_HANDLE) next.xrDestroySwapchain(t.handle);
            t.handle = XR_NULL_HANDLE;
        }
    }

    // Wartet (hoechstens 250 ms), bis die GPU alles aus unseren Zeichenbefehlen abgearbeitet hat.
    void WaitIdle() {
        if (!context_) return;
        const auto end = Clock::now() + std::chrono::milliseconds(250);
        if (on12_) {
            context_->Flush();
            if (!fence12_ && device12_) device12_->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence12_));
            if (!fence12_ || !queue12_) return;
            const UINT64 value = ++fence12Value_;
            if (FAILED(queue12_->Signal(fence12_.Get(), value)) || fence12_->GetCompletedValue() >= value) return;
            const HANDLE done = CreateEventW(nullptr, FALSE, FALSE, nullptr);
            if (!done) return;
            if (SUCCEEDED(fence12_->SetEventOnCompletion(value, done))) WaitForSingleObject(done, 250);
            CloseHandle(done);
            return;
        }
        ComPtr<ID3D11Query> query;
        const D3D11_QUERY_DESC desc{D3D11_QUERY_EVENT, 0};
        if (FAILED(device_->CreateQuery(&desc, &query))) return;
        context_->End(query.Get());
        context_->Flush();
        while (context_->GetData(query.Get(), nullptr, 0, 0) == S_FALSE && Clock::now() < end) Sleep(1);
    }

    // Rechnet in einem eigenen Kontextzustand und gibt den des Spiels auch bei einer Ausnahme zurueck.
    struct StateScope {
        explicit StateScope(Layer& layer) : l(layer) {
            if (l.multithread_) {
                l.multithread_->Enter();
                locked = true;
            }
            if (l.state_) l.context1_->SwapDeviceContextState(l.state_.Get(), &previous);
        }
        ~StateScope() {
            if (l.state_ && previous) l.context1_->SwapDeviceContextState(previous.Get(), nullptr);
            if (locked) l.multithread_->Leave();
        }
        StateScope(const StateScope&) = delete;
        StateScope& operator=(const StateScope&) = delete;
        Layer& l;
        ComPtr<ID3DDeviceContextState> previous;
        bool locked = false;
    };

    // Bilder anfordern und abwarten sowie freigeben geschieht ausserhalb unseres Kontextzustands: die Runtime
    // darf dabei den Kontext des Spiels so vorfinden, wie das Spiel ihn verlassen hat.
    bool Draw(const std::vector<region::Region>& regions, const XrView* views, float floorY,
              XrCompositionLayerProjectionView* out) {
        uint32_t index[2] = {};
        for (int e = 0; e < 2; ++e) {
            XrSwapchainImageAcquireInfo acquire{XR_TYPE_SWAPCHAIN_IMAGE_ACQUIRE_INFO};
            XrSwapchainImageWaitInfo wait{XR_TYPE_SWAPCHAIN_IMAGE_WAIT_INFO};
            wait.timeout = 200000000;  // 0,2 s: ein Spiel nie auf Dauer anhalten
            if (XR_FAILED(next.xrAcquireSwapchainImage(eyes_[e].handle, &acquire, &index[e]))) return Broken("Bild nicht anforderbar");
            if (next.xrWaitSwapchainImage(eyes_[e].handle, &wait) != XR_SUCCESS) return Broken("Bild nicht bereit");
        }
        bool drawn = false;
        {
            StateScope scope(*this);
            drawn = DrawEyes(regions, views, floorY, index);
        }
        bool released = true;
        for (EyeTarget& t : eyes_) {
            XrSwapchainImageReleaseInfo release{XR_TYPE_SWAPCHAIN_IMAGE_RELEASE_INFO};
            released = XR_SUCCEEDED(next.xrReleaseSwapchainImage(t.handle, &release)) && released;
        }
        if (!released) return Broken("Bild nicht freigebbar");
        if (!drawn) return false;
        for (int e = 0; e < 2; ++e) {
            out[e] = {XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW};
            out[e].pose = views[e].pose;
            out[e].fov = views[e].fov;
            out[e].subImage.swapchain = eyes_[e].handle;
            out[e].subImage.imageRect.extent = {eyes_[e].width, eyes_[e].height};
        }
        if (device_->GetDeviceRemovedReason() != S_OK) return Broken("D3D-Geraet verloren");
        return true;
    }

    bool DrawEyes(const std::vector<region::Region>& regions, const XrView* views, float floorY, const uint32_t* index) {
        camera_->SetImage(region::Effective(config_));
        UpdateCamera();
        if (!camera_->Fresh()) {  // nie ein altes oder leeres Bild ueber das Spiel legen
            Why(FourCamerasInUse() ? "kein Kamerabild: das Handtracking nutzt gerade die vier Kameras"
                                   : "kein Kamerabild");
            return false;
        }
        const XrFovf unionFov = mr::UnionFov(views[0].fov, views[1].fov);
        for (int e = 0; e < 2; ++e) {
            EyeTarget& t = eyes_[e];
            if (index[e] >= t.views.size()) return false;
            ID3D11Resource* wrapped = t.textures[index[e]].Get();
            if (on12_) on12_->AcquireWrappedResources(&wrapped, 1);
            ID3D11RenderTargetView* target = t.views[index[e]].Get();
            context_->OMSetRenderTargets(1, &target, nullptr);
            const float start[4] = {0.0f, 0.0f, 0.0f, 1.0f};  // Alpha 1, die Masken ziehen davon ab
            context_->ClearRenderTargetView(target, start);
            const float width = static_cast<float>(t.width), height = static_cast<float>(t.height);
            const mr::Mat4 viewProj = mr::Multiply(mr::ProjectionFov(views[e].fov, 0.05f, 100.0f),
                                                   mr::ViewMatrix(views[e].pose));
            mask_->Erase(context_.Get(), regions, {views[e].fov, unionFov, viewProj, width, height, floorY});
            const D3D11_VIEWPORT viewport{0.0f, 0.0f, width, height, 0.0f, 1.0f};
            context_->RSSetViewports(1, &viewport);
            const float tans[4] = {std::tan(views[e].fov.angleLeft), std::tan(views[e].fov.angleRight),
                                   std::tan(views[e].fov.angleUp), std::tan(views[e].fov.angleDown)};
            camera_->Draw(context_.Get(), e, tans, width, height,
                          {config_.cameraDistance, config_.cameraFlip, config_.cameraSwap,
                           region::Effective(config_), true});
            context_->OMSetRenderTargets(0, nullptr, nullptr);
            if (on12_) {
                on12_->ReleaseWrappedResources(&wrapped, 1);
                context_->Flush();
            }
        }
        return true;
    }
    // Der Treiber liefert keine BC4-Bilder, solange ein Programm den Vier-Kamera-Modus anfordert (four_cameras.h).
    static bool FourCamerasInUse() {
        const HANDLE mapping = OpenFileMappingW(FILE_MAP_READ, FALSE, L"Local\\PSVR2Tools_VierKameras");
        if (!mapping) return false;
        bool used = false;
        if (const void* view = MapViewOfFile(mapping, FILE_MAP_READ, 0, 0, 64)) {
            uint64_t requestedAt = 0;
            std::memcpy(&requestedAt, static_cast<const uint8_t*>(view) + 8, sizeof(requestedAt));
            const uint64_t now = GetTickCount64();
            used = requestedAt != 0 && requestedAt <= now + 2000 && now < requestedAt + 2000;
            UnmapViewOfFile(view);
        }
        CloseHandle(mapping);
        return used;
    }

    // Grund fuer "idle" in die Statusdatei und, nur bei Wechsel, ins Protokoll.
    void Why(const char* text) {
        if (reason_ == text) return;
        reason_ = text;
        Log(text);
    }

    bool Broken(const char* why) {
        Disable(why);
        return false;
    }

    void WriteStatus(const char* state, double seconds) noexcept {
        try {
            WriteStatusUnsafe(state, seconds);
        } catch (...) {
        }
    }

    void WriteStatusUnsafe(const char* state, double seconds) {
        const std::filesystem::path path = DataFile(L"mr_status.ini");
        if (path.empty()) return;
        std::error_code ec;
        std::filesystem::create_directories(path.parent_path(), ec);
        char line[1024];
        std::snprintf(line, sizeof(line),
                      "schema_version = 1\ntime_utc = %lld\npid = %lu\napp = %.200s\napi = %s\nstate = %s\n"
                      "reason = %.200s\nfps = %.1f\nlayer_ms = %.2f\nregions = %d\n",
                      static_cast<long long>(std::time(nullptr)), GetCurrentProcessId(),
                      ExePath().filename().u8string().c_str(), api_, state, reason_.c_str(),
                      seconds > 0 ? frames_ / seconds : 0.0, activeFrames_ > 0 ? busyMs_ / activeFrames_ : 0.0,
                      activeFrames_ > 0 ? regionCount_ : 0);
        // shortcut: Schreiben im Bild-Thread (alle 2 s, ohne Flush); eigener Thread, falls Ruckler auffallen.
        region::WriteText(path, line, true, false);
    }

    XrSystemId systemId_ = XR_NULL_SYSTEM_ID;
    const char* api_ = "none";
    bool broken_ = false;
    std::string reason_;
    ComPtr<ID3D11Device> device_;
    ComPtr<ID3D11DeviceContext> context_;
    ComPtr<ID3D11DeviceContext1> context1_;
    ComPtr<ID3DDeviceContextState> state_;
    ComPtr<ID3D11On12Device> on12_;
    ComPtr<ID3D11Multithread> multithread_;
    ComPtr<ID3D12Device> device12_;
    ComPtr<ID3D12CommandQueue> queue12_;
    ComPtr<ID3D12Fence> fence12_;
    UINT64 fence12Value_ = 0;
    std::unique_ptr<mr::RegionMask> mask_;
    std::unique_ptr<camera::Passthrough> camera_;
    bool cameraTried_ = false, cameraStarted_ = false, cameraBound_ = false;
    XrSpace space_ = XR_NULL_HANDLE;
    bool stage_ = false;
    EyeTarget eyes_[2];
    region::Config config_;
    bool configured_ = false;
    std::filesystem::file_time_type configStamp_{};
    region::AnchorBook anchors_;  // festgelegte Raumpunkte (mr_anchor.ini)
    bool anchorsLoaded_ = false;
    float autoFloor_ = 0.0f;
    int floorFrames_ = 0;
    int frames_ = 0, activeFrames_ = 0, regionCount_ = 0;
    double busyMs_ = 0.0;
    Clock::time_point statsSince_{};
};

// Nie zerstoert: Destruktoren fuer D3D und OpenVR duerfen nicht beim Entladen des Prozesses laufen.
inline Layer& State() {
    static Layer* layer = new Layer();
    return *layer;
}

// Nie ein Fehler ins Spiel: jede Ausnahme und jeder Zugriffsfehler schaltet den Layer ab.
XrResult XRAPI_CALL CreateSession(XrInstance instance, const XrSessionCreateInfo* info, XrSession* session) {
    Layer& l = State();
    const XrResult result = l.next.xrCreateSession(instance, info, session);
    if (XR_SUCCEEDED(result) && info && session && instance == l.instance) {
        try {
            std::lock_guard<std::mutex> lock(l.mutex);
            if (!Guard([&] { l.Attach(*session, *info); })) l.Disable("Zugriffsfehler beim Start der Sitzung");
        } catch (...) {
            l.Disable("Ausnahme beim Start der Sitzung");
        }
    }
    return result;
}

XrResult XRAPI_CALL DestroySession(XrSession session) {
    Layer& l = State();
    PFN_xrDestroySession forward = l.next.xrDestroySession;
    try {
        std::lock_guard<std::mutex> lock(l.mutex);
        if (session == l.session && !Guard([&] { l.Detach(); })) l.Disable("Zugriffsfehler beim Ende der Sitzung");
    } catch (...) {
        l.Disable("Ausnahme beim Ende der Sitzung");
    }
    return forward(session);
}

// Nur diese Fehler kommen von einer unzulaessigen Ebene; alles andere ist Sache des Spiels.
inline bool LooksLikeOurLayer(XrResult r) {
    return r == XR_ERROR_LAYER_INVALID || r == XR_ERROR_LAYER_LIMIT_EXCEEDED || r == XR_ERROR_SWAPCHAIN_RECT_INVALID ||
           r == XR_ERROR_VALIDATION_FAILURE;
}

XrResult XRAPI_CALL EndFrame(XrSession session, const XrFrameEndInfo* info) {
    Layer& l = State();
    PFN_xrEndFrame forward = l.next.xrEndFrame;
    std::vector<const XrCompositionLayerBaseHeader*> layers;
    XrFrameEndInfo changed{};
    XrCompositionLayerProjection mine{XR_TYPE_COMPOSITION_LAYER_PROJECTION};
    XrCompositionLayerProjectionView views[2];
    bool add = false;
    try {
        std::lock_guard<std::mutex> lock(l.mutex);
        if (session == l.session && info && info->layers && info->layerCount > 0) {
            // Unsere Ebene kommt direkt ueber das letzte Stereobild: Anzeigen des Spiels (Quads) bleiben davor.
            const XrCompositionLayerProjection* game = nullptr;
            uint32_t at = 0;
            for (uint32_t i = 0; i < info->layerCount; ++i) {
                const XrCompositionLayerBaseHeader* header = info->layers[i];
                if (!header || header->type != XR_TYPE_COMPOSITION_LAYER_PROJECTION) continue;
                const auto* projection = reinterpret_cast<const XrCompositionLayerProjection*>(header);
                if (projection->viewCount == 2 && projection->views) {
                    game = projection;
                    at = i;
                }
            }
            if (game && info->layerCount < kMaxLayers &&
                !Guard([&] { add = l.Render(info->displayTime, game->views, mine, views); })) {
                add = false;
                l.Disable("Zugriffsfehler im Layer");
            }
            if (!l.firstFrameLogged) {
                l.firstFrameLogged = true;
                Log(("Erstes Bild: " + std::to_string(info->layerCount) + " Ebenen, Stereoebene " + (game ? "ja" : "nein")).c_str());
            }
            l.Heartbeat(add);
            if (add) {
                layers.assign(info->layers, info->layers + info->layerCount);
                layers.insert(layers.begin() + at + 1, reinterpret_cast<const XrCompositionLayerBaseHeader*>(&mine));
                changed = *info;
                changed.layerCount = static_cast<uint32_t>(layers.size());
                changed.layers = layers.data();
            }
        }
    } catch (...) {
        add = false;
        l.Disable("Ausnahme im Layer");
    }
    // Der Aufruf an die Runtime laeuft ohne unseren Mutex.
    if (!add) return forward(session, info);
    const XrResult result = forward(session, &changed);
    if (XR_SUCCEEDED(result) || !LooksLikeOurLayer(result)) return result;
    try {
        std::lock_guard<std::mutex> lock(l.mutex);
        l.Disable("Zusatzebene von der Runtime abgelehnt");
    } catch (...) {
    }
    return forward(session, info);
}

XrResult XRAPI_CALL DestroyInstance(XrInstance instance) {
    Layer& l = State();
    PFN_xrDestroyInstance forward = l.next.xrDestroyInstance;
    try {
        std::lock_guard<std::mutex> lock(l.mutex);
        if (instance == l.instance) {
            if (!Guard([&] { l.Detach(); })) l.Disable("Zugriffsfehler beim Ende der Instanz");
        }
    } catch (...) {
        l.Disable("Ausnahme beim Ende der Instanz");
    }
    const XrResult result = forward(instance);
    try {
        std::lock_guard<std::mutex> lock(l.mutex);
        if (instance == l.instance) {
            l.RetireCamera();
            l.instance = XR_NULL_HANDLE;
            l.allowed = false;
        }
        l.forwards.erase(instance);
    } catch (...) {
    }
    return result;
}

XrResult XRAPI_CALL GetInstanceProcAddr(XrInstance instance, const char* name, PFN_xrVoidFunction* function) {
    Layer& l = State();
    PFN_xrGetInstanceProcAddr forward = nullptr;
    bool hook = false;
    try {
        std::lock_guard<std::mutex> lock(l.mutex);
        const auto it = l.forwards.find(instance);
        forward = it != l.forwards.end() ? it->second : l.anyForward;
        hook = l.allowed && instance != XR_NULL_HANDLE && instance == l.instance;
    } catch (...) {
    }
    if (!forward) return XR_ERROR_HANDLE_INVALID;
    const XrResult result = forward(instance, name, function);
    if (XR_FAILED(result) || !hook || !name || !function) return result;
    if (std::strcmp(name, "xrCreateSession") == 0) *function = reinterpret_cast<PFN_xrVoidFunction>(CreateSession);
    if (std::strcmp(name, "xrDestroySession") == 0) *function = reinterpret_cast<PFN_xrVoidFunction>(DestroySession);
    if (std::strcmp(name, "xrEndFrame") == 0) *function = reinterpret_cast<PFN_xrVoidFunction>(EndFrame);
    if (std::strcmp(name, "xrDestroyInstance") == 0) *function = reinterpret_cast<PFN_xrVoidFunction>(DestroyInstance);
    return result;
}

XrResult XRAPI_CALL CreateApiLayerInstance(const XrInstanceCreateInfo* info, const XrApiLayerCreateInfo* layerInfo,
                                           XrInstance* instance) {
    if (!info || !layerInfo || !layerInfo->nextInfo || !instance) return XR_ERROR_INITIALIZATION_FAILED;
    Layer& l = State();
    const XrApiLayerNextInfo* chain = layerInfo->nextInfo;
    XrApiLayerCreateInfo forward = *layerInfo;
    forward.nextInfo = chain->next;
    const XrResult result = chain->nextCreateApiLayerInstance(info, &forward, instance);
    if (XR_FAILED(result)) return result;

    try {
        std::lock_guard<std::mutex> lock(l.mutex);
        l.forwards[*instance] = chain->nextGetInstanceProcAddr;
        l.anyForward = chain->nextGetInstanceProcAddr;
        if (l.instance != XR_NULL_HANDLE) {  // gleichzeitig zweite Instanz: unveraendert durchreichen
            Log("Zweite Instanz im Prozess: nicht eingehaengt.");
            return result;
        }
        l.instance = *instance;
        l.next.getInstanceProcAddr = chain->nextGetInstanceProcAddr;
        bool complete = true;
#define MR_RESOLVE(name)                                                                                             \
    if (XR_FAILED(l.next.getInstanceProcAddr(*instance, #name,                                                       \
                                             reinterpret_cast<PFN_xrVoidFunction*>(&l.next.name))) || !l.next.name)  \
        complete = false;
        MR_NEXT(MR_RESOLVE)
#undef MR_RESOLVE
#ifndef MR_LAYER_TEST
        // Im Prozess behalten: OpenVR wird nie heruntergefahren und darf nicht zweimal gestartet werden.
        HMODULE self = nullptr;
        GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
                           reinterpret_cast<LPCWSTR>(&Log), &self);
#endif
        camera::g_report = Log;
        const char* blocked = BlockReason();
        l.allowed = complete && !blocked;
        Log((ExePath().filename().u8string() + std::string(": ") +
             (l.allowed ? "Layer bereit" : blocked ? blocked : "Funktionen fehlen"))
                .c_str());
    } catch (...) {
        l.allowed = false;
    }
    return result;
}
}  // namespace mrlayer

extern "C" XrResult XRAPI_CALL MrNegotiate(const XrNegotiateLoaderInfo* loader, const char* name,
                                           XrNegotiateApiLayerRequest* request) {
    if (!loader || !request || loader->structType != XR_LOADER_INTERFACE_STRUCT_LOADER_INFO ||
        request->structType != XR_LOADER_INTERFACE_STRUCT_API_LAYER_REQUEST ||
        loader->minInterfaceVersion > XR_CURRENT_LOADER_API_LAYER_VERSION ||
        loader->maxInterfaceVersion < XR_CURRENT_LOADER_API_LAYER_VERSION ||
        (name && std::strcmp(name, mrlayer::kLayerName) != 0)) {
        return XR_ERROR_INITIALIZATION_FAILED;
    }
    request->layerInterfaceVersion = XR_CURRENT_LOADER_API_LAYER_VERSION;
    request->layerApiVersion = XR_CURRENT_API_VERSION;
    request->getInstanceProcAddr = mrlayer::GetInstanceProcAddr;
    request->createApiLayerInstance = mrlayer::CreateApiLayerInstance;
    return XR_SUCCESS;
}

#ifndef MR_LAYER_TEST
namespace {
FARPROC WINAPI DelayHook(unsigned event, PDelayLoadInfo info) {
    if (event == dliNotePreLoadLibrary && _stricmp(info->szDll, "openvr_api.dll") == 0) {
        return reinterpret_cast<FARPROC>(mrlayer::Layer::LoadOpenVr());
    }
    return nullptr;
}
}  // namespace
extern "C" const PfnDliHook __pfnDliNotifyHook2 = DelayHook;
#endif
