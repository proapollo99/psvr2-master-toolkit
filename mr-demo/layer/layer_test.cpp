// Selbsttest des Layers ohne Headset: eine nachgestellte Runtime mit echten D3D11- bzw. D3D12-Bildern
// (Software-Rasterizer), die Kamera liefert ein einfarbiges Pruefmuster.
#define MR_LAYER_TEST
#include "mr_layer.cpp"

#include <dxgi1_4.h>

namespace mrlayer {
bool g_cameraDelivers = true;

// Kalibrierung einer PSVR2: die Bildpruefungen laufen damit ueber den Weg "Rohbild selbst entzerren".
const char* const kTestCalibration =
    "cam0 = 381.30273 381.30273 506.32147 503.56845 4.409711089047186 8.948756610512019 -5.0099966760390555e-06 1.349996716484567e-07 3.6617496287948046 4.7177608873978 10.2603174080101 6.12428408249688 0 0 0 0 -0.0045441781501704215 0.0033254215831994157 0.3274524036880705 0.005760754893378123 9.295527489505022e-06 0.968746492618921 0.0365850259937588 0.000226867275250276\n"
    "cam1 = 383.4023 383.4023 505.1247 508.40475 4.409030574763504 8.951520168238744 4.388422773227458e-06 -2.639925500230021e-06 3.668772301900945 4.7177608873978 10.2603174080101 6.12428408249688 0 0 0 0 0.0026020629896058205 -0.0002458503064302943 0.3281178234866558 0.0057850192560116925 9.132493640958058e-06 0.968746492618921 0.0365850259937588 0.000226867275250276\n";

bool Layer::StartCamera() {
    camera::Calibration k[2];
    if (!camera::ParseCalibration(kTestCalibration, k)) return false;
    camera_->SetEye(0, {});
    camera_->SetEye(1, {});
    camera_->UseCalibration(k);
    if (!camera_->CreatePipeline(device_.Get()) || !camera_->CreateImage(device_.Get(), 512, 256)) return false;
    return true;
}

void Layer::UpdateCamera() {
    if (!g_cameraDelivers) return;
    std::vector<uint8_t> pattern(512 * 256 * 4, 255);
    for (size_t i = 0; i < 512 * 256; ++i) {
        pattern[i * 4] = 220;
        pattern[i * 4 + 1] = 200;
        pattern[i * 4 + 2] = 40;
    }
    camera_->Upload(context_.Get(), pattern.data());
}
}  // namespace mrlayer

using Microsoft::WRL::ComPtr;

namespace fake {

struct Chain {
    std::vector<ComPtr<ID3D11Texture2D>> d11;
    std::vector<ComPtr<ID3D12Resource>> d12;
    uint32_t width = 0, height = 0, next = 0, last = 0;
    bool alive = true;
};

ComPtr<ID3D11Device> device11;
ComPtr<ID3D12Device> device12;
std::vector<Chain> chains;
int spaces = 0, endCalls = 0;
bool rejectExtraLayer = false;
std::vector<const XrCompositionLayerBaseHeader*> layers;
XrCompositionLayerProjection ours{};
XrCompositionLayerProjectionView ourViews[2];

XrResult XRAPI_CALL EndFrame(XrSession, const XrFrameEndInfo* info) {
    ++endCalls;
    layers.assign(info->layers, info->layers + info->layerCount);
    ours = {};
    if (layers.size() >= 2 && layers[1]->type == XR_TYPE_COMPOSITION_LAYER_PROJECTION) {
        ours = *reinterpret_cast<const XrCompositionLayerProjection*>(layers[1]);
        ourViews[0] = ours.views[0];
        ourViews[1] = ours.views[1];
        if (rejectExtraLayer) return XR_ERROR_LAYER_INVALID;
    }
    return XR_SUCCESS;
}
XrResult XRAPI_CALL CreateSession(XrInstance, const XrSessionCreateInfo*, XrSession* session) {
    static uintptr_t next = 1;
    *session = reinterpret_cast<XrSession>(next++);
    return XR_SUCCESS;
}
XrResult XRAPI_CALL DestroySession(XrSession) { return XR_SUCCESS; }
XrResult XRAPI_CALL DestroyInstance(XrInstance) { return XR_SUCCESS; }
XrResult XRAPI_CALL EnumerateReferenceSpaces(XrSession, uint32_t capacity, uint32_t* count, XrReferenceSpaceType* types) {
    *count = 2;
    if (capacity >= 2) {
        types[0] = XR_REFERENCE_SPACE_TYPE_LOCAL;
        types[1] = XR_REFERENCE_SPACE_TYPE_STAGE;
    }
    return XR_SUCCESS;
}
XrResult XRAPI_CALL CreateReferenceSpace(XrSession, const XrReferenceSpaceCreateInfo*, XrSpace* space) {
    ++spaces;
    *space = reinterpret_cast<XrSpace>(uintptr_t{7});
    return XR_SUCCESS;
}
XrResult XRAPI_CALL DestroySpace(XrSpace) {
    --spaces;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL LocateViews(XrSession, const XrViewLocateInfo*, XrViewState* state, uint32_t, uint32_t* count,
                                XrView* views) {
    state->viewStateFlags = XR_VIEW_STATE_POSITION_VALID_BIT | XR_VIEW_STATE_ORIENTATION_VALID_BIT;
    *count = 2;
    for (int e = 0; e < 2; ++e) {
        views[e].pose = {{0, 0, 0, 1}, {e == 0 ? -0.032f : 0.032f, 1.7f, 0}};
        views[e].fov = {-0.8f, 0.8f, 0.8f, -0.8f};
    }
    return XR_SUCCESS;
}
XrResult XRAPI_CALL EnumerateFormats(XrSession, uint32_t capacity, uint32_t* count, int64_t* formats) {
    *count = 1;
    if (capacity >= 1) formats[0] = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL CreateSwapchain(XrSession, const XrSwapchainCreateInfo* info, XrSwapchain* handle) {
    Chain c;
    c.width = info->width;
    c.height = info->height;
    for (int i = 0; i < 3; ++i) {
        if (device12) {
            D3D12_HEAP_PROPERTIES heap{D3D12_HEAP_TYPE_DEFAULT};
            D3D12_RESOURCE_DESC desc{};
            desc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
            desc.Width = info->width;
            desc.Height = info->height;
            desc.DepthOrArraySize = desc.MipLevels = 1;
            desc.Format = DXGI_FORMAT_R8G8B8A8_TYPELESS;
            desc.SampleDesc.Count = 1;
            desc.Flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
            ComPtr<ID3D12Resource> texture;
            if (FAILED(device12->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc,
                    D3D12_RESOURCE_STATE_RENDER_TARGET, nullptr, IID_PPV_ARGS(&texture)))) return XR_ERROR_RUNTIME_FAILURE;
            c.d12.push_back(texture);
        } else {
            D3D11_TEXTURE2D_DESC desc{};
            desc.Width = info->width;
            desc.Height = info->height;
            desc.MipLevels = desc.ArraySize = desc.SampleDesc.Count = 1;
            desc.Format = DXGI_FORMAT_R8G8B8A8_TYPELESS;  // wie SteamVR
            desc.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
            ComPtr<ID3D11Texture2D> texture;
            if (FAILED(device11->CreateTexture2D(&desc, nullptr, &texture))) return XR_ERROR_RUNTIME_FAILURE;
            c.d11.push_back(texture);
        }
    }
    chains.push_back(c);
    *handle = reinterpret_cast<XrSwapchain>(uintptr_t{chains.size()});
    return XR_SUCCESS;
}
Chain& At(XrSwapchain handle) { return chains[reinterpret_cast<uintptr_t>(handle) - 1]; }
XrResult XRAPI_CALL DestroySwapchain(XrSwapchain handle) {
    At(handle).d11.clear();
    At(handle).d12.clear();
    At(handle).alive = false;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL EnumerateImages(XrSwapchain handle, uint32_t capacity, uint32_t* count,
                                    XrSwapchainImageBaseHeader* images) {
    *count = 3;
    if (capacity < 3) return XR_SUCCESS;
    Chain& c = At(handle);
    for (uint32_t i = 0; i < 3; ++i) {
        if (device12) reinterpret_cast<XrSwapchainImageD3D12KHR*>(images)[i].texture = c.d12[i].Get();
        else reinterpret_cast<XrSwapchainImageD3D11KHR*>(images)[i].texture = c.d11[i].Get();
    }
    return XR_SUCCESS;
}
XrResult XRAPI_CALL Acquire(XrSwapchain handle, const XrSwapchainImageAcquireInfo*, uint32_t* index) {
    *index = At(handle).last = At(handle).next++ % 3;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL Wait(XrSwapchain, const XrSwapchainImageWaitInfo*) { return XR_SUCCESS; }
XrResult XRAPI_CALL Release(XrSwapchain, const XrSwapchainImageReleaseInfo*) { return XR_SUCCESS; }

XrResult XRAPI_CALL GetProc(XrInstance, const char* name, PFN_xrVoidFunction* function) {
    const struct {
        const char* name;
        PFN_xrVoidFunction function;
    } table[] = {
#define MR_FAKE(n, f) {#n, reinterpret_cast<PFN_xrVoidFunction>(f)}
        MR_FAKE(xrDestroyInstance, DestroyInstance), MR_FAKE(xrCreateSession, CreateSession),
        MR_FAKE(xrDestroySession, DestroySession), MR_FAKE(xrEndFrame, EndFrame),
        MR_FAKE(xrEnumerateReferenceSpaces, EnumerateReferenceSpaces),
        MR_FAKE(xrCreateReferenceSpace, CreateReferenceSpace), MR_FAKE(xrDestroySpace, DestroySpace),
        MR_FAKE(xrLocateViews, LocateViews), MR_FAKE(xrEnumerateSwapchainFormats, EnumerateFormats),
        MR_FAKE(xrCreateSwapchain, CreateSwapchain), MR_FAKE(xrDestroySwapchain, DestroySwapchain),
        MR_FAKE(xrEnumerateSwapchainImages, EnumerateImages), MR_FAKE(xrAcquireSwapchainImage, Acquire),
        MR_FAKE(xrWaitSwapchainImage, Wait), MR_FAKE(xrReleaseSwapchainImage, Release)};
#undef MR_FAKE
    for (const auto& entry : table) {
        if (std::strcmp(entry.name, name) == 0) {
            *function = entry.function;
            return XR_SUCCESS;
        }
    }
    *function = nullptr;
    return XR_ERROR_FUNCTION_UNSUPPORTED;
}

XrResult XRAPI_CALL CreateInstance(const XrInstanceCreateInfo*, const XrApiLayerCreateInfo*, XrInstance* instance) {
    *instance = reinterpret_cast<XrInstance>(uintptr_t{1});
    return XR_SUCCESS;
}

// Pixel (RGBA) aus dem zuletzt gezeichneten Bild eines Auges.
std::vector<uint8_t> Pixel(XrSwapchain handle, uint32_t x, uint32_t y, ID3D12CommandQueue* queue) {
    Chain& c = At(handle);
    std::vector<uint8_t> out(4, 0);
    if (!device12) {
        ComPtr<ID3D11DeviceContext> context;
        device11->GetImmediateContext(&context);
        D3D11_TEXTURE2D_DESC desc{};
        c.d11[c.last]->GetDesc(&desc);
        desc.Usage = D3D11_USAGE_STAGING;
        desc.BindFlags = 0;
        desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        ComPtr<ID3D11Texture2D> staging;
        device11->CreateTexture2D(&desc, nullptr, &staging);
        context->CopyResource(staging.Get(), c.d11[c.last].Get());
        D3D11_MAPPED_SUBRESOURCE map{};
        if (SUCCEEDED(context->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &map))) {
            std::memcpy(out.data(), static_cast<uint8_t*>(map.pData) + y * map.RowPitch + x * 4, 4);
            context->Unmap(staging.Get(), 0);
        }
        return out;
    }
    ID3D12Resource* texture = c.d12[c.last].Get();
    const D3D12_RESOURCE_DESC desc = texture->GetDesc();
    D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint{};
    UINT64 size = 0;
    device12->GetCopyableFootprints(&desc, 0, 1, 0, &footprint, nullptr, nullptr, &size);
    D3D12_HEAP_PROPERTIES heap{D3D12_HEAP_TYPE_READBACK};
    D3D12_RESOURCE_DESC buffer{};
    buffer.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
    buffer.Width = size;
    buffer.Height = buffer.DepthOrArraySize = buffer.MipLevels = 1;
    buffer.SampleDesc.Count = 1;
    buffer.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
    ComPtr<ID3D12Resource> readback;
    ComPtr<ID3D12CommandAllocator> allocator;
    ComPtr<ID3D12GraphicsCommandList> list;
    ComPtr<ID3D12Fence> fence;
    if (FAILED(device12->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &buffer, D3D12_RESOURCE_STATE_COPY_DEST,
                                                 nullptr, IID_PPV_ARGS(&readback))) ||
        FAILED(device12->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&allocator))) ||
        FAILED(device12->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, allocator.Get(), nullptr,
                                           IID_PPV_ARGS(&list))) ||
        FAILED(device12->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence)))) {
        return out;
    }
    D3D12_RESOURCE_BARRIER barrier{};
    barrier.Transition = {texture, D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES, D3D12_RESOURCE_STATE_RENDER_TARGET,
                          D3D12_RESOURCE_STATE_COPY_SOURCE};
    list->ResourceBarrier(1, &barrier);
    D3D12_TEXTURE_COPY_LOCATION to{}, from{};
    to.pResource = readback.Get();
    to.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
    to.PlacedFootprint = footprint;
    from.pResource = texture;
    from.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
    list->CopyTextureRegion(&to, 0, 0, 0, &from, nullptr);
    std::swap(barrier.Transition.StateBefore, barrier.Transition.StateAfter);
    list->ResourceBarrier(1, &barrier);
    list->Close();
    ID3D12CommandList* lists[] = {list.Get()};
    queue->ExecuteCommandLists(1, lists);
    queue->Signal(fence.Get(), 1);
    while (fence->GetCompletedValue() < 1) Sleep(1);
    uint8_t* data = nullptr;
    if (SUCCEEDED(readback->Map(0, nullptr, reinterpret_cast<void**>(&data)))) {
        std::memcpy(out.data(), data + y * footprint.Footprint.RowPitch + x * 4, 4);
        readback->Unmap(0, nullptr);
    }
    return out;
}

}  // namespace fake

int main() {
    bool ok = true;
    auto check = [&](const char* name, bool good) {
        std::printf("%s %s\n", good ? "OK    " : "FEHLER", name);
        ok = ok && good;
    };

    const std::filesystem::path folder =
        std::filesystem::temp_directory_path() / (L"mr_layer_test_" + std::to_wstring(GetCurrentProcessId()));
    std::filesystem::create_directories(folder);
    const std::filesystem::path ini = folder / L"mr_region.ini";
    SetEnvironmentVariableW(L"MR_REGION_INI", ini.c_str());
    const std::string window = "allowed_apps = Mr_Layer_Test.exe\nmode = window\n[region1]\ntype = window\nx=0.5\ny=0.5\nwidth=0.4\nheight=0.4\nfeather=0\n";
    auto configure = [&](const std::string& text) {
        Sleep(20);  // neuer Zeitstempel
        region::WriteText(ini, text);
        mrlayer::State().nextConfigCheck = {};
    };
    configure(window);

    {
        camera::Calibration k[2];
        check("Kalibrierung wird gelesen", camera::ParseCalibration(mrlayer::kTestCalibration, k));
        check("Kalibrierung mit nur einer Kamera abgelehnt", !camera::ParseCalibration("cam0 = 1 2 3", k) && !camera::ParseCalibration("", k));
        const double soll[4][4] = {{0, 0, 0.497099875, 0.493932796}, {0.5, -0.3, 0.667915794, 0.391444706},
                                   {-1.5, 1.0, 0.158927932, 0.719370727}, {3.0, 0.5, 0.967315887, 0.572292231}};
        camera::ParseCalibration(mrlayer::kTestCalibration, k);
        bool gleich = true;
        for (const auto& s : soll) {
            double u = 0, v = 0;
            gleich = gleich && camera::RawFromRay(k[0], s[0], s[1], u, v) && std::fabs(u - s[2]) < 1e-6 && std::fabs(v - s[3]) < 1e-6;
        }
        check("Entzerrung stimmt mit dem Handtracking ueberein", gleich);
        double u = 0, v = 0;
        check("Strahl ausserhalb wird abgelehnt", !camera::RawFromRay(k[0], 4.0, 0.0, u, v));
        const float eyes[2][4] = {{0.5f, 0.5f, 0.5f, 0.5f}, {0.5f, 0.5f, 0.5f, 0.5f}};
        const auto lut = camera::BuildLut(k, eyes);
        const size_t mitte = (static_cast<size_t>(256) * 1024 + 512 + 256) * 2;  // rechtes Auge, Bildmitte
        camera::RawFromRay(k[1], 1.0 / 512, 1.0 / 512, u, v);
        check("Tabelle: rechtes Auge an der richtigen Stelle", std::fabs(lut[mitte] / 65535.0 * 2 - 0.5 - u) < 1e-4 &&
                                                                   std::fabs(lut[mitte + 1] / 65535.0 * 2 - 0.5 - v) < 1e-4);
    }

    check("Zugriffsfehler wird abgefangen", !mrlayer::Guard([] { *static_cast<volatile int*>(nullptr) = 1; }) &&
                                                mrlayer::Guard([] {}));

    // ---- Anmeldung beim Loader ----
    XrNegotiateLoaderInfo loader{XR_LOADER_INTERFACE_STRUCT_LOADER_INFO, XR_LOADER_INFO_STRUCT_VERSION,
                                 sizeof(XrNegotiateLoaderInfo), 1, XR_CURRENT_LOADER_API_LAYER_VERSION,
                                 XR_MAKE_VERSION(1, 0, 0), XR_MAKE_VERSION(1, 1, 99)};
    XrNegotiateApiLayerRequest request{XR_LOADER_INTERFACE_STRUCT_API_LAYER_REQUEST, XR_API_LAYER_INFO_STRUCT_VERSION,
                                       sizeof(XrNegotiateApiLayerRequest)};
    check("fremder Layer-Name abgelehnt", XR_FAILED(MrNegotiate(&loader, "XR_APILAYER_other", &request)));
    check("Anmeldung", XR_SUCCEEDED(MrNegotiate(&loader, mrlayer::kLayerName, &request)) && request.createApiLayerInstance);

    XrApiLayerNextInfo nextInfo{XR_LOADER_INTERFACE_STRUCT_API_LAYER_NEXT_INFO, XR_API_LAYER_NEXT_INFO_STRUCT_VERSION,
                                sizeof(XrApiLayerNextInfo)};
    nextInfo.nextGetInstanceProcAddr = fake::GetProc;
    nextInfo.nextCreateApiLayerInstance = fake::CreateInstance;
    XrApiLayerCreateInfo layerInfo{XR_LOADER_INTERFACE_STRUCT_API_LAYER_CREATE_INFO,
                                   XR_API_LAYER_CREATE_INFO_STRUCT_VERSION, sizeof(XrApiLayerCreateInfo)};
    layerInfo.nextInfo = &nextInfo;
    XrInstanceCreateInfo instanceInfo{XR_TYPE_INSTANCE_CREATE_INFO};
    XrInstance instance = XR_NULL_HANDLE;
    check("Instanz", XR_SUCCEEDED(request.createApiLayerInstance(&instanceInfo, &layerInfo, &instance)));
    auto proc = [&](const char* name) {
        PFN_xrVoidFunction f = nullptr;
        request.getInstanceProcAddr(instance, name, &f);
        return f;
    };
    const auto createSession = reinterpret_cast<PFN_xrCreateSession>(proc("xrCreateSession"));
    const auto destroySession = reinterpret_cast<PFN_xrDestroySession>(proc("xrDestroySession"));
    const auto endFrame = reinterpret_cast<PFN_xrEndFrame>(proc("xrEndFrame"));
    const auto destroyInstance = reinterpret_cast<PFN_xrDestroyInstance>(proc("xrDestroyInstance"));
    check("Funktionen eingehaengt", createSession && endFrame && createSession != fake::CreateSession &&
                                        endFrame != fake::EndFrame);

    // Bild eines Spiels: Stereoebene und davor eine Anzeige.
    XrCompositionLayerProjectionView gameViews[2] = {{XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW},
                                                     {XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW}};
    gameViews[0].subImage.imageRect.extent = gameViews[1].subImage.imageRect.extent = {640, 640};
    XrCompositionLayerProjection gameProjection{XR_TYPE_COMPOSITION_LAYER_PROJECTION};
    gameProjection.viewCount = 2;
    gameProjection.views = gameViews;
    XrCompositionLayerQuad quad{XR_TYPE_COMPOSITION_LAYER_QUAD};
    const XrCompositionLayerBaseHeader* gameLayers[] = {
        reinterpret_cast<const XrCompositionLayerBaseHeader*>(&gameProjection),
        reinterpret_cast<const XrCompositionLayerBaseHeader*>(&quad)};
    XrFrameEndInfo frame{XR_TYPE_FRAME_END_INFO};
    frame.displayTime = 1000;
    frame.environmentBlendMode = XR_ENVIRONMENT_BLEND_MODE_OPAQUE;
    frame.layerCount = 2;
    frame.layers = gameLayers;

    auto untouched = [&](XrSession session) {
        endFrame(session, &frame);
        return fake::layers.size() == 2 && fake::layers[0] == gameLayers[0] && fake::layers[1] == gameLayers[1];
    };
    auto picture = [&](XrSession session, ID3D12CommandQueue* queue, const char* what) {
        const XrResult result = endFrame(session, &frame);
        const bool placed = XR_SUCCEEDED(result) && fake::layers.size() == 3 && fake::layers[0] == gameLayers[0] &&
                            fake::layers[2] == gameLayers[1] &&
                            fake::ours.layerFlags == XR_COMPOSITION_LAYER_BLEND_TEXTURE_SOURCE_ALPHA_BIT &&
                            fake::ours.viewCount == 2;
        check((std::string(what) + ": Ebene hinter dem Stereobild eingefuegt").c_str(), placed);
        if (!placed) return;
        for (int e = 0; e < 2; ++e) {
            const XrSwapchain chain = fake::ourViews[e].subImage.swapchain;
            const auto middle = fake::Pixel(chain, 320, 320, queue);
            const auto corner = fake::Pixel(chain, 20, 20, queue);
            check((std::string(what) + ": Mitte zeigt die Kamera").c_str(),
                  middle[0] > 180 && middle[1] > 160 && middle[2] < 90 && middle[3] == 255);
            check((std::string(what) + ": ausserhalb durchsichtig").c_str(), corner[3] == 0 && corner[0] == 0);
        }
    };

    // ---- D3D11 ----
    check("D3D11-Testgeraet", SUCCEEDED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, nullptr, 0,
                                                          D3D11_SDK_VERSION, &fake::device11, nullptr, nullptr)));
    XrGraphicsBindingD3D11KHR binding11{XR_TYPE_GRAPHICS_BINDING_D3D11_KHR};
    binding11.device = fake::device11.Get();
    XrSessionCreateInfo sessionInfo{XR_TYPE_SESSION_CREATE_INFO};
    sessionInfo.next = &binding11;
    XrSession session = XR_NULL_HANDLE;
    check("D3D11-Sitzung", XR_SUCCEEDED(createSession(instance, &sessionInfo, &session)) && fake::spaces == 1);

    // Zustand des Spiels, der nach xrEndFrame noch derselbe sein muss.
    ComPtr<ID3D11DeviceContext> gameContext;
    fake::device11->GetImmediateContext(&gameContext);
    const D3D11_VIEWPORT gameViewport{1, 2, 33, 44, 0, 1};
    gameContext->RSSetViewports(1, &gameViewport);
    gameContext->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_LINELIST);

    picture(session, nullptr, "D3D11");
    D3D11_VIEWPORT after{};
    UINT count = 1;
    gameContext->RSGetViewports(&count, &after);
    D3D11_PRIMITIVE_TOPOLOGY topology{};
    gameContext->IAGetPrimitiveTopology(&topology);
    check("D3D11-Zustand des Spiels unveraendert",
          count == 1 && std::memcmp(&after, &gameViewport, sizeof(after)) == 0 &&
              topology == D3D11_PRIMITIVE_TOPOLOGY_LINELIST);

    configure("enabled = false\n" + window);
    check("enabled = false reicht durch", untouched(session));
    configure("mode = off\n");
    check("mode = off reicht durch", untouched(session));
    configure(window + "enabled = false\n");
    check("ohne aktive Aussparung reicht durch", untouched(session));
    configure("allowed_apps = spiel.exe; anderes.exe\n" + window.substr(window.find("\n") + 1));
    check("Programm nicht in allowed_apps: reicht durch", untouched(session));
    configure(window.substr(window.find("\n") + 1));
    check("ohne allowed_apps: reicht durch", untouched(session));
    configure(window);

    std::vector<const XrCompositionLayerBaseHeader*> full(mrlayer::kMaxLayers, gameLayers[0]);
    frame.layers = full.data();
    frame.layerCount = static_cast<uint32_t>(full.size());
    endFrame(session, &frame);
    check("volle Ebenenliste bleibt unangetastet", fake::layers.size() == full.size());
    frame.layers = gameLayers;
    frame.layerCount = 2;

    mrlayer::g_cameraDelivers = false;
    Sleep(600);
    check("veraltetes Kamerabild wird nicht gezeigt", untouched(session));
    mrlayer::g_cameraDelivers = true;
    picture(session, nullptr, "D3D11 nach Kamerapause");

    fake::rejectExtraLayer = true;
    fake::endCalls = 0;
    const XrResult retried = endFrame(session, &frame);
    check("abgelehnte Ebene: Spielbild wird ohne sie wiederholt",
          XR_SUCCEEDED(retried) && fake::endCalls == 2 && fake::layers.size() == 2);
    fake::rejectExtraLayer = false;
    check("danach bleibt der Layer aus", untouched(session));

    check("D3D11-Sitzung beendet", XR_SUCCEEDED(destroySession(session)) && fake::spaces == 0 &&
                                       !fake::chains[0].alive && !fake::chains[1].alive);
    gameContext.Reset();
    fake::device11.Reset();

    // ---- D3D12 ----
    ComPtr<IDXGIFactory4> factory;
    ComPtr<IDXGIAdapter> warp;
    ComPtr<ID3D12CommandQueue> queue;
    D3D12_COMMAND_QUEUE_DESC queueDesc{};
    const bool have12 = SUCCEEDED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))) &&
                        SUCCEEDED(factory->EnumWarpAdapter(IID_PPV_ARGS(&warp))) &&
                        SUCCEEDED(D3D12CreateDevice(warp.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&fake::device12))) &&
                        SUCCEEDED(fake::device12->CreateCommandQueue(&queueDesc, IID_PPV_ARGS(&queue)));
    check("D3D12-Testgeraet", have12);
    if (have12) {
        XrGraphicsBindingD3D12KHR binding12{XR_TYPE_GRAPHICS_BINDING_D3D12_KHR};
        binding12.device = fake::device12.Get();
        binding12.queue = queue.Get();
        sessionInfo.next = &binding12;
        check("D3D12-Sitzung", XR_SUCCEEDED(createSession(instance, &sessionInfo, &session)) && fake::spaces == 1);
        picture(session, queue.Get(), "D3D12");
        picture(session, queue.Get(), "D3D12 zweites Bild");
        check("D3D12-Sitzung beendet", XR_SUCCEEDED(destroySession(session)) && fake::spaces == 0);
    }

    // ---- andere Grafikschnittstelle ----
    sessionInfo.next = nullptr;
    check("unbekannte Grafikschnittstelle: Sitzung klappt", XR_SUCCEEDED(createSession(instance, &sessionInfo, &session)));
    check("und alles wird durchgereicht", untouched(session));
    destroySession(session);
    check("Instanz beendet", XR_SUCCEEDED(destroyInstance(instance)));

    std::string status;
    check("Statusdatei geschrieben", region::ReadText(folder / L"mr_status.ini", status) &&
                                         status.find("schema_version = 1") != std::string::npos &&
                                         status.find("state = closed") != std::string::npos);
    std::error_code ec;
    check("Protokoll geschrieben", std::filesystem::file_size(folder / L"mr_layer.log", ec) > 0 && !ec);
    std::filesystem::remove_all(folder, ec);  // eigener Testordner

    std::printf("%s\n", ok ? "Layer-Test bestanden." : "Layer-Test FEHLGESCHLAGEN.");
    return ok ? 0 : 1;
}
