// PSVR2 Foveated - OpenXR-Front-End als impliziter API-Layer.
// Erkennt die Augen-Swapchains exakt (Projektions-Ebenen in xrEndFrame), liest das Sichtfeld
// aus den Views und schaltet ueber den gemeinsamen Kern VRS fuer D3D11/D3D12 ein.
// Aktiv nur fuer Programme in psvr2_foveated_xr_apps.txt und nie bei erkanntem Anti-Cheat.
#include "core.h"
#include <d3d11.h>
#include <d3d12.h>
#define XR_USE_PLATFORM_WIN32
#define XR_USE_GRAPHICS_API_D3D11
#define XR_USE_GRAPHICS_API_D3D12
#include <openxr/openxr.h>
#include <openxr/openxr_platform.h>
#include <openxr/openxr_loader_negotiation.h>
#include <mutex>
#include <unordered_map>
#include <vector>
#include <string>
#include <fstream>
#include <algorithm>
#include <cmath>

using namespace fov;

static bool g_active = false;          // Whitelist + kein Anti-Cheat
static int  g_api = 0;                 // 11 / 12 laut Session

static PFN_xrGetInstanceProcAddr       next_GetInstanceProcAddr = nullptr;
static PFN_xrCreateSession             next_CreateSession = nullptr;
static PFN_xrCreateSwapchain           next_CreateSwapchain = nullptr;
static PFN_xrDestroySwapchain          next_DestroySwapchain = nullptr;
static PFN_xrEnumerateSwapchainImages  next_EnumerateSwapchainImages = nullptr;
static PFN_xrEndFrame                  next_EndFrame = nullptr;

struct SwapInfo { uint32_t w = 0, h = 0, array = 1; std::vector<void*> images; };
static std::mutex g_mx;
static std::unordered_map<XrSwapchain, SwapInfo> g_swaps;

static std::wstring Lower(std::wstring s) { std::transform(s.begin(), s.end(), s.begin(), ::towlower); return s; }

static bool CheckWhitelist() {
    wchar_t exe[MAX_PATH]; GetModuleFileNameW(nullptr, exe, MAX_PATH);
    std::wstring path = exe, name = Lower(path.substr(path.find_last_of(L"\\/") + 1));
    std::wstring dir = path.substr(0, path.find_last_of(L"\\/") + 1);
    // Anti-Cheat im Spielordner oder bis zu drei Ordner darueber -> niemals aktiv werden (Liste wie in der App)
    std::wstring d = dir;
    for (int up = 0; up < 4 && d.size() > 3; up++) {
        for (const wchar_t* ac : {L"EasyAntiCheat", L"BattlEye", L"BEService", L"EAAntiCheat", L"vgc", L"xigncode", L"nProtect", L"GameGuard"}) {
            WIN32_FIND_DATAW fd;
            HANDLE h = FindFirstFileW((d + ac + L"*").c_str(), &fd);
            if (h != INVALID_HANDLE_VALUE) { FindClose(h); Log("%ls: Anti-Cheat gefunden - Layer bleibt inaktiv.", name.c_str()); return false; }
        }
        d.pop_back();
        d.erase(d.find_last_of(L"\\/") + 1);
    }
    std::wifstream f(g_dir + L"psvr2_foveated_xr_apps.txt");
    std::wstring line;
    while (std::getline(f, line)) {
        line.erase(0, line.find_first_not_of(L" \t\r\n"));
        line.erase(line.find_last_not_of(L" \t\r\n") + 1);
        if (!line.empty() && line[0] != L'#' && Lower(line) == name) { Log("%ls: in der Freigabeliste - Layer aktiv.", name.c_str()); return true; }
    }
    Log("%ls: nicht in psvr2_foveated_xr_apps.txt - Layer reicht nur durch.", name.c_str());
    return false;
}

// ------------------------------------------------------------------ Hooks
static XrResult XRAPI_CALL Layer_CreateSession(XrInstance inst, const XrSessionCreateInfo* ci, XrSession* s) {
    XrResult r = next_CreateSession(inst, ci, s);
    if (XR_FAILED(r) || !g_active) return r;
    void* dev = nullptr;
    for (auto* b = (const XrBaseInStructure*)ci->next; b; b = b->next) {
        if (b->type == XR_TYPE_GRAPHICS_BINDING_D3D11_KHR) { g_api = 11; dev = ((const XrGraphicsBindingD3D11KHR*)b)->device; }
        if (b->type == XR_TYPE_GRAPHICS_BINDING_D3D12_KHR) { g_api = 12; dev = ((const XrGraphicsBindingD3D12KHR*)b)->device; }
    }
    Log("xrCreateSession: Grafik-API %s", g_api == 11 ? "D3D11" : g_api == 12 ? "D3D12" : "nicht unterstuetzt");
    if (g_api) Start(g_api);
    // Laufzeit hat das Geraet jetzt eingerichtet (z.B. Multithread-Schutz) -> genau diese Implementierung einhaken
    if (g_api == 11 && dev) HookAppDevice11(dev);
    if (g_api == 12 && dev) HookAppDevice12(dev);
    return r;
}

static XrResult XRAPI_CALL Layer_CreateSwapchain(XrSession s, const XrSwapchainCreateInfo* ci, XrSwapchain* sc) {
    XrResult r = next_CreateSwapchain(s, ci, sc);
    if (XR_SUCCEEDED(r) && g_active && (ci->usageFlags & XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT)) {
        std::lock_guard<std::mutex> lk(g_mx);
        auto& i = g_swaps[*sc]; i.w = ci->width; i.h = ci->height; i.array = ci->arraySize;
    }
    return r;
}

static XrResult XRAPI_CALL Layer_DestroySwapchain(XrSwapchain sc) {
    {
        std::lock_guard<std::mutex> lk(g_mx);
        auto it = g_swaps.find(sc);
        if (it != g_swaps.end()) { for (void* img : it->second.images) ForgetEyeResource(img); g_swaps.erase(it); }
    }
    return next_DestroySwapchain(sc);
}

static XrResult XRAPI_CALL Layer_EnumerateSwapchainImages(XrSwapchain sc, uint32_t cap, uint32_t* count, XrSwapchainImageBaseHeader* imgs) {
    XrResult r = next_EnumerateSwapchainImages(sc, cap, count, imgs);
    if (XR_FAILED(r) || !g_active || !imgs || !cap) return r;
    std::lock_guard<std::mutex> lk(g_mx);
    auto it = g_swaps.find(sc);
    if (it == g_swaps.end()) return r;
    it->second.images.clear();
    for (uint32_t i = 0; i < *count; i++) {
        if (imgs->type == XR_TYPE_SWAPCHAIN_IMAGE_D3D11_KHR) it->second.images.push_back(((XrSwapchainImageD3D11KHR*)imgs)[i].texture);
        else if (imgs->type == XR_TYPE_SWAPCHAIN_IMAGE_D3D12_KHR) it->second.images.push_back(((XrSwapchainImageD3D12KHR*)imgs)[i].texture);
    }
    return r;
}

static XrResult XRAPI_CALL Layer_EndFrame(XrSession s, const XrFrameEndInfo* fe) {
    if (g_active && fe) {
        for (uint32_t li = 0; li < fe->layerCount; li++) {
            const XrCompositionLayerBaseHeader* L = fe->layers[li];
            if (!L || L->type != XR_TYPE_COMPOSITION_LAYER_PROJECTION) continue;
            const auto* P = (const XrCompositionLayerProjection*)L;
            if (P->viewCount < 2) continue;
            const XrCompositionLayerProjectionView& v0 = P->views[0];
            const XrCompositionLayerProjectionView& v1 = P->views[1];
            for (int e = 0; e < 2; e++) {
                const XrFovf& f = P->views[e].fov;
                Proj p; p.l = std::tan(f.angleLeft); p.r = std::tan(f.angleRight);
                p.t = -std::tan(f.angleUp); p.b = -std::tan(f.angleDown);
                SetProjection(e, p);
            }
            std::lock_guard<std::mutex> lk(g_mx);
            auto reg = [](const SwapInfo& si, Layout l) { for (void* img : si.images) RegisterEyeResource(img, l); };
            if (v0.subImage.swapchain != v1.subImage.swapchain) {
                auto a = g_swaps.find(v0.subImage.swapchain), b = g_swaps.find(v1.subImage.swapchain);
                if (a != g_swaps.end()) reg(a->second, Layout::LeftEye);
                if (b != g_swaps.end()) reg(b->second, Layout::RightEye);
            } else {
                auto a = g_swaps.find(v0.subImage.swapchain);
                if (a != g_swaps.end()) {
                    bool arr = v0.subImage.imageArrayIndex != v1.subImage.imageArrayIndex;
                    reg(a->second, arr ? Layout::Array : Layout::SideBySide);
                }
            }
        }
    }
    return next_EndFrame(s, fe);
}

static XrResult XRAPI_CALL Layer_GetInstanceProcAddr(XrInstance inst, const char* name, PFN_xrVoidFunction* fn) {
    XrResult r = next_GetInstanceProcAddr(inst, name, fn);
    if (XR_FAILED(r) || !g_active) return r;
    std::string n = name;
    if (n == "xrCreateSession")              { next_CreateSession = (PFN_xrCreateSession)*fn; *fn = (PFN_xrVoidFunction)Layer_CreateSession; }
    else if (n == "xrCreateSwapchain")       { next_CreateSwapchain = (PFN_xrCreateSwapchain)*fn; *fn = (PFN_xrVoidFunction)Layer_CreateSwapchain; }
    else if (n == "xrDestroySwapchain")      { next_DestroySwapchain = (PFN_xrDestroySwapchain)*fn; *fn = (PFN_xrVoidFunction)Layer_DestroySwapchain; }
    else if (n == "xrEnumerateSwapchainImages") { next_EnumerateSwapchainImages = (PFN_xrEnumerateSwapchainImages)*fn; *fn = (PFN_xrVoidFunction)Layer_EnumerateSwapchainImages; }
    else if (n == "xrEndFrame")              { next_EndFrame = (PFN_xrEndFrame)*fn; *fn = (PFN_xrVoidFunction)Layer_EndFrame; }
    return r;
}

static XrResult XRAPI_CALL Layer_CreateApiLayerInstance(const XrInstanceCreateInfo* info, const XrApiLayerCreateInfo* li, XrInstance* inst) {
    if (!li || !li->nextInfo) return XR_ERROR_INITIALIZATION_FAILED;
    next_GetInstanceProcAddr = li->nextInfo->nextGetInstanceProcAddr;
    XrApiLayerCreateInfo chained = *li;
    chained.nextInfo = li->nextInfo->next;
    XrResult r = li->nextInfo->nextCreateApiLayerInstance(info, &chained, inst);
    if (XR_FAILED(r)) return r;
    g_active = g_cfg.enabled && CheckWhitelist();
    if (g_active) {
        // Funktionszeiger vorab holen, falls die App sie nicht ueber xrGetInstanceProcAddr anfordert
        PFN_xrVoidFunction f;
        if (XR_SUCCEEDED(next_GetInstanceProcAddr(*inst, "xrCreateSession", &f))) next_CreateSession = (PFN_xrCreateSession)f;
        if (XR_SUCCEEDED(next_GetInstanceProcAddr(*inst, "xrCreateSwapchain", &f))) next_CreateSwapchain = (PFN_xrCreateSwapchain)f;
        if (XR_SUCCEEDED(next_GetInstanceProcAddr(*inst, "xrDestroySwapchain", &f))) next_DestroySwapchain = (PFN_xrDestroySwapchain)f;
        if (XR_SUCCEEDED(next_GetInstanceProcAddr(*inst, "xrEnumerateSwapchainImages", &f))) next_EnumerateSwapchainImages = (PFN_xrEnumerateSwapchainImages)f;
        if (XR_SUCCEEDED(next_GetInstanceProcAddr(*inst, "xrEndFrame", &f))) next_EndFrame = (PFN_xrEndFrame)f;
    }
    return r;
}

extern "C" __declspec(dllexport) XrResult XRAPI_CALL xrNegotiateLoaderApiLayerInterface(const XrNegotiateLoaderInfo* li, const char* name,
                                                                                         XrNegotiateApiLayerRequest* req) {
    if (!li || !req || li->structType != XR_LOADER_INTERFACE_STRUCT_LOADER_INFO ||
        req->structType != XR_LOADER_INTERFACE_STRUCT_API_LAYER_REQUEST ||
        li->minInterfaceVersion > XR_CURRENT_LOADER_API_LAYER_VERSION || li->maxInterfaceVersion < XR_CURRENT_LOADER_API_LAYER_VERSION)
        return XR_ERROR_INITIALIZATION_FAILED;
    req->layerInterfaceVersion = XR_CURRENT_LOADER_API_LAYER_VERSION;
    req->layerApiVersion = XR_CURRENT_API_VERSION;
    req->getInstanceProcAddr = Layer_GetInstanceProcAddr;
    req->createApiLayerInstance = Layer_CreateApiLayerInstance;
    return XR_SUCCESS;
}

BOOL WINAPI DllMain(HINSTANCE h, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(h);
        wchar_t p[MAX_PATH]; GetModuleFileNameW(h, p, MAX_PATH);
        std::wstring dir = p; dir = dir.substr(0, dir.find_last_of(L"\\/") + 1);
        LoadConfig(dir);
    }
    return TRUE;
}
