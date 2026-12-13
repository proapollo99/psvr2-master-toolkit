// VR-Testszene fuer das Foveated-Modul: DirectX 11 + OpenVR, absichtlich pixel-lastig.
// Aufruf: vrtest.exe [Sekunden] [Last]   (Standard 40 s, Last 120 Schleifen pro Pixel)
#include <windows.h>
#include <d3d11.h>
#include <d3dcompiler.h>
#include <cstdio>
#include <cstdlib>
#include <string>
#include "openvr.h"

static const char* kShader = R"(
cbuffer P : register(b0) { float t; float load; float2 pad; };
struct V { float4 pos : SV_Position; float2 uv : UV; };
V vs(uint id : SV_VertexID) {
  V o; float2 p = float2((id << 1) & 2, id & 2);
  o.uv = p; o.pos = float4(p * float2(2, -2) + float2(-1, 1), 0, 1); return o;
}
float4 ps(V i) : SV_Target {
  float2 uv = i.uv * 6.0; float3 c = 0;
  [loop] for (int k = 0; k < (int)load; k++) {
    uv = float2(sin(uv.y * 1.7 + t), cos(uv.x * 1.3 - t)) * 1.02 + uv * 0.31;
    c += float3(abs(sin(uv.x)), abs(cos(uv.y)), abs(sin(uv.x + uv.y))) * 0.012;
  }
  // Kachelmuster: macht grobe Schattierung am Rand sichtbar
  float g = step(0.5, frac((i.pos.x + i.pos.y) / 32.0));
  return float4(saturate(c * 0.6 + g * 0.15), 1);
}
)";

int main(int argc, char** argv) {
    setvbuf(stdout, nullptr, _IONBF, 0);
    printf("Start\n");
    int seconds = argc > 1 ? atoi(argv[1]) : 40;
    float load = argc > 2 ? (float)atof(argv[2]) : 120.0f;

    vr::EVRInitError err = vr::VRInitError_None;
    vr::IVRSystem* sys = vr::VR_Init(&err, vr::VRApplication_Scene);
    if (err != vr::VRInitError_None) { printf("VR_Init fehlgeschlagen: %d\n", err); return 1; }
    uint32_t w = 0, h = 0; sys->GetRecommendedRenderTargetSize(&w, &h);
    printf("Augen-Renderziel %ux%u, Last %.0f, Dauer %d s\n", w, h, load, seconds);

    ID3D11Device* dev = nullptr; ID3D11DeviceContext* ctx = nullptr;
    if (FAILED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0, nullptr, 0, D3D11_SDK_VERSION, &dev, nullptr, &ctx))) {
        printf("D3D11 fehlgeschlagen\n"); return 1;
    }
    ID3DBlob *vsb = nullptr, *psb = nullptr, *e = nullptr;
    if (FAILED(D3DCompile(kShader, strlen(kShader), nullptr, nullptr, nullptr, "vs", "vs_5_0", 0, 0, &vsb, &e)) ||
        FAILED(D3DCompile(kShader, strlen(kShader), nullptr, nullptr, nullptr, "ps", "ps_5_0", 0, 0, &psb, &e))) {
        printf("Shader: %s\n", e ? (char*)e->GetBufferPointer() : "?"); return 1;
    }
    ID3D11VertexShader* vs; ID3D11PixelShader* ps;
    dev->CreateVertexShader(vsb->GetBufferPointer(), vsb->GetBufferSize(), nullptr, &vs);
    dev->CreatePixelShader(psb->GetBufferPointer(), psb->GetBufferSize(), nullptr, &ps);
    D3D11_BUFFER_DESC bd{}; bd.ByteWidth = 16; bd.Usage = D3D11_USAGE_DEFAULT; bd.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
    ID3D11Buffer* cb; dev->CreateBuffer(&bd, nullptr, &cb);

    ID3D11Texture2D* tex[2]; ID3D11RenderTargetView* rtv[2];
    for (int i = 0; i < 2; i++) {
        D3D11_TEXTURE2D_DESC td{}; td.Width = w; td.Height = h; td.MipLevels = 1; td.ArraySize = 1;
        td.Format = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB; td.SampleDesc.Count = 1; td.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
        dev->CreateTexture2D(&td, nullptr, &tex[i]); dev->CreateRenderTargetView(tex[i], nullptr, &rtv[i]);
    }
    printf("Renderziele bereit, starte Schleife\n");
    vr::TrackedDevicePose_t poses[vr::k_unMaxTrackedDeviceCount];
    ULONGLONG start = GetTickCount64(); int frames = 0;
    while (GetTickCount64() - start < (ULONGLONG)seconds * 1000) {
        vr::VRCompositor()->WaitGetPoses(poses, vr::k_unMaxTrackedDeviceCount, nullptr, 0);
        float p[4] = { (GetTickCount64() - start) / 1000.0f, load, 0, 0 };
        ctx->UpdateSubresource(cb, 0, nullptr, p, 0, 0);
        for (int eye = 0; eye < 2; eye++) {
            ctx->OMSetRenderTargets(1, &rtv[eye], nullptr);
            D3D11_VIEWPORT vp{ 0, 0, (float)w, (float)h, 0, 1 }; ctx->RSSetViewports(1, &vp);
            ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            ctx->VSSetShader(vs, nullptr, 0); ctx->PSSetShader(ps, nullptr, 0); ctx->PSSetConstantBuffers(0, 1, &cb);
            ctx->Draw(3, 0);
            vr::Texture_t t{ tex[eye], vr::TextureType_DirectX, vr::ColorSpace_Auto };
            vr::VRCompositor()->Submit((vr::EVREye)eye, &t);
        }
        ctx->OMSetRenderTargets(0, nullptr, nullptr);
        frames++;
    }
    printf("%d Frames in %d s\n", frames, seconds);
    vr::VR_Shutdown();
    return 0;
}
