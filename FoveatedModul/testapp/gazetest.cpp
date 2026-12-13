// Blick-Test fuer das Foveated-Modul: ein roter Punkt springt durch feste Richtungen,
// der Nutzer folgt ihm mit den Augen. Die rohen Blickdaten des PSVR2 Toolkit werden als
// CSV protokolliert (gazetest.csv), um Vorzeichen/Genauigkeit der Umrechnung zu pruefen.
// Feines Schachbrett: wo das Modul grob schattiert, verschwimmt es sichtbar.
#include <windows.h>
#include <d3d11.h>
#include <d3dcompiler.h>
#include <cstdio>
#include <cstdlib>
#include <cmath>
#include "openvr.h"
#include "hmd2_gaze.h"

static const char* kShader = R"(
cbuffer P : register(b0) { float t; float dotOn; float2 target; };
struct V { float4 pos : SV_Position; float2 uv : UV; };
V vs(uint id : SV_VertexID) {
  V o; float2 p = float2((id << 1) & 2, id & 2);
  o.uv = p; o.pos = float4(p * float2(2, -2) + float2(-1, 1), 0, 1); return o;
}
float4 ps(V i) : SV_Target {
  // feines Schachbrett (2 Pixel): scharf bei voller Rate, grau-verschwommen bei 4x4
  float c = fmod(floor(i.pos.x / 2) + floor(i.pos.y / 2), 2.0);
  float3 col = lerp(float3(0.15, 0.15, 0.2), float3(0.85, 0.85, 0.9), c);
  // grobe Orientierungslinien alle 10 Prozent
  float2 g = abs(frac(i.uv * 10.0) - 0.5);
  if (min(g.x, g.y) < 0.004) col = float3(0.2, 0.6, 0.9);
  // Zielpunkt
  float2 d = (i.uv - target) * float2(1.0, 1.02);
  float r = length(d);
  if (dotOn > 0.5 && r < 0.012) col = float3(1, 0.1, 0.1);
  else if (dotOn > 0.5 && r < 0.018) col = float3(1, 1, 1);
  return float4(col, 1);
}
)";

struct Target { float tx, ty; const char* name; };
static const Target kTargets[] = {
    {0.0f, 0.0f, "Mitte"}, {-0.45f, 0.0f, "Links"}, {0.45f, 0.0f, "Rechts"},
    {0.0f, 0.35f, "Oben"}, {0.0f, -0.35f, "Unten"}, {0.0f, 0.0f, "Mitte"},
};
static const int kNum = sizeof(kTargets) / sizeof(kTargets[0]);
static const int kHoldMs = 3500, kIntroMs = 4000, kRounds = 2;

typedef int  (*PFN_tk_init)();
typedef void (*PFN_tk_deinit)();
typedef bool (*PFN_tk_gaze)(hmd2_gaze_status_t*, uint32_t);

int main() {
    setvbuf(stdout, nullptr, _IONBF, 0);
    vr::EVRInitError err = vr::VRInitError_None;
    vr::IVRSystem* sys = vr::VR_Init(&err, vr::VRApplication_Scene);
    if (err != vr::VRInitError_None) { printf("VR_Init fehlgeschlagen: %d\n", err); return 1; }
    uint32_t w = 0, h = 0; sys->GetRecommendedRenderTargetSize(&w, &h);
    float pl[2], pr[2], pt[2], pb[2];
    for (int e = 0; e < 2; e++) sys->GetProjectionRaw((vr::EVREye)e, &pl[e], &pr[e], &pt[e], &pb[e]);

    HMODULE tk = LoadLibraryExW(L"C:\\Program Files (x86)\\Steam\\steamapps\\common\\PlayStation VR2 App\\SteamVR_Plug-In\\bin\\win64\\psvr2_toolkit_capi.dll", nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
    PFN_tk_gaze gaze = nullptr; PFN_tk_deinit deinit = nullptr;
    if (tk) {
        auto init = (PFN_tk_init)GetProcAddress(tk, "psvr2_toolkit_init");
        gaze = (PFN_tk_gaze)GetProcAddress(tk, "psvr2_toolkit_gaze_status");
        deinit = (PFN_tk_deinit)GetProcAddress(tk, "psvr2_toolkit_deinit");
        int r = init ? init() : -99;
        printf("PSVR2 Toolkit init: %d\n", r);
        if (r != 0) gaze = nullptr;
    } else printf("PSVR2 Toolkit nicht gefunden\n");

    FILE* csv = nullptr; fopen_s(&csv, "gazetest.csv", "w");
    fprintf(csv, "ms;ziel;ziel_tx;ziel_ty;gueltig;gx;gy;gz;lx;ly;lz;lgueltig;rx;ry;rz;rgueltig;fx;fy;fz;fstate\n");
    fprintf(csv, "#proj;%f;%f;%f;%f;%f;%f;%f;%f\n", pl[0], pr[0], pt[0], pb[0], pl[1], pr[1], pt[1], pb[1]);

    ID3D11Device* dev = nullptr; ID3D11DeviceContext* ctx = nullptr;
    D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0, nullptr, 0, D3D11_SDK_VERSION, &dev, nullptr, &ctx);
    ID3DBlob *vsb = nullptr, *psb = nullptr, *e = nullptr;
    if (FAILED(D3DCompile(kShader, strlen(kShader), nullptr, nullptr, nullptr, "vs", "vs_5_0", 0, 0, &vsb, &e)) ||
        FAILED(D3DCompile(kShader, strlen(kShader), nullptr, nullptr, nullptr, "ps", "ps_5_0", 0, 0, &psb, &e))) {
        printf("Shader: %s\n", e ? (char*)e->GetBufferPointer() : "?"); return 1;
    }
    ID3D11VertexShader* vs; ID3D11PixelShader* ps;
    dev->CreateVertexShader(vsb->GetBufferPointer(), vsb->GetBufferSize(), nullptr, &vs);
    dev->CreatePixelShader(psb->GetBufferPointer(), psb->GetBufferSize(), nullptr, &ps);
    D3D11_BUFFER_DESC bd{}; bd.ByteWidth = 16; bd.Usage = D3D11_USAGE_DEFAULT; bd.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
    ID3D11Buffer* cb[2]; dev->CreateBuffer(&bd, nullptr, &cb[0]); dev->CreateBuffer(&bd, nullptr, &cb[1]);
    ID3D11Texture2D* tex[2]; ID3D11RenderTargetView* rtv[2];
    for (int i = 0; i < 2; i++) {
        D3D11_TEXTURE2D_DESC td{}; td.Width = w; td.Height = h; td.MipLevels = 1; td.ArraySize = 1;
        td.Format = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB; td.SampleDesc.Count = 1; td.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
        dev->CreateTexture2D(&td, nullptr, &tex[i]); dev->CreateRenderTargetView(tex[i], nullptr, &rtv[i]);
    }
    const ULONGLONG total = kIntroMs + (ULONGLONG)kNum * kHoldMs * kRounds;
    printf("Blick-Test laeuft %.0f s\n", total / 1000.0);
    vr::TrackedDevicePose_t poses[vr::k_unMaxTrackedDeviceCount];
    ULONGLONG start = GetTickCount64(), lastLog = 0; int lastIdx = -2;
    hmd2_gaze_status_t s{};
    while (GetTickCount64() - start < total) {
        ULONGLONG ms = GetTickCount64() - start;
        int idx = ms < kIntroMs ? -1 : (int)(((ms - kIntroMs) / kHoldMs) % kNum);
        Target tg = idx < 0 ? kTargets[0] : kTargets[idx];
        if (idx != lastIdx) { printf("%5.1f s  Ziel: %s\n", ms / 1000.0, idx < 0 ? "Mitte (Start)" : tg.name); lastIdx = idx; }
        vr::VRCompositor()->WaitGetPoses(poses, vr::k_unMaxTrackedDeviceCount, nullptr, 0);
        for (int eye = 0; eye < 2; eye++) {
            // Zielrichtung (Tangenten, y nach oben) -> Texturkoordinate dieses Auges
            float u = (tg.tx - pl[eye]) / (pr[eye] - pl[eye]);
            float v = (-tg.ty - pt[eye]) / (pb[eye] - pt[eye]);
            float p[4] = { ms / 1000.0f, 1.0f, u, v };
            ctx->UpdateSubresource(cb[eye], 0, nullptr, p, 0, 0);
            ctx->OMSetRenderTargets(1, &rtv[eye], nullptr);
            D3D11_VIEWPORT vp{ 0, 0, (float)w, (float)h, 0, 1 }; ctx->RSSetViewports(1, &vp);
            ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            ctx->VSSetShader(vs, nullptr, 0); ctx->PSSetShader(ps, nullptr, 0); ctx->PSSetConstantBuffers(0, 1, &cb[eye]);
            ctx->Draw(3, 0);
            vr::Texture_t t{ tex[eye], vr::TextureType_DirectX, vr::ColorSpace_Auto };
            vr::VRCompositor()->Submit((vr::EVREye)eye, &t);
        }
        if (gaze && ms - lastLog >= 30 && gaze(&s, 3)) {
            lastLog = ms;
            const auto& wd = s.wearable; const auto& f = s.foveated;
            fprintf(csv, "%llu;%d;%.3f;%.3f;%u;%.4f;%.4f;%.4f;%.4f;%.4f;%.4f;%u;%.4f;%.4f;%.4f;%u;%.4f;%.4f;%.4f;%u\n",
                ms, idx, tg.tx, tg.ty, (unsigned)wd.is_gaze_dir_combined_valid,
                wd.gaze_dir_combined_norm.x, wd.gaze_dir_combined_norm.y, wd.gaze_dir_combined_norm.z,
                wd.left.gaze_dir_norm.x, wd.left.gaze_dir_norm.y, wd.left.gaze_dir_norm.z, (unsigned)wd.left.is_gaze_dir_valid,
                wd.right.gaze_dir_norm.x, wd.right.gaze_dir_norm.y, wd.right.gaze_dir_norm.z, (unsigned)wd.right.is_gaze_dir_valid,
                f.gaze_dir_combined_norm.x, f.gaze_dir_combined_norm.y, f.gaze_dir_combined_norm.z, f.tracking_state);
        }
    }
    fclose(csv);
    if (deinit) deinit();
    printf("Fertig - gazetest.csv geschrieben\n");
    vr::VR_Shutdown();
    return 0;
}
