// PSVR2 Foveated - Kern: Blickdaten, Augenbild-Erkennung, Variable Rate Shading fuer D3D11 (NVAPI)
// und D3D12 (natives VRS Tier 2). Wird vom OpenVR-Proxy und vom OpenXR-Layer verwendet.
#include "core.h"
#include <d3d11_4.h>
#include <d3d12.h>
#include <atomic>
#include <mutex>
#include <shared_mutex>
#include <thread>
#include <unordered_map>
#include <unordered_set>
#include <vector>
#include <cstdio>
#include <cmath>
#include <cstdarg>

#include "nvapi.h"
#include "hmd2_gaze.h"
#include "MinHook.h"

extern "C" const int g_idxOMSetRenderTargets;
extern "C" const int g_idxRSSetViewports;
extern "C" const int g_idx12CreateRenderTargetView;
extern "C" const int g_idx12OMSetRenderTargets;

namespace fov {

Config g_cfg;
std::wstring g_dir;
static FILE* g_log = nullptr;
static std::mutex g_logMx;

void Log(const char* fmt, ...) {
    if (!g_cfg.log) return;
    std::lock_guard<std::mutex> lk(g_logMx);
    if (!g_log) { _wfopen_s(&g_log, (g_dir + L"psvr2_foveated.log").c_str(), L"w"); if (!g_log) return; }
    SYSTEMTIME t; GetLocalTime(&t);
    fprintf(g_log, "%02d:%02d:%02d.%03d ", t.wHour, t.wMinute, t.wSecond, t.wMilliseconds);
    va_list a; va_start(a, fmt); vfprintf(g_log, fmt, a); va_end(a);
    fputc('\n', g_log); fflush(g_log);
}

static float IniF(const wchar_t* k, float d, const std::wstring& f) {
    wchar_t b[64]; GetPrivateProfileStringW(L"foveated", k, L"", b, 64, f.c_str());
    return b[0] ? (float)_wtof(b) : d;
}
static int IniI(const wchar_t* k, int d, const std::wstring& f) { return (int)GetPrivateProfileIntW(L"foveated", k, d, f.c_str()); }

void LoadConfig(const std::wstring& dir) {
    g_dir = dir;
    std::wstring f = dir + L"psvr2_foveated.ini";
    g_cfg.enabled     = IniI(L"enabled", 1, f) != 0;
    g_cfg.useGaze     = IniI(L"useGaze", 1, f) != 0;
    g_cfg.innerRadius = IniF(L"innerRadius", 0.30f, f);
    g_cfg.midRadius   = IniF(L"midRadius", 0.55f, f);
    g_cfg.outer4x4    = IniI(L"outer4x4", 1, f) != 0;
    g_cfg.flipX       = IniI(L"flipX", 0, f) != 0;
    g_cfg.flipY       = IniI(L"flipY", 0, f) != 0;
    g_cfg.tolerance   = IniF(L"tolerance", 0.03f, f);
    g_cfg.eyeWidth    = IniI(L"eyeWidth", 0, f);
    g_cfg.eyeHeight   = IniI(L"eyeHeight", 0, f);
    g_cfg.log         = IniI(L"log", 1, f) != 0;
}

// ------------------------------------------------------------------ Geometrie / Augen
static Proj g_proj[2];
static std::mutex g_projMx;
static uint32_t g_recW = 0, g_recH = 0;

void SetProjection(int eye, const Proj& p) { std::lock_guard<std::mutex> lk(g_projMx); g_proj[eye & 1] = p; }
void SetRecommendedSize(uint32_t w, uint32_t h) { g_recW = w; g_recH = h; }

static std::shared_mutex g_eyeMx;
static std::unordered_map<void*, Layout> g_eyeRes;        // exakt bekannt (OpenXR)
static std::unordered_map<void*, int> g_orderEye;         // OpenVR: Reihenfolge des ersten Auftretens
static std::atomic<bool> g_haveExact{false};
static std::atomic<uint64_t> g_eyeBinds{0};
static std::atomic<uint64_t> g_calls11{0}, g_calls12{0};
uint64_t EyeBinds() { return g_eyeBinds; }

void RegisterEyeResource(void* r, Layout l) {
    std::unique_lock<std::shared_mutex> lk(g_eyeMx);
    auto it = g_eyeRes.find(r);
    if (it == g_eyeRes.end() || it->second != l) { g_eyeRes[r] = l; Log("Augenbild registriert %p Layout %d", r, (int)l); }
    g_haveExact = true;
}
void ForgetEyeResource(void* r) { std::unique_lock<std::shared_mutex> lk(g_eyeMx); g_eyeRes.erase(r); }

// Liefert true, wenn die Textur ein Augenbild ist, und ihr Layout.
static bool ClassifyEye(void* res, UINT w, UINT h, Layout& out) {
    if (g_haveExact) {
        std::shared_lock<std::shared_mutex> lk(g_eyeMx);
        auto it = g_eyeRes.find(res);
        if (it == g_eyeRes.end()) {
            static std::atomic<int> misses{0};
            if (misses++ < 8) Log("Diagnose: Renderziel %p (%ux%u) ist keine registrierte Augen-Swapchain", res, w, h);
            return false;
        }
        out = it->second; return true;
    }
    UINT ew = g_cfg.eyeWidth ? g_cfg.eyeWidth : g_recW, eh = g_cfg.eyeHeight ? g_cfg.eyeHeight : g_recH;
    if (!ew || !eh || !h) return false;
    auto near_ = [](float a, float b, float tol) { return std::fabs(a - b) <= b * tol; };
    float aspect = (float)ew / eh, a = (float)w / h, tol = g_cfg.tolerance;
    bool single = (near_((float)h, (float)eh, tol) && near_((float)w, (float)ew, tol)) || (h >= eh * 0.5f && near_(a, aspect, tol));
    bool sbs = (near_((float)h, (float)eh, tol) && near_((float)w, 2.0f * ew, tol)) || (h >= eh * 0.5f && near_(a, 2 * aspect, tol));
    if (sbs) { out = Layout::SideBySide; return true; }
    if (!single) return false;
    // OpenVR: Auge nach Reihenfolge des ersten Auftretens (1. Textur = links, 2. = rechts)
    std::unique_lock<std::shared_mutex> lk(g_eyeMx);
    auto it = g_orderEye.find(res);
    if (it == g_orderEye.end()) {
        int e = (int)g_orderEye.size() % 2;
        it = g_orderEye.emplace(res, e).first;
        Log("Augen-Renderziel %ux%u (%p) -> %s Auge", w, h, res, e == 0 ? "linkes" : "rechtes");
    }
    out = it->second == 0 ? Layout::LeftEye : Layout::RightEye;
    return true;
}

// ------------------------------------------------------------------ Blickdaten
struct Gaze { float u = -1, v = -1; };   // -1 = ungueltig -> Bildmitte (Blick geradeaus)
static std::mutex g_gazeMx;
static Gaze g_gaze[2];
static std::atomic<bool> g_gazeRun{false};

static void DirToUV(float tx, float ty, const Proj& p, float& u, float& v) {
    u = (tx - p.l) / (p.r - p.l);
    v = (-ty - p.t) / (p.b - p.t);
    u = u < 0 ? 0 : (u > 1 ? 1 : u);
    v = v < 0 ? 0 : (v > 1 ? 1 : v);
}

static void CurrentUV(int eye, float& u, float& v) {
    Gaze g; Proj p;
    { std::lock_guard<std::mutex> lk(g_gazeMx); g = g_gaze[eye]; }
    { std::lock_guard<std::mutex> lk(g_projMx); p = g_proj[eye]; }
    if (!g_cfg.useGaze || g.u < 0) DirToUV(0, 0, p, u, v);   // geradeaus
    else { u = g.u; v = g.v; }
}

typedef int  (*PFN_tk_init)();
typedef void (*PFN_tk_deinit)();
typedef bool (*PFN_tk_gaze)(hmd2_gaze_status_t*, uint32_t);

static void GazeThread() {
    const std::wstring rel = L"\\steamapps\\common\\PlayStation VR2 App\\SteamVR_Plug-In\\bin\\win64\\psvr2_toolkit_capi.dll";
    HMODULE tk = nullptr;
    wchar_t reg[MAX_PATH]; DWORD size = sizeof(reg);
    if (RegGetValueW(HKEY_CURRENT_USER, L"Software\\Valve\\Steam", L"SteamPath", RRF_RT_REG_SZ, nullptr, reg, &size) == ERROR_SUCCESS) {
        std::wstring path = reg + rel;
        for (auto& ch : path) if (ch == L'/') ch = L'\\';
        tk = LoadLibraryExW(path.c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
    }
    if (!tk) tk = LoadLibraryExW((L"C:\\Program Files (x86)\\Steam" + rel).c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
    if (!tk) { Log("PSVR2 Toolkit nicht gefunden - festes Foveated Rendering."); return; }
    auto init = (PFN_tk_init)GetProcAddress(tk, "psvr2_toolkit_init");
    auto deinit = (PFN_tk_deinit)GetProcAddress(tk, "psvr2_toolkit_deinit");
    auto gaze = (PFN_tk_gaze)GetProcAddress(tk, "psvr2_toolkit_gaze_status");
    if (!init || !gaze || init() != 0) { Log("PSVR2 Toolkit: Initialisierung fehlgeschlagen - festes Foveated Rendering."); return; }
    Log("PSVR2 Toolkit verbunden - Blickdaten aktiv.");
    hmd2_gaze_status_t s{};
    ULONGLONG lastValid = 0, lastLog = 0;
    while (g_gazeRun) {
        bool got = gaze(&s, 50);
        if (!got) Sleep(10);   // ohne Daten trotzdem weiter, damit der alte Blickpunkt verfaellt
        const auto& w = s.wearable;
        ULONGLONG now = GetTickCount64();
        bool ok = got && w.is_gaze_dir_combined_valid == HMD2_GAZE_BOOL_TRUE;
        if (ok) {
            Gaze g[2];
            for (int e = 0; e < 2; e++) {
                const hmd2_gaze_wearable_eye_t& eye = e == 0 ? w.left : w.right;
                const hmd2_gaze_vec3_t& d = eye.is_gaze_dir_valid == HMD2_GAZE_BOOL_TRUE ? eye.gaze_dir_norm : w.gaze_dir_combined_norm;
                float z = std::fabs(d.z) < 1e-4f ? 1e-4f : std::fabs(d.z);
                // PSVR2: x nach LINKS (per Blick-Test gemessen) -> fuer OpenVR/OpenXR spiegeln
                float tx = -d.x / z, ty = d.y / z;
                if (g_cfg.flipX) tx = -tx;
                if (g_cfg.flipY) ty = -ty;
                Proj p; { std::lock_guard<std::mutex> lk(g_projMx); p = g_proj[e]; }
                DirToUV(tx, ty, p, g[e].u, g[e].v);
            }
            std::lock_guard<std::mutex> lk(g_gazeMx);
            g_gaze[0] = g[0]; g_gaze[1] = g[1];
            lastValid = now;
        } else if (now - lastValid > 250) {
            std::lock_guard<std::mutex> lk(g_gazeMx);
            g_gaze[0] = g_gaze[1] = Gaze{};
        }
        if (now - lastLog > 5000) {
            lastLog = now;
            float u, v; CurrentUV(0, u, v);
            Log("Blick: gueltig=%d dir=(%.3f %.3f %.3f) -> links u=%.2f v=%.2f | Augenbilder bisher %llu | Aufrufe D3D11 %llu D3D12 %llu",
                ok ? 1 : 0, w.gaze_dir_combined_norm.x, w.gaze_dir_combined_norm.y, w.gaze_dir_combined_norm.z, u, v,
                (unsigned long long)g_eyeBinds.load(), (unsigned long long)g_calls11.load(), (unsigned long long)g_calls12.load());
        }
    }
    if (deinit) deinit();
}

// ------------------------------------------------------------------ Muster (gemeinsam)
// Wert je Kachel: 0 = volle Rate, 1 = 2x2, 2 = 4x4 (D3D11-Tabelle) bzw. D3D12-Rate-Werte.
static void BuildPattern(std::vector<uint8_t>& px, UINT tw, UINT th, UINT rowPitch, Layout layout,
                         const uint8_t rates[3]) {
    px.assign((size_t)rowPitch * th, rates[0]);
    float uv[2][2];
    CurrentUV(0, uv[0][0], uv[0][1]);
    CurrentUV(1, uv[1][0], uv[1][1]);
    float halfH = th * 0.5f;
    float r0 = g_cfg.innerRadius * halfH, r1 = g_cfg.midRadius * halfH;
    bool sbs = layout == Layout::SideBySide;
    UINT eyeW = sbs ? tw / 2 : tw;
    for (UINT y = 0; y < th; y++)
        for (UINT x = 0; x < tw; x++) {
            int e = sbs ? (x >= eyeW ? 1 : 0) : (layout == Layout::RightEye ? 1 : 0);
            float cx = uv[e][0] * eyeW + (sbs && e == 1 ? eyeW : 0);
            float cy = uv[e][1] * th;
            float dx = x + 0.5f - cx, dy = y + 0.5f - cy;
            float d = std::sqrt(dx * dx + dy * dy);
            px[(size_t)y * rowPitch + x] = d < r0 ? rates[0] : (d < r1 ? rates[1] : (g_cfg.outer4x4 ? rates[2] : rates[1]));
        }
}

static uint64_t PatternKey(Layout layout) {
    // Muster nur neu erzeugen, wenn sich der Blick um mehr als ~1 % bewegt hat
    float a, b, c, d; CurrentUV(0, a, b); CurrentUV(1, c, d);
    auto q = [](float f) { return (uint64_t)(f * 100.0f) & 0x7F; };
    return (q(a) << 0) | (q(b) << 7) | (q(c) << 14) | (q(d) << 21) | ((uint64_t)layout << 28);
}

// ============================================================================ D3D11 (NVAPI)
static bool g_nvOk = false;
struct SrTex11 { ID3D11Texture2D* tex = nullptr; ID3D11NvShadingRateResourceView* srrv = nullptr; UINT w = 0, h = 0; uint64_t key = ~0ull; };
static std::unordered_map<uint64_t, SrTex11> g_sr11;
static std::mutex g_sr11Mx;

static SrTex11* GetSr11(ID3D11Device* dev, UINT rtW, UINT rtH, Layout l) {
    uint64_t k = ((uint64_t)(uintptr_t)dev << 20) ^ ((uint64_t)rtW << 34) ^ ((uint64_t)rtH << 4) ^ (uint64_t)l;
    std::lock_guard<std::mutex> lk(g_sr11Mx);
    auto it = g_sr11.find(k);
    if (it != g_sr11.end()) return it->second.srrv ? &it->second : nullptr;
    SrTex11 s; s.w = (rtW + 15) / 16; s.h = (rtH + 15) / 16;
    D3D11_TEXTURE2D_DESC td{}; td.Width = s.w; td.Height = s.h; td.MipLevels = 1; td.ArraySize = 1;
    td.Format = DXGI_FORMAT_R8_UINT; td.SampleDesc.Count = 1; td.Usage = D3D11_USAGE_DEFAULT; td.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    if (SUCCEEDED(dev->CreateTexture2D(&td, nullptr, &s.tex))) {
        NV_D3D11_SHADING_RATE_RESOURCE_VIEW_DESC vd{}; vd.version = NV_D3D11_SHADING_RATE_RESOURCE_VIEW_DESC_VER;
        vd.Format = DXGI_FORMAT_R8_UINT; vd.ViewDimension = NV_SRRV_DIMENSION_TEXTURE2D; vd.Texture2D.MipSlice = 0;
        NvAPI_Status st = NvAPI_D3D11_CreateShadingRateResourceView(dev, s.tex, &vd, &s.srrv);
        Log("[D3D11] Shading-Rate-Textur %ux%u fuer %ux%u (Layout %d): NvAPI=%d", s.w, s.h, rtW, rtH, (int)l, (int)st);
        if (st != NVAPI_OK) s.srrv = nullptr;
    }
    auto& ref = g_sr11[k] = s;
    return ref.srrv ? &ref : nullptr;
}

typedef void (STDMETHODCALLTYPE* PFN_OMSetRT11)(ID3D11DeviceContext*, UINT, ID3D11RenderTargetView* const*, ID3D11DepthStencilView*);
typedef void (STDMETHODCALLTYPE* PFN_RSSetVP11)(ID3D11DeviceContext*, UINT, const D3D11_VIEWPORT*);
static thread_local bool t_in11 = false;
static thread_local SrTex11* t_active11 = nullptr;
static thread_local bool t_vrs11 = false;
static std::unordered_set<uint64_t> g_seen11;

static void SetVrs11(ID3D11DeviceContext* ctx, UINT n, bool on) {
    NV_D3D11_VIEWPORT_SHADING_RATE_DESC_V1 vps[D3D11_VIEWPORT_AND_SCISSORRECT_OBJECT_COUNT_PER_PIPELINE] = {};
    NV_D3D11_VIEWPORTS_SHADING_RATE_DESC desc{}; desc.version = NV_D3D11_VIEWPORTS_SHADING_RATE_DESC_VER;
    desc.numViewports = on ? (n ? n : 1) : 0;
    desc.pViewports = vps;
    for (UINT i = 0; i < desc.numViewports; i++) {
        vps[i].enableVariablePixelShadingRate = true;
        for (int j = 0; j < NV_MAX_PIXEL_SHADING_RATES; j++) vps[i].shadingRateTable[j] = NV_PIXEL_X1_PER_RASTER_PIXEL;
        vps[i].shadingRateTable[1] = NV_PIXEL_X1_PER_2X2_RASTER_PIXELS;
        vps[i].shadingRateTable[2] = NV_PIXEL_X1_PER_4X4_RASTER_PIXELS;
    }
    NvAPI_D3D11_RSSetViewportsPixelShadingRates(ctx, &desc);
    t_vrs11 = on;
}

// ------------------------------------------------------------------ Mehrfach-Hooks
// DirectX nutzt je nach Geraetezustand (z.B. Multithread-Schutz) verschiedene Implementierungen
// derselben Methode. Jede Variante bekommt eine eigene Einsprungfunktion (Slot) mit eigener
// Ruecksprungadresse - so wird nie das falsche Original aufgerufen.
static const int kSlots = 4;
struct SlotSet { void* target[kSlots] = {}; void* orig[kSlots] = {}; int used = 0; std::mutex mx; };

static bool AddSlotHook(SlotSet& s, void* target, void* const* detours, const char* what) {
    std::lock_guard<std::mutex> lk(s.mx);
    for (int i = 0; i < s.used; i++) if (s.target[i] == target) return false;
    if (s.used >= kSlots) { Log("%s: keine freien Slots mehr fuer %p", what, target); return false; }
    int i = s.used;
    MH_STATUS st = MH_CreateHook(target, detours[i], &s.orig[i]);
    if (st != MH_OK) { Log("%s: MinHook-Fehler %d fuer %p", what, (int)st, target); return false; }
    s.target[i] = target; s.used++;
    st = MH_EnableHook(target);
    Log("%s: Variante %d eingehakt (%p) -> %d", what, i, target, (int)st);
    return true;
}

static SlotSet g_s11OM, g_s11VP, g_s12OM, g_s12RTV;
static void After11OM(ID3D11DeviceContext* ctx, UINT n, ID3D11RenderTargetView* const* rtvs);
static void After11VP(ID3D11DeviceContext* ctx, UINT n);

template <int I> static void STDMETHODCALLTYPE Det11OM(ID3D11DeviceContext* c, UINT n, ID3D11RenderTargetView* const* r, ID3D11DepthStencilView* d) {
    ((PFN_OMSetRT11)g_s11OM.orig[I])(c, n, r, d); After11OM(c, n, r);
}
template <int I> static void STDMETHODCALLTYPE Det11VP(ID3D11DeviceContext* c, UINT n, const D3D11_VIEWPORT* v) {
    ((PFN_RSSetVP11)g_s11VP.orig[I])(c, n, v); After11VP(c, n);
}
static void* const kDet11OM[kSlots] = {(void*)&Det11OM<0>, (void*)&Det11OM<1>, (void*)&Det11OM<2>, (void*)&Det11OM<3>};
static void* const kDet11VP[kSlots] = {(void*)&Det11VP<0>, (void*)&Det11VP<1>, (void*)&Det11VP<2>, (void*)&Det11VP<3>};

static void HookContext11(ID3D11DeviceContext* ctx, const char* why) {
    void** vt = *(void***)ctx;
    AddSlotHook(g_s11OM, vt[g_idxOMSetRenderTargets], kDet11OM, why);
    AddSlotHook(g_s11VP, vt[g_idxRSSetViewports], kDet11VP, why);
}

static void After11OM(ID3D11DeviceContext* ctx, UINT n, ID3D11RenderTargetView* const* rtvs) {
    g_calls11++;
    if (t_in11 || !g_cfg.enabled || !g_nvOk) return;
    t_in11 = true;
    SrTex11* active = nullptr; Layout layout = Layout::LeftEye;
    if (n >= 1 && rtvs && rtvs[0]) {
        ID3D11Resource* res = nullptr; rtvs[0]->GetResource(&res);
        ID3D11Texture2D* tex = nullptr;
        if (res && SUCCEEDED(res->QueryInterface(__uuidof(ID3D11Texture2D), (void**)&tex))) {
            D3D11_TEXTURE2D_DESC d; tex->GetDesc(&d);
            if (ClassifyEye(res, d.Width, d.Height, layout)) {
                ID3D11Device* dev = nullptr; ctx->GetDevice(&dev);
                active = GetSr11(dev, d.Width, d.Height, layout);
                if (dev) dev->Release();
                g_eyeBinds++;
            } else if (g_cfg.log && d.Width >= 1024) {
                uint64_t k = ((uint64_t)d.Width << 32) | d.Height;
                std::lock_guard<std::mutex> lk(g_sr11Mx);
                if (g_seen11.insert(k).second) Log("[D3D11] Renderziel %ux%u (kein Augenbild, ignoriert)", d.Width, d.Height);
            }
            tex->Release();
        }
        if (res) res->Release();
    }
    if (active) {
        uint64_t key = PatternKey(layout);
        if (key != active->key) {
            static const uint8_t rates[3] = {0, 1, 2};
            std::vector<uint8_t> px; BuildPattern(px, active->w, active->h, active->w, layout, rates);
            ctx->UpdateSubresource(active->tex, 0, nullptr, px.data(), active->w, 0);
            active->key = key;
        }
        NvAPI_D3D11_RSSetShadingRateResourceView(ctx, active->srrv);
        SetVrs11(ctx, 1, true);
    } else if (t_vrs11) {
        SetVrs11(ctx, 0, false);
    }
    t_active11 = active;
    t_in11 = false;
}

static void After11VP(ID3D11DeviceContext* ctx, UINT n) {
    if (t_in11 || !t_active11 || !g_nvOk) return;
    t_in11 = true;
    SetVrs11(ctx, n, true);
    t_in11 = false;
}

static void InstallD3D11() {
    g_nvOk = NvAPI_Initialize() == NVAPI_OK;
    if (!g_nvOk) { Log("[D3D11] NVAPI nicht verfuegbar (keine NVIDIA-GPU?) - D3D11-Pfad inaktiv."); return; }
    ID3D11Device* dev = nullptr; ID3D11DeviceContext* ctx = nullptr;
    HRESULT hr = D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0, nullptr, 0, D3D11_SDK_VERSION, &dev, nullptr, &ctx);
    if (FAILED(hr)) { Log("[D3D11] Hilfsgeraet fehlgeschlagen (0x%08X).", hr); return; }
    Log("[D3D11] Methoden-Indizes OMSetRenderTargets=%d, RSSetViewports=%d", g_idxOMSetRenderTargets, g_idxRSSetViewports);
    HookContext11(ctx, "[D3D11] Standard");
    // Variante mit Multithread-Schutz (setzen u.a. Laufzeiten/Spiele, die aus mehreren Threads rendern)
    ID3D11Multithread* mt = nullptr;
    if (SUCCEEDED(ctx->QueryInterface(__uuidof(ID3D11Multithread), (void**)&mt))) {
        mt->SetMultithreadProtected(TRUE);
        HookContext11(ctx, "[D3D11] Multithread");
        mt->Release();
    }
    ctx->Release(); dev->Release();
}

// Vom OpenXR-Layer: das echte Geraet der Anwendung einhaken (nach Sitzungsstart)
void HookAppDevice11(void* device) {
    if (!g_nvOk) return;
    ID3D11Device* dev = (ID3D11Device*)device; ID3D11DeviceContext* ctx = nullptr;
    dev->GetImmediateContext(&ctx);
    if (ctx) { HookContext11(ctx, "[D3D11] Anwendungsgeraet"); ctx->Release(); }
}

// ============================================================================ D3D12 (VRS Tier 2)
struct RtvInfo { ID3D12Resource* res; UINT w, h; };
static std::shared_mutex g_rtvMx;
static std::unordered_map<SIZE_T, RtvInfo> g_rtv;          // RTV-Deskriptor -> Ressource

struct Dev12 { bool ok = false; UINT tile = 16; bool rates4x4 = false; };
static std::mutex g_dev12Mx;
static std::unordered_map<ID3D12Device*, Dev12> g_dev12;

struct SrImg12 {
    ID3D12Resource* img = nullptr;
    ID3D12Resource* upload[4] = {};
    void* mapped[4] = {};
    UINT w = 0, h = 0, rowPitch = 0, ring = 0;
    uint64_t key = ~0ull;
    D3D12_PLACED_SUBRESOURCE_FOOTPRINT fp{};
};
static std::mutex g_sr12Mx;
static std::unordered_map<uint64_t, SrImg12> g_sr12;
static std::mutex g_list12Mx;
static std::unordered_set<void*> g_list12On;               // Befehlslisten mit aktivem VRS
static std::unordered_set<uint64_t> g_seen12;

typedef void (STDMETHODCALLTYPE* PFN_CreateRTV12)(ID3D12Device*, ID3D12Resource*, const D3D12_RENDER_TARGET_VIEW_DESC*, D3D12_CPU_DESCRIPTOR_HANDLE);
typedef void (STDMETHODCALLTYPE* PFN_OMSetRT12)(ID3D12GraphicsCommandList*, UINT, const D3D12_CPU_DESCRIPTOR_HANDLE*, BOOL, const D3D12_CPU_DESCRIPTOR_HANDLE*);
static thread_local bool t_in12 = false;
static void After12RTV(ID3D12Resource* res, D3D12_CPU_DESCRIPTOR_HANDLE h);
static void After12OM(ID3D12GraphicsCommandList* cl, UINT n, const D3D12_CPU_DESCRIPTOR_HANDLE* rts);

template <int I> static void STDMETHODCALLTYPE Det12RTV(ID3D12Device* d, ID3D12Resource* r, const D3D12_RENDER_TARGET_VIEW_DESC* v, D3D12_CPU_DESCRIPTOR_HANDLE h) {
    ((PFN_CreateRTV12)g_s12RTV.orig[I])(d, r, v, h); After12RTV(r, h);
}
template <int I> static void STDMETHODCALLTYPE Det12OM(ID3D12GraphicsCommandList* c, UINT n, const D3D12_CPU_DESCRIPTOR_HANDLE* r, BOOL s, const D3D12_CPU_DESCRIPTOR_HANDLE* ds) {
    ((PFN_OMSetRT12)g_s12OM.orig[I])(c, n, r, s, ds); After12OM(c, n, r);
}
static void* const kDet12RTV[kSlots] = {(void*)&Det12RTV<0>, (void*)&Det12RTV<1>, (void*)&Det12RTV<2>, (void*)&Det12RTV<3>};
static void* const kDet12OM[kSlots] = {(void*)&Det12OM<0>, (void*)&Det12OM<1>, (void*)&Det12OM<2>, (void*)&Det12OM<3>};

// Geraet + eine Befehlsliste dieses Geraets einhaken (deckt alle Listen dieser Implementierung ab)
static void HookDevice12(ID3D12Device* dev, const char* why) {
    void** vtDev = *(void***)dev;
    AddSlotHook(g_s12RTV, vtDev[g_idx12CreateRenderTargetView], kDet12RTV, why);
    ID3D12CommandAllocator* alloc = nullptr; ID3D12GraphicsCommandList* cl = nullptr;
    if (SUCCEEDED(dev->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, __uuidof(ID3D12CommandAllocator), (void**)&alloc)) &&
        SUCCEEDED(dev->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, alloc, nullptr, __uuidof(ID3D12GraphicsCommandList), (void**)&cl))) {
        AddSlotHook(g_s12OM, (*(void***)cl)[g_idx12OMSetRenderTargets], kDet12OM, why);
        cl->Close(); cl->Release();
    } else Log("%s: Befehlsliste zum Einhaken fehlgeschlagen", why);
    if (alloc) alloc->Release();
}

static void After12RTV(ID3D12Resource* res, D3D12_CPU_DESCRIPTOR_HANDLE h) {
    std::unique_lock<std::shared_mutex> lk(g_rtvMx);
    if (!res) { g_rtv.erase(h.ptr); return; }
    D3D12_RESOURCE_DESC d = res->GetDesc();
    if (d.Dimension != D3D12_RESOURCE_DIMENSION_TEXTURE2D) { g_rtv.erase(h.ptr); return; }
    g_rtv[h.ptr] = RtvInfo{res, (UINT)d.Width, d.Height};
}

static Dev12* GetDev12(ID3D12Device* dev) {
    std::lock_guard<std::mutex> lk(g_dev12Mx);
    auto it = g_dev12.find(dev);
    if (it != g_dev12.end()) return &it->second;
    Dev12 d;
    D3D12_FEATURE_DATA_D3D12_OPTIONS6 o6{};
    if (SUCCEEDED(dev->CheckFeatureSupport(D3D12_FEATURE_D3D12_OPTIONS6, &o6, sizeof(o6)))) {
        d.ok = o6.VariableShadingRateTier >= D3D12_VARIABLE_SHADING_RATE_TIER_2 && o6.ShadingRateImageTileSize > 0;
        d.tile = o6.ShadingRateImageTileSize ? o6.ShadingRateImageTileSize : 16;
        d.rates4x4 = o6.AdditionalShadingRatesSupported != 0;
    }
    Log("[D3D12] Geraet %p: VRS Tier %d, Kachel %u, 4x4=%d -> %s", dev, (int)o6.VariableShadingRateTier, d.tile, d.rates4x4 ? 1 : 0,
        d.ok ? "aktiv" : "nicht unterstuetzt");
    return &(g_dev12[dev] = d);
}

static SrImg12* GetSr12(ID3D12Device* dev, const Dev12& di, UINT rtW, UINT rtH, Layout l) {
    uint64_t k = ((uint64_t)(uintptr_t)dev << 20) ^ ((uint64_t)rtW << 34) ^ ((uint64_t)rtH << 4) ^ (uint64_t)l;
    std::lock_guard<std::mutex> lk(g_sr12Mx);
    auto it = g_sr12.find(k);
    if (it != g_sr12.end()) return it->second.img ? &it->second : nullptr;
    SrImg12 s; s.w = (rtW + di.tile - 1) / di.tile; s.h = (rtH + di.tile - 1) / di.tile;
    D3D12_HEAP_PROPERTIES hpD{}; hpD.Type = D3D12_HEAP_TYPE_DEFAULT;
    D3D12_HEAP_PROPERTIES hpU{}; hpU.Type = D3D12_HEAP_TYPE_UPLOAD;
    D3D12_RESOURCE_DESC rd{}; rd.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D; rd.Width = s.w; rd.Height = s.h;
    rd.DepthOrArraySize = 1; rd.MipLevels = 1; rd.Format = DXGI_FORMAT_R8_UINT; rd.SampleDesc.Count = 1; rd.Layout = D3D12_TEXTURE_LAYOUT_UNKNOWN;
    HRESULT hr = dev->CreateCommittedResource(&hpD, D3D12_HEAP_FLAG_NONE, &rd, D3D12_RESOURCE_STATE_SHADING_RATE_SOURCE, nullptr,
                                              __uuidof(ID3D12Resource), (void**)&s.img);
    UINT64 total = 0; UINT rows = 0; UINT64 rowSize = 0;
    dev->GetCopyableFootprints(&rd, 0, 1, 0, &s.fp, &rows, &rowSize, &total);
    s.rowPitch = s.fp.Footprint.RowPitch;
    D3D12_RESOURCE_DESC bd{}; bd.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER; bd.Width = total; bd.Height = 1; bd.DepthOrArraySize = 1;
    bd.MipLevels = 1; bd.SampleDesc.Count = 1; bd.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
    for (int i = 0; i < 4 && SUCCEEDED(hr); i++) {
        hr = dev->CreateCommittedResource(&hpU, D3D12_HEAP_FLAG_NONE, &bd, D3D12_RESOURCE_STATE_GENERIC_READ, nullptr, __uuidof(ID3D12Resource), (void**)&s.upload[i]);
        if (SUCCEEDED(hr)) { D3D12_RANGE r{0, 0}; hr = s.upload[i]->Map(0, &r, &s.mapped[i]); }
    }
    Log("[D3D12] Shading-Rate-Bild %ux%u (Kachel %u) fuer %ux%u (Layout %d): 0x%08X", s.w, s.h, di.tile, rtW, rtH, (int)l, hr);
    if (FAILED(hr)) { if (s.img) s.img->Release(); s.img = nullptr; }
    auto& ref = g_sr12[k] = s;
    return ref.img ? &ref : nullptr;
}

static void Barrier(ID3D12GraphicsCommandList* cl, ID3D12Resource* r, D3D12_RESOURCE_STATES a, D3D12_RESOURCE_STATES b) {
    D3D12_RESOURCE_BARRIER br{}; br.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
    br.Transition.pResource = r; br.Transition.StateBefore = a; br.Transition.StateAfter = b;
    br.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
    cl->ResourceBarrier(1, &br);
}

static void After12OM(ID3D12GraphicsCommandList* cl, UINT n, const D3D12_CPU_DESCRIPTOR_HANDLE* rts) {
    g_calls12++;
    if (t_in12 || !g_cfg.enabled) return;
    if (cl->GetType() != D3D12_COMMAND_LIST_TYPE_DIRECT) return;
    t_in12 = true;
    RtvInfo info{}; bool have = false;
    if (n >= 1 && rts) {
        std::shared_lock<std::shared_mutex> lk(g_rtvMx);
        auto it = g_rtv.find(rts[0].ptr);
        if (it != g_rtv.end()) { info = it->second; have = true; }
    }
    Layout layout = Layout::LeftEye;
    bool eye = have && ClassifyEye(info.res, info.w, info.h, layout);
    ID3D12GraphicsCommandList5* cl5 = nullptr;
    if (eye) {
        ID3D12Device* dev = nullptr;
        if (SUCCEEDED(cl->GetDevice(__uuidof(ID3D12Device), (void**)&dev))) {
            Dev12* di = GetDev12(dev);
            if (di->ok && SUCCEEDED(cl->QueryInterface(__uuidof(ID3D12GraphicsCommandList5), (void**)&cl5))) {
                SrImg12* s = GetSr12(dev, *di, info.w, info.h, layout);
                if (s) {
                    uint64_t key = PatternKey(layout);
                    std::lock_guard<std::mutex> lk(g_sr12Mx);
                    if (key != s->key) {
                        const uint8_t rates[3] = {(uint8_t)D3D12_SHADING_RATE_1X1, (uint8_t)D3D12_SHADING_RATE_2X2,
                                                  (uint8_t)(di->rates4x4 ? D3D12_SHADING_RATE_4X4 : D3D12_SHADING_RATE_2X2)};
                        std::vector<uint8_t> px; BuildPattern(px, s->w, s->h, s->rowPitch, layout, rates);
                        s->ring = (s->ring + 1) % 4;
                        memcpy(s->mapped[s->ring], px.data(), px.size());
                        Barrier(cl, s->img, D3D12_RESOURCE_STATE_SHADING_RATE_SOURCE, D3D12_RESOURCE_STATE_COPY_DEST);
                        D3D12_TEXTURE_COPY_LOCATION dst{}; dst.pResource = s->img; dst.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
                        D3D12_TEXTURE_COPY_LOCATION src{}; src.pResource = s->upload[s->ring]; src.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
                        src.PlacedFootprint = s->fp;
                        cl->CopyTextureRegion(&dst, 0, 0, 0, &src, nullptr);
                        Barrier(cl, s->img, D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_SHADING_RATE_SOURCE);
                        s->key = key;
                    }
                    D3D12_SHADING_RATE_COMBINER comb[2] = {D3D12_SHADING_RATE_COMBINER_PASSTHROUGH, D3D12_SHADING_RATE_COMBINER_MAX};
                    cl5->RSSetShadingRate(D3D12_SHADING_RATE_1X1, comb);
                    cl5->RSSetShadingRateImage(s->img);
                    { std::lock_guard<std::mutex> l2(g_list12Mx); g_list12On.insert(cl); }
                    g_eyeBinds++;
                } else { cl5->Release(); cl5 = nullptr; }
            }
            dev->Release();
        }
    } else if (have && g_cfg.log && info.w >= 1024) {
        uint64_t k = ((uint64_t)info.w << 32) | info.h;
        std::lock_guard<std::mutex> lk(g_sr12Mx);
        if (g_seen12.insert(k).second) Log("[D3D12] Renderziel %ux%u (kein Augenbild, ignoriert)", info.w, info.h);
    }
    if (!cl5) {
        bool wasOn;
        { std::lock_guard<std::mutex> l2(g_list12Mx); wasOn = g_list12On.erase(cl) > 0; }
        if (wasOn && SUCCEEDED(cl->QueryInterface(__uuidof(ID3D12GraphicsCommandList5), (void**)&cl5))) {
            cl5->RSSetShadingRateImage(nullptr);
            cl5->RSSetShadingRate(D3D12_SHADING_RATE_1X1, nullptr);
        }
    }
    if (cl5) cl5->Release();
    t_in12 = false;
}

static void InstallD3D12() {
    ID3D12Device* dev = nullptr;
    HRESULT hr = D3D12CreateDevice(nullptr, D3D_FEATURE_LEVEL_11_0, __uuidof(ID3D12Device), (void**)&dev);
    if (FAILED(hr)) { Log("[D3D12] Hilfsgeraet fehlgeschlagen (0x%08X).", hr); return; }
    Log("[D3D12] Methoden-Indizes CreateRenderTargetView=%d, OMSetRenderTargets=%d", g_idx12CreateRenderTargetView, g_idx12OMSetRenderTargets);
    HookDevice12(dev, "[D3D12] Standard");
    dev->Release();
}

// Vom OpenXR-Layer: das echte Geraet der Anwendung einhaken
void HookAppDevice12(void* device) { HookDevice12((ID3D12Device*)device, "[D3D12] Anwendungsgeraet"); }

// ------------------------------------------------------------------ Start
static std::once_flag g_mhOnce, g_d11Once, g_d12Once, g_gazeOnce;

void Start(int api) {
    if (!g_cfg.enabled) { Log("Modul in der ini deaktiviert (enabled=0)."); return; }
    std::call_once(g_mhOnce, [] { MH_Initialize(); });
    bool d11 = api == 11 || (api == 0 && (GetModuleHandleW(L"d3d11.dll") || !GetModuleHandleW(L"d3d12.dll")));
    bool d12 = api == 12 || (api == 0 && (GetModuleHandleW(L"d3d12.dll") || !GetModuleHandleW(L"d3d11.dll")));
    if (d11) std::call_once(g_d11Once, InstallD3D11);
    if (d12) std::call_once(g_d12Once, InstallD3D12);
    if (g_cfg.useGaze) std::call_once(g_gazeOnce, [] { g_gazeRun = true; std::thread(GazeThread).detach(); });
}

}  // namespace fov
