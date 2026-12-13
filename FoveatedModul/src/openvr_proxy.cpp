// PSVR2 Foveated - OpenVR-Front-End: ersetzt openvr_api.dll im Spielordner
// (Original wird zu openvr_api_orig.dll) und reicht alle Aufrufe unveraendert weiter.
#include "core.h"
#include <cstdio>

#pragma comment(linker, "/export:VR_GetGenericInterface=openvr_api_orig.VR_GetGenericInterface")
#pragma comment(linker, "/export:VR_GetInitToken=openvr_api_orig.VR_GetInitToken")
#pragma comment(linker, "/export:VR_GetRuntimePath=openvr_api_orig.VR_GetRuntimePath")
#pragma comment(linker, "/export:VR_GetStringForHmdError=openvr_api_orig.VR_GetStringForHmdError")
#pragma comment(linker, "/export:VR_GetVRInitErrorAsEnglishDescription=openvr_api_orig.VR_GetVRInitErrorAsEnglishDescription")
#pragma comment(linker, "/export:VR_GetVRInitErrorAsSymbol=openvr_api_orig.VR_GetVRInitErrorAsSymbol")
#pragma comment(linker, "/export:VR_IsHmdPresent=openvr_api_orig.VR_IsHmdPresent")
#pragma comment(linker, "/export:VR_IsInterfaceVersionValid=openvr_api_orig.VR_IsInterfaceVersionValid")
#pragma comment(linker, "/export:VR_IsRuntimeInstalled=openvr_api_orig.VR_IsRuntimeInstalled")
#pragma comment(linker, "/export:VR_RuntimePath=openvr_api_orig.VR_RuntimePath")

using namespace fov;

typedef uint32_t (*PFN_InitInternal2)(int* err, int type, const char* info);
typedef uint32_t (*PFN_InitInternal)(int* err, int type);
typedef void     (*PFN_Shutdown)();
typedef void*    (*PFN_GetGeneric)(const char* ver, int* err);
typedef bool     (*PFN_IsValid)(const char* ver);

static HMODULE g_orig = nullptr;
static HMODULE Orig() {
    if (!g_orig) g_orig = LoadLibraryW((g_dir + L"openvr_api_orig.dll").c_str());
    return g_orig;
}
template <class T> static T OrigFn(const char* n) { return Orig() ? (T)GetProcAddress(Orig(), n) : nullptr; }

static bool g_started = false;

static void OnVrInit() {
    if (g_started) return;
    auto getGeneric = OrigFn<PFN_GetGeneric>("VR_GetGenericInterface");
    auto isValid = OrigFn<PFN_IsValid>("VR_IsInterfaceVersionValid");
    if (!getGeneric || !isValid) return;
    void* sys = nullptr;
    for (int v = 26; v >= 19 && !sys; v--) {
        char name[64]; sprintf_s(name, "IVRSystem_%03d", v);
        if (!isValid(name)) continue;
        char fn[80]; sprintf_s(fn, "FnTable:%s", name);
        int err = 0; sys = getGeneric(fn, &err);
        if (sys) Log("SteamVR-Schnittstelle %s", name);
    }
    if (!sys) { Log("IVRSystem nicht verfuegbar - Modul inaktiv."); return; }
    // VR_IVRSystem_FnTable: [0] GetRecommendedRenderTargetSize, [2] GetProjectionRaw (stabil seit IVRSystem_019)
    typedef void(__stdcall * PFN_RecSize)(uint32_t*, uint32_t*);
    typedef void(__stdcall * PFN_ProjRaw)(int, float*, float*, float*, float*);
    void** tbl = (void**)sys;
    uint32_t w = 0, h = 0; ((PFN_RecSize)tbl[0])(&w, &h);
    SetRecommendedSize(w, h);
    Proj p[2];
    for (int e = 0; e < 2; e++) { ((PFN_ProjRaw)tbl[2])(e, &p[e].l, &p[e].r, &p[e].t, &p[e].b); SetProjection(e, p[e]); }
    Log("Augen-Renderziel laut SteamVR: %ux%u  Projektion L(%.2f %.2f %.2f %.2f) R(%.2f %.2f %.2f %.2f)", w, h,
        p[0].l, p[0].r, p[0].t, p[0].b, p[1].l, p[1].r, p[1].t, p[1].b);
    Start(0);
    g_started = true;
}

extern "C" __declspec(dllexport) uint32_t VR_InitInternal2(int* err, int type, const char* info) {
    auto f = OrigFn<PFN_InitInternal2>("VR_InitInternal2");
    if (!f) { if (err) *err = 100; return 0; }
    uint32_t tok = f(err, type, info);
    Log("VR_InitInternal2(Typ %d) -> Fehler %d", type, err ? *err : -1);
    if ((!err || *err == 0) && g_cfg.enabled && type == 1 /*Scene*/) OnVrInit();
    return tok;
}

extern "C" __declspec(dllexport) uint32_t VR_InitInternal(int* err, int type) {
    if (OrigFn<PFN_InitInternal2>("VR_InitInternal2")) return VR_InitInternal2(err, type, nullptr);
    auto f = OrigFn<PFN_InitInternal>("VR_InitInternal");
    if (!f) { if (err) *err = 100; return 0; }
    uint32_t tok = f(err, type);
    if ((!err || *err == 0) && g_cfg.enabled && type == 1) OnVrInit();
    return tok;
}

extern "C" __declspec(dllexport) void VR_ShutdownInternal() {
    Log("VR_ShutdownInternal - Augenbilder bearbeitet: %llu", (unsigned long long)EyeBinds());
    auto f = OrigFn<PFN_Shutdown>("VR_ShutdownInternal");
    if (f) f();
}

BOOL WINAPI DllMain(HINSTANCE h, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(h);
        wchar_t p[MAX_PATH]; GetModuleFileNameW(h, p, MAX_PATH);
        std::wstring dir = p; dir = dir.substr(0, dir.find_last_of(L"\\/") + 1);
        LoadConfig(dir);
        Log("PSVR2 Foveated (OpenVR) geladen (aktiv=%d, Blick=%d, innen=%.2f, mitte=%.2f)", g_cfg.enabled, g_cfg.useGaze, g_cfg.innerRadius, g_cfg.midRadius);
    }
    return TRUE;
}
