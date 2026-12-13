// Testszene fuer das Foveated-Modul: pixel-lastiger Shader in beiden Augen.
//   vftest.exe openvr d3d12 [Sekunden] [Last]
//   vftest.exe openxr d3d11 [Sekunden] [Last]
//   vftest.exe openxr d3d12 [Sekunden] [Last]
#include <windows.h>
#include <d3d11.h>
#include <d3d12.h>
#include <dxgi1_4.h>
#include <d3dcompiler.h>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <vector>
#include "openvr.h"
#define XR_USE_PLATFORM_WIN32
#define XR_USE_GRAPHICS_API_D3D11
#define XR_USE_GRAPHICS_API_D3D12
#include <openxr/openxr.h>
#include <openxr/openxr_platform.h>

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
  float g = step(0.5, frac((i.pos.x + i.pos.y) / 32.0));
  return float4(saturate(c * 0.6 + g * 0.15), 1);
}
)";

#define CHECK(x) do { HRESULT _h = (x); if (FAILED(_h)) { printf("Fehler 0x%08X: %s (Zeile %d)\n", (unsigned)_h, #x, __LINE__); exit(1); } } while (0)
#define XRCHECK(x) do { XrResult _r = (x); if (XR_FAILED(_r)) { printf("OpenXR-Fehler %d: %s (Zeile %d)\n", (int)_r, #x, __LINE__); exit(1); } } while (0)

static ID3DBlob* Compile(const char* entry, const char* target) {
    ID3DBlob *b = nullptr, *e = nullptr;
    if (FAILED(D3DCompile(kShader, strlen(kShader), nullptr, nullptr, nullptr, entry, target, 0, 0, &b, &e))) {
        printf("Shader: %s\n", e ? (char*)e->GetBufferPointer() : "?"); exit(1);
    }
    return b;
}

// ============================================================ D3D11-Renderer
struct R11 {
    ID3D11Device* dev = nullptr; ID3D11DeviceContext* ctx = nullptr;
    ID3D11VertexShader* vs = nullptr; ID3D11PixelShader* ps = nullptr; ID3D11Buffer* cb = nullptr;
    void Init(IDXGIAdapter* ad) {
        CHECK(D3D11CreateDevice(ad, ad ? D3D_DRIVER_TYPE_UNKNOWN : D3D_DRIVER_TYPE_HARDWARE, nullptr, 0, nullptr, 0, D3D11_SDK_VERSION, &dev, nullptr, &ctx));
        ID3DBlob* v = Compile("vs", "vs_5_0"); ID3DBlob* p = Compile("ps", "ps_5_0");
        CHECK(dev->CreateVertexShader(v->GetBufferPointer(), v->GetBufferSize(), nullptr, &vs));
        CHECK(dev->CreatePixelShader(p->GetBufferPointer(), p->GetBufferSize(), nullptr, &ps));
        D3D11_BUFFER_DESC bd{}; bd.ByteWidth = 16; bd.Usage = D3D11_USAGE_DEFAULT; bd.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
        CHECK(dev->CreateBuffer(&bd, nullptr, &cb));
    }
    void Draw(ID3D11RenderTargetView* rtv, UINT w, UINT h, float t, float load) {
        float p[4] = {t, load, 0, 0}; ctx->UpdateSubresource(cb, 0, nullptr, p, 0, 0);
        ctx->OMSetRenderTargets(1, &rtv, nullptr);
        D3D11_VIEWPORT vp{0, 0, (float)w, (float)h, 0, 1}; ctx->RSSetViewports(1, &vp);
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ctx->VSSetShader(vs, nullptr, 0); ctx->PSSetShader(ps, nullptr, 0); ctx->PSSetConstantBuffers(0, 1, &cb);
        ctx->Draw(3, 0);
        ctx->OMSetRenderTargets(0, nullptr, nullptr);
    }
};

// ============================================================ D3D12-Renderer
struct R12 {
    ID3D12Device* dev = nullptr; ID3D12CommandQueue* q = nullptr;
    ID3D12CommandAllocator* alloc[3] = {}; ID3D12GraphicsCommandList* cl = nullptr;
    ID3D12Fence* fence = nullptr; HANDLE ev = nullptr; UINT64 fv = 0, fvAt[3] = {}; int fi = 0;
    ID3D12RootSignature* rs = nullptr; ID3D12PipelineState* pso = nullptr;
    ID3D12DescriptorHeap* rtvHeap = nullptr; UINT rtvInc = 0, rtvCount = 0;
    void Init(IDXGIAdapter* ad, DXGI_FORMAT fmt) {
        CHECK(D3D12CreateDevice(ad, D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&dev)));
        D3D12_COMMAND_QUEUE_DESC qd{}; qd.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
        CHECK(dev->CreateCommandQueue(&qd, IID_PPV_ARGS(&q)));
        for (auto& a : alloc) CHECK(dev->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&a)));
        CHECK(dev->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, alloc[0], nullptr, IID_PPV_ARGS(&cl)));
        cl->Close();
        CHECK(dev->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence)));
        ev = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        D3D12_ROOT_PARAMETER rp{}; rp.ParameterType = D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS;
        rp.Constants.Num32BitValues = 4; rp.ShaderVisibility = D3D12_SHADER_VISIBILITY_PIXEL;
        D3D12_ROOT_SIGNATURE_DESC rsd{}; rsd.NumParameters = 1; rsd.pParameters = &rp;
        ID3DBlob *sig = nullptr, *err = nullptr;
        CHECK(D3D12SerializeRootSignature(&rsd, D3D_ROOT_SIGNATURE_VERSION_1, &sig, &err));
        CHECK(dev->CreateRootSignature(0, sig->GetBufferPointer(), sig->GetBufferSize(), IID_PPV_ARGS(&rs)));
        ID3DBlob* v = Compile("vs", "vs_5_0"); ID3DBlob* p = Compile("ps", "ps_5_0");
        D3D12_GRAPHICS_PIPELINE_STATE_DESC pd{};
        pd.pRootSignature = rs; pd.VS = {v->GetBufferPointer(), v->GetBufferSize()}; pd.PS = {p->GetBufferPointer(), p->GetBufferSize()};
        pd.BlendState.RenderTarget[0].RenderTargetWriteMask = D3D12_COLOR_WRITE_ENABLE_ALL;
        pd.SampleMask = UINT_MAX; pd.RasterizerState.FillMode = D3D12_FILL_MODE_SOLID; pd.RasterizerState.CullMode = D3D12_CULL_MODE_NONE;
        pd.PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE; pd.NumRenderTargets = 1; pd.RTVFormats[0] = fmt; pd.SampleDesc.Count = 1;
        CHECK(dev->CreateGraphicsPipelineState(&pd, IID_PPV_ARGS(&pso)));
        D3D12_DESCRIPTOR_HEAP_DESC hd{}; hd.Type = D3D12_DESCRIPTOR_HEAP_TYPE_RTV; hd.NumDescriptors = 64;
        CHECK(dev->CreateDescriptorHeap(&hd, IID_PPV_ARGS(&rtvHeap)));
        rtvInc = dev->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
    }
    D3D12_CPU_DESCRIPTOR_HANDLE MakeRtv(ID3D12Resource* r, DXGI_FORMAT fmt) {
        D3D12_CPU_DESCRIPTOR_HANDLE h = rtvHeap->GetCPUDescriptorHandleForHeapStart(); h.ptr += (SIZE_T)rtvInc * rtvCount++;
        D3D12_RENDER_TARGET_VIEW_DESC d{}; d.Format = fmt; d.ViewDimension = D3D12_RTV_DIMENSION_TEXTURE2D;
        dev->CreateRenderTargetView(r, &d, h); return h;
    }
    void Begin() {
        if (fence->GetCompletedValue() < fvAt[fi]) { fence->SetEventOnCompletion(fvAt[fi], ev); WaitForSingleObject(ev, INFINITE); }
        alloc[fi]->Reset(); cl->Reset(alloc[fi], pso);
    }
    void Barrier(ID3D12Resource* r, D3D12_RESOURCE_STATES a, D3D12_RESOURCE_STATES b) {
        D3D12_RESOURCE_BARRIER br{}; br.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION; br.Transition.pResource = r;
        br.Transition.StateBefore = a; br.Transition.StateAfter = b; br.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
        cl->ResourceBarrier(1, &br);
    }
    void Draw(D3D12_CPU_DESCRIPTOR_HANDLE rtv, UINT w, UINT h, float t, float load) {
        cl->OMSetRenderTargets(1, &rtv, FALSE, nullptr);
        D3D12_VIEWPORT vp{0, 0, (float)w, (float)h, 0, 1}; D3D12_RECT sc{0, 0, (LONG)w, (LONG)h};
        cl->RSSetViewports(1, &vp); cl->RSSetScissorRects(1, &sc);
        cl->SetGraphicsRootSignature(rs); cl->SetPipelineState(pso);
        float p[4] = {t, load, 0, 0}; cl->SetGraphicsRoot32BitConstants(0, 4, p, 0);
        cl->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        cl->DrawInstanced(3, 1, 0, 0);
    }
    void End() {
        cl->Close(); ID3D12CommandList* l[] = {cl}; q->ExecuteCommandLists(1, l);
        fvAt[fi] = ++fv; q->Signal(fence, fv); fi = (fi + 1) % 3;
    }
    void Flush() { q->Signal(fence, ++fv); fence->SetEventOnCompletion(fv, ev); WaitForSingleObject(ev, INFINITE); }
};

static IDXGIAdapter1* AdapterByLuid(LUID luid) {
    IDXGIFactory1* f = nullptr; CreateDXGIFactory1(IID_PPV_ARGS(&f));
    IDXGIAdapter1* a = nullptr;
    for (UINT i = 0; f->EnumAdapters1(i, &a) != DXGI_ERROR_NOT_FOUND; i++) {
        DXGI_ADAPTER_DESC1 d; a->GetDesc1(&d);
        if (d.AdapterLuid.LowPart == luid.LowPart && d.AdapterLuid.HighPart == luid.HighPart) return a;
        a->Release();
    }
    return nullptr;
}

// ============================================================ OpenVR + D3D12
static int RunOpenVR12(int seconds, float load) {
    vr::EVRInitError err = vr::VRInitError_None;
    vr::IVRSystem* sys = vr::VR_Init(&err, vr::VRApplication_Scene);
    if (err) { printf("VR_Init fehlgeschlagen: %d\n", err); return 1; }
    uint32_t w, h; sys->GetRecommendedRenderTargetSize(&w, &h);
    printf("OpenVR + D3D12, Augen %ux%u, Last %.0f, %d s\n", w, h, load, seconds);
    const DXGI_FORMAT fmt = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
    R12 r; r.Init(nullptr, fmt);
    ID3D12Resource* tex[2]; D3D12_CPU_DESCRIPTOR_HANDLE rtv[2];
    for (int e = 0; e < 2; e++) {
        D3D12_HEAP_PROPERTIES hp{}; hp.Type = D3D12_HEAP_TYPE_DEFAULT;
        D3D12_RESOURCE_DESC rd{}; rd.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D; rd.Width = w; rd.Height = h; rd.DepthOrArraySize = 1;
        rd.MipLevels = 1; rd.Format = fmt; rd.SampleDesc.Count = 1; rd.Flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        CHECK(r.dev->CreateCommittedResource(&hp, D3D12_HEAP_FLAG_NONE, &rd, D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE, nullptr, IID_PPV_ARGS(&tex[e])));
        rtv[e] = r.MakeRtv(tex[e], fmt);
    }
    vr::TrackedDevicePose_t poses[vr::k_unMaxTrackedDeviceCount];
    ULONGLONG start = GetTickCount64(); int frames = 0;
    while (GetTickCount64() - start < (ULONGLONG)seconds * 1000) {
        vr::VRCompositor()->WaitGetPoses(poses, vr::k_unMaxTrackedDeviceCount, nullptr, 0);
        float t = (GetTickCount64() - start) / 1000.0f;
        r.Begin();
        for (int e = 0; e < 2; e++) {
            r.Barrier(tex[e], D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE, D3D12_RESOURCE_STATE_RENDER_TARGET);
            r.Draw(rtv[e], w, h, t, load);
            r.Barrier(tex[e], D3D12_RESOURCE_STATE_RENDER_TARGET, D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        }
        r.End();
        for (int e = 0; e < 2; e++) {
            vr::D3D12TextureData_t d{tex[e], r.q, 0};
            vr::Texture_t tx{&d, vr::TextureType_DirectX12, vr::ColorSpace_Auto};
            vr::VRCompositor()->Submit((vr::EVREye)e, &tx);
        }
        frames++;
    }
    r.Flush();
    printf("%d Frames in %d s\n", frames, seconds);
    vr::VR_Shutdown();
    return 0;
}

// ============================================================ OpenXR (D3D11 / D3D12)
static int RunOpenXR(bool d12, int seconds, float load) {
    const char* ext = d12 ? XR_KHR_D3D12_ENABLE_EXTENSION_NAME : XR_KHR_D3D11_ENABLE_EXTENSION_NAME;
    XrInstanceCreateInfo ici{XR_TYPE_INSTANCE_CREATE_INFO};
    strcpy_s(ici.applicationInfo.applicationName, "PSVR2 Foveated Test");
    ici.applicationInfo.apiVersion = XR_MAKE_VERSION(1, 0, 0);
    ici.enabledExtensionCount = 1; ici.enabledExtensionNames = &ext;
    XrInstance inst; XRCHECK(xrCreateInstance(&ici, &inst));
    XrSystemGetInfo sgi{XR_TYPE_SYSTEM_GET_INFO}; sgi.formFactor = XR_FORM_FACTOR_HEAD_MOUNTED_DISPLAY;
    XrSystemId sys; XRCHECK(xrGetSystem(inst, &sgi, &sys));

    R11 r11; R12 r12; LUID luid{};
    XrGraphicsBindingD3D11KHR b11{XR_TYPE_GRAPHICS_BINDING_D3D11_KHR};
    XrGraphicsBindingD3D12KHR b12{XR_TYPE_GRAPHICS_BINDING_D3D12_KHR};
    std::vector<int64_t> fmts;
    if (d12) {
        PFN_xrGetD3D12GraphicsRequirementsKHR req; XRCHECK(xrGetInstanceProcAddr(inst, "xrGetD3D12GraphicsRequirementsKHR", (PFN_xrVoidFunction*)&req));
        XrGraphicsRequirementsD3D12KHR g{XR_TYPE_GRAPHICS_REQUIREMENTS_D3D12_KHR}; XRCHECK(req(inst, sys, &g)); luid = g.adapterLuid;
    } else {
        PFN_xrGetD3D11GraphicsRequirementsKHR req; XRCHECK(xrGetInstanceProcAddr(inst, "xrGetD3D11GraphicsRequirementsKHR", (PFN_xrVoidFunction*)&req));
        XrGraphicsRequirementsD3D11KHR g{XR_TYPE_GRAPHICS_REQUIREMENTS_D3D11_KHR}; XRCHECK(req(inst, sys, &g)); luid = g.adapterLuid;
    }
    IDXGIAdapter1* ad = AdapterByLuid(luid);
    const DXGI_FORMAT fmt = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
    if (d12) { r12.Init(ad, fmt); b12.device = r12.dev; b12.queue = r12.q; }
    else { r11.Init(ad); b11.device = r11.dev; }
    XrSessionCreateInfo sci{XR_TYPE_SESSION_CREATE_INFO}; sci.systemId = sys; sci.next = d12 ? (void*)&b12 : (void*)&b11;
    XrSession ses; XRCHECK(xrCreateSession(inst, &sci, &ses));
    XrReferenceSpaceCreateInfo rsci{XR_TYPE_REFERENCE_SPACE_CREATE_INFO}; rsci.referenceSpaceType = XR_REFERENCE_SPACE_TYPE_LOCAL;
    rsci.poseInReferenceSpace.orientation.w = 1;
    XrSpace space; XRCHECK(xrCreateReferenceSpace(ses, &rsci, &space));

    uint32_t vc = 0; xrEnumerateViewConfigurationViews(inst, sys, XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO, 0, &vc, nullptr);
    std::vector<XrViewConfigurationView> cfg(vc, {XR_TYPE_VIEW_CONFIGURATION_VIEW});
    xrEnumerateViewConfigurationViews(inst, sys, XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO, vc, &vc, cfg.data());
    printf("OpenXR + %s, Augen %ux%u, Last %.0f, %d s\n", d12 ? "D3D12" : "D3D11", cfg[0].recommendedImageRectWidth, cfg[0].recommendedImageRectHeight, load, seconds);

    struct Eye { XrSwapchain sc; uint32_t w, h; std::vector<ID3D11RenderTargetView*> rtv11; std::vector<D3D12_CPU_DESCRIPTOR_HANDLE> rtv12; };
    Eye eyes[2];
    for (int e = 0; e < 2; e++) {
        XrSwapchainCreateInfo c{XR_TYPE_SWAPCHAIN_CREATE_INFO};
        c.usageFlags = XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT | XR_SWAPCHAIN_USAGE_SAMPLED_BIT; c.format = fmt;
        c.sampleCount = 1; c.width = cfg[e].recommendedImageRectWidth; c.height = cfg[e].recommendedImageRectHeight;
        c.faceCount = 1; c.arraySize = 1; c.mipCount = 1;
        XRCHECK(xrCreateSwapchain(ses, &c, &eyes[e].sc)); eyes[e].w = c.width; eyes[e].h = c.height;
        uint32_t n = 0; xrEnumerateSwapchainImages(eyes[e].sc, 0, &n, nullptr);
        if (d12) {
            std::vector<XrSwapchainImageD3D12KHR> im(n, {XR_TYPE_SWAPCHAIN_IMAGE_D3D12_KHR});
            XRCHECK(xrEnumerateSwapchainImages(eyes[e].sc, n, &n, (XrSwapchainImageBaseHeader*)im.data()));
            for (auto& i : im) eyes[e].rtv12.push_back(r12.MakeRtv(i.texture, fmt));
        } else {
            std::vector<XrSwapchainImageD3D11KHR> im(n, {XR_TYPE_SWAPCHAIN_IMAGE_D3D11_KHR});
            XRCHECK(xrEnumerateSwapchainImages(eyes[e].sc, n, &n, (XrSwapchainImageBaseHeader*)im.data()));
            for (auto& i : im) {
                D3D11_RENDER_TARGET_VIEW_DESC d{}; d.Format = fmt; d.ViewDimension = D3D11_RTV_DIMENSION_TEXTURE2D;
                ID3D11RenderTargetView* v; CHECK(r11.dev->CreateRenderTargetView(i.texture, &d, &v)); eyes[e].rtv11.push_back(v);
            }
        }
    }

    bool running = false, quit = false, exitRequested = false;
    ULONGLONG start = GetTickCount64(); int frames = 0;
    while (!quit) {
        XrEventDataBuffer evb{XR_TYPE_EVENT_DATA_BUFFER};
        while (xrPollEvent(inst, &evb) == XR_SUCCESS) {
            if (evb.type == XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED) {
                auto* s = (XrEventDataSessionStateChanged*)&evb;
                if (s->state == XR_SESSION_STATE_READY) {
                    XrSessionBeginInfo bi{XR_TYPE_SESSION_BEGIN_INFO}; bi.primaryViewConfigurationType = XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO;
                    XRCHECK(xrBeginSession(ses, &bi)); running = true; start = GetTickCount64();
                } else if (s->state == XR_SESSION_STATE_STOPPING) { xrEndSession(ses); running = false; quit = true; }
                else if (s->state == XR_SESSION_STATE_EXITING || s->state == XR_SESSION_STATE_LOSS_PENDING) quit = true;
            }
            evb = {XR_TYPE_EVENT_DATA_BUFFER};
        }
        if (!running) { Sleep(5); if (GetTickCount64() - start > 30000) quit = true; continue; }
        if (!exitRequested && GetTickCount64() - start > (ULONGLONG)seconds * 1000) { xrRequestExitSession(ses); exitRequested = true; }

        XrFrameState fs{XR_TYPE_FRAME_STATE}; XRCHECK(xrWaitFrame(ses, nullptr, &fs));
        XRCHECK(xrBeginFrame(ses, nullptr));
        XrViewLocateInfo vli{XR_TYPE_VIEW_LOCATE_INFO}; vli.viewConfigurationType = XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO;
        vli.displayTime = fs.predictedDisplayTime; vli.space = space;
        XrViewState vs{XR_TYPE_VIEW_STATE}; XrView views[2] = {{XR_TYPE_VIEW}, {XR_TYPE_VIEW}}; uint32_t nv = 2;
        XRCHECK(xrLocateViews(ses, &vli, &vs, 2, &nv, views));
        XrCompositionLayerProjectionView pv[2] = {{XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW}, {XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW}};
        float t = (GetTickCount64() - start) / 1000.0f;
        if (fs.shouldRender) {
            if (d12) r12.Begin();
            for (int e = 0; e < 2; e++) {
                uint32_t idx; XrSwapchainImageAcquireInfo ai{XR_TYPE_SWAPCHAIN_IMAGE_ACQUIRE_INFO}; XRCHECK(xrAcquireSwapchainImage(eyes[e].sc, &ai, &idx));
                XrSwapchainImageWaitInfo wi{XR_TYPE_SWAPCHAIN_IMAGE_WAIT_INFO}; wi.timeout = XR_INFINITE_DURATION; XRCHECK(xrWaitSwapchainImage(eyes[e].sc, &wi));
                if (d12) r12.Draw(eyes[e].rtv12[idx], eyes[e].w, eyes[e].h, t, load);
                else r11.Draw(eyes[e].rtv11[idx], eyes[e].w, eyes[e].h, t, load);
                if (d12 && e == 1) r12.End();
                XrSwapchainImageReleaseInfo ri{XR_TYPE_SWAPCHAIN_IMAGE_RELEASE_INFO}; XRCHECK(xrReleaseSwapchainImage(eyes[e].sc, &ri));
                pv[e].pose = views[e].pose; pv[e].fov = views[e].fov;
                pv[e].subImage.swapchain = eyes[e].sc; pv[e].subImage.imageRect = {{0, 0}, {(int32_t)eyes[e].w, (int32_t)eyes[e].h}};
            }
        }
        XrCompositionLayerProjection layer{XR_TYPE_COMPOSITION_LAYER_PROJECTION}; layer.space = space; layer.viewCount = 2; layer.views = pv;
        const XrCompositionLayerBaseHeader* layers[] = {(XrCompositionLayerBaseHeader*)&layer};
        XrFrameEndInfo fe{XR_TYPE_FRAME_END_INFO}; fe.displayTime = fs.predictedDisplayTime; fe.environmentBlendMode = XR_ENVIRONMENT_BLEND_MODE_OPAQUE;
        fe.layerCount = fs.shouldRender ? 1 : 0; fe.layers = layers;
        XRCHECK(xrEndFrame(ses, &fe));
        frames++;
    }
    if (d12) r12.Flush();
    printf("%d Frames\n", frames);
    xrDestroySession(ses); xrDestroyInstance(inst);
    return 0;
}

int main(int argc, char** argv) {
    setvbuf(stdout, nullptr, _IONBF, 0);
    if (argc < 3) { printf("Aufruf: vftest openvr|openxr d3d11|d3d12 [Sekunden] [Last]\n"); return 2; }
    bool xr = _stricmp(argv[1], "openxr") == 0, d12 = _stricmp(argv[2], "d3d12") == 0;
    int seconds = argc > 3 ? atoi(argv[3]) : 40; float load = argc > 4 ? (float)atof(argv[4]) : 120.0f;
    if (!xr && d12) return RunOpenVR12(seconds, load);
    if (xr) return RunOpenXR(d12, seconds, load);
    printf("OpenVR + D3D11: bitte vrtest.exe verwenden\n"); return 2;
}
