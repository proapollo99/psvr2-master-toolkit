// Gemeinsamer Kern von Demo und Layer: Matrizen, Formen und die Masken der Aussparungen.
#pragma once

#include <windows.h>
#include <d3d11.h>
#include <d3dcompiler.h>
#include <wrl/client.h>

#include <openxr/openxr.h>

#include "region_config.h"

#include <cmath>
#include <cstring>
#include <vector>

namespace mr {

using Microsoft::WRL::ComPtr;

struct Mat4 {
    float m[16];
};

inline Mat4 Identity() {
    Mat4 r{};
    r.m[0] = r.m[5] = r.m[10] = r.m[15] = 1.0f;
    return r;
}

inline Mat4 Multiply(const Mat4& a, const Mat4& b) {
    Mat4 r{};
    for (int c = 0; c < 4; ++c) {
        for (int row = 0; row < 4; ++row) {
            float s = 0.0f;
            for (int k = 0; k < 4; ++k) s += a.m[k * 4 + row] * b.m[c * 4 + k];
            r.m[c * 4 + row] = s;
        }
    }
    return r;
}

inline Mat4 ModelMatrix(const XrPosef& pose, const XrVector3f& scale) {
    const float x = pose.orientation.x, y = pose.orientation.y;
    const float z = pose.orientation.z, w = pose.orientation.w;
    Mat4 r = Identity();
    r.m[0] = (1 - 2 * (y * y + z * z)) * scale.x;
    r.m[1] = (2 * (x * y + z * w)) * scale.x;
    r.m[2] = (2 * (x * z - y * w)) * scale.x;
    r.m[4] = (2 * (x * y - z * w)) * scale.y;
    r.m[5] = (1 - 2 * (x * x + z * z)) * scale.y;
    r.m[6] = (2 * (y * z + x * w)) * scale.y;
    r.m[8] = (2 * (x * z + y * w)) * scale.z;
    r.m[9] = (2 * (y * z - x * w)) * scale.z;
    r.m[10] = (1 - 2 * (x * x + y * y)) * scale.z;
    r.m[12] = pose.position.x;
    r.m[13] = pose.position.y;
    r.m[14] = pose.position.z;
    return r;
}

inline Mat4 ViewMatrix(const XrPosef& pose) {
    const Mat4 mdl = ModelMatrix(pose, {1.0f, 1.0f, 1.0f});
    Mat4 r = Identity();
    for (int c = 0; c < 3; ++c)
        for (int row = 0; row < 3; ++row) r.m[c * 4 + row] = mdl.m[row * 4 + c];
    const float tx = pose.position.x, ty = pose.position.y, tz = pose.position.z;
    r.m[12] = -(r.m[0] * tx + r.m[4] * ty + r.m[8] * tz);
    r.m[13] = -(r.m[1] * tx + r.m[5] * ty + r.m[9] * tz);
    r.m[14] = -(r.m[2] * tx + r.m[6] * ty + r.m[10] * tz);
    return r;
}

inline Mat4 ProjectionFov(const XrFovf& fov, float nearZ, float farZ) {
    const float tanL = std::tan(fov.angleLeft), tanR = std::tan(fov.angleRight);
    const float tanU = std::tan(fov.angleUp), tanD = std::tan(fov.angleDown);
    const float w = tanR - tanL;
    const float h = tanU - tanD;
    Mat4 r{};
    r.m[0] = 2.0f / w;
    r.m[5] = 2.0f / h;
    r.m[8] = (tanR + tanL) / w;
    r.m[9] = (tanU + tanD) / h;
    r.m[10] = -farZ / (farZ - nearZ);
    r.m[11] = -1.0f;
    r.m[14] = -(farZ * nearZ) / (farZ - nearZ);
    return r;
}

// Kleinstes Blickfeld, das beide Augen umschliesst: Fenster liegen darin, damit sie nicht doppelt erscheinen.
inline XrFovf UnionFov(const XrFovf& a, const XrFovf& b) {
    return {std::fmin(a.angleLeft, b.angleLeft), std::fmax(a.angleRight, b.angleRight), std::fmax(a.angleUp, b.angleUp),
            std::fmin(a.angleDown, b.angleDown)};
}

// Liegt der Kopf kaum ueber dem Nullpunkt, ist dieser nicht der echte Boden: dann Augenhoehe abziehen.
float AutoFloor(bool stageSpace, float headY) {
    constexpr float kEyeHeight = 1.6f;
    return stageSpace && headY > 0.5f ? 0.0f : headY - kEyeHeight;
}

struct Vertex {
    float pos[3];
    float nrm[3];
};

inline std::vector<Vertex> BuildCube() {
    const float n[6][3] = {{1, 0, 0}, {-1, 0, 0}, {0, 1, 0}, {0, -1, 0}, {0, 0, 1}, {0, 0, -1}};
    const float u[6][3] = {{0, 0, -1}, {0, 0, 1}, {1, 0, 0}, {1, 0, 0}, {1, 0, 0}, {-1, 0, 0}};
    const float v[6][3] = {{0, 1, 0}, {0, 1, 0}, {0, 0, -1}, {0, 0, 1}, {0, 1, 0}, {0, 1, 0}};
    const int corner[6][2] = {{-1, -1}, {1, -1}, {1, 1}, {-1, -1}, {1, 1}, {-1, 1}};
    std::vector<Vertex> out;
    out.reserve(36);
    for (int f = 0; f < 6; ++f) {
        for (const auto& c : corner) {
            Vertex vt{};
            for (int a = 0; a < 3; ++a) {
                vt.pos[a] = 0.5f * n[f][a] + 0.5f * c[0] * u[f][a] + 0.5f * c[1] * v[f][a];
                vt.nrm[a] = n[f][a];
            }
            out.push_back(vt);
        }
    }
    return out;
}

// Kugel mit Durchmesser 1 (wird je Achse gestreckt, also auch Ellipsoid).
inline std::vector<Vertex> BuildSphere() {
    constexpr int kSlices = 32, kStacks = 20;
    constexpr float kPi = 3.14159265f;
    auto at = [](int slice, int stack) {
        const float a = 2.0f * kPi * slice / kSlices, b = kPi * stack / kStacks;
        Vertex v{};
        v.nrm[0] = std::sin(b) * std::cos(a);
        v.nrm[1] = std::cos(b);
        v.nrm[2] = std::sin(b) * std::sin(a);
        for (int i = 0; i < 3; ++i) v.pos[i] = 0.5f * v.nrm[i];
        return v;
    };
    std::vector<Vertex> out;
    out.reserve(kSlices * kStacks * 6);
    for (int s = 0; s < kSlices; ++s) {
        for (int t = 0; t < kStacks; ++t) {
            for (const Vertex& v : {at(s, t), at(s + 1, t), at(s + 1, t + 1), at(s, t), at(s + 1, t + 1), at(s, t + 1)}) {
                out.push_back(v);
            }
        }
    }
    return out;
}

inline const char* kMaskShaderSource = R"HLSL(
cbuffer Mask : register(b0) {
    float4x4 mvp;      // nur Raumformen
    float4 rect;       // Mitte x/y, halbe Breite/Hoehe
    float4 uvXform;    // Versatz x/y, Faktor x/y: Pixel -> gemeinsames Blickfeld beider Augen
    float4 params;     // Federkante, invertieren, Bildbreite, Bildhoehe
    float4 color;      // Rahmenfarbe (Alpha 0 = Maske)
    float4 shape;      // Ellipse (0/1), Rahmenbreite, Anzahl Eckpunkte der eigenen Form (0 = keine)
    float4 poly[8];    // eigene Form: je Eintrag zwei Punkte (xy, zw), relativ zur Mitte im Einheitsquadrat
};
float2 PolyPoint(int i) { return (i & 1) ? poly[i >> 1].zw : poly[i >> 1].xy; }
// Vorzeichenbehafteter Abstand zur eigenen Form (negativ innen), im Anteil des Blickfelds; Gerade-ungerade-Regel.
float PolyDist(float2 uv) {
    int n = (int)shape.z;
    float2 size = rect.zw * 2.0;
    float best = 1e9;
    bool inside = false;
    [loop] for (int i = 0, j = n - 1; i < n; j = i++) {
        float2 a = rect.xy + PolyPoint(j) * size, b = rect.xy + PolyPoint(i) * size;
        float2 e = b - a, w = uv - a;
        float t = dot(e, e) > 0 ? saturate(dot(w, e) / dot(e, e)) : 0;
        best = min(best, length(w - e * t));
        if ((a.y > uv.y) != (b.y > uv.y) && uv.x < (b.x - a.x) * (uv.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
    }
    return inside ? -best : best;
}
float4 VSScreen(uint id : SV_VertexID) : SV_POSITION {
    float2 p = float2((id << 1) & 2, id & 2);
    return float4(p * float2(2, -2) + float2(-1, 1), 0, 1);
}
float4 PSScreen(float4 pos : SV_POSITION) : SV_TARGET {
    float2 uv = uvXform.xy + pos.xy / params.zw * uvXform.zw;
    float dist;
    if (shape.z > 2.5) {
        dist = PolyDist(uv);
    } else if (shape.x > 0.5) {
        dist = (length((uv - rect.xy) / rect.zw) - 1.0) * min(rect.z, rect.w);
    } else {
        float2 d = abs(uv - rect.xy) - rect.zw;
        dist = max(d.x, d.y);
    }
    if (color.a > 0) {  // Rahmen im Bearbeitungsmodus (premultiplied)
        return abs(dist) < shape.y ? float4(color.rgb * color.a, color.a) : float4(0, 0, 0, 0);
    }
    float f = max(params.x, 0.00001);
    float mask = 1.0 - smoothstep(-f, f, dist);
    if (params.y > 0.5) mask = 1.0 - mask;
    return float4(0, 0, 0, mask);
}
float4 VSMesh(float3 pos : POSITION) : SV_POSITION { return mul(mvp, float4(pos, 1.0)); }
float4 PSMesh() : SV_TARGET {
    return color.a > 0 ? float4(color.rgb * color.a, color.a) : float4(0, 0, 0, 1);
}
)HLSL";

struct MaskConstants {
    Mat4 mvp;
    float rect[4];
    float uvXform[4];
    float params[4];
    float color[4];
    float shape[4];
    float poly[32];
};
static_assert(sizeof(MaskConstants) % 16 == 0, "Konstantenpuffer muss ein Vielfaches von 16 Byte sein");

// Alles, was ein Auge zum Zeichnen der Masken braucht.
struct ViewInfo {
    XrFovf fov{}, unionFov{};
    Mat4 viewProj{};
    float width = 1.0f, height = 1.0f;
    float floorY = 0.0f;
};

// Wo erscheint eine am Raumpunkt festgelegte Form in diesem Auge? Ein Schild, das dem Punkt zugewandt bleibt:
// Mitte = Bildpunkt des Raumpunkts, Groesse umgekehrt zur Tiefe (bei anchorDist wie gespeichert). false: hinter
// dem Kopf oder zu nah. Alle anderen Formen (und noch nicht festgelegte) bleiben unveraendert am Kopf.
inline bool Place(const region::Region& r, const ViewInfo& view, region::Region& out) {
    out = r;
    if (!r.world || !r.hasAnchor || region::Spatial(r.shape)) return true;
    const float p[4] = {r.ax, r.ay + view.floorY, r.az, 1.0f};
    float clip[4];
    for (int row = 0; row < 4; ++row) {
        clip[row] = 0.0f;
        for (int c = 0; c < 4; ++c) clip[row] += view.viewProj.m[c * 4 + row] * p[c];
    }
    if (!(clip[3] > 0.1f)) return false;  // auch NaN
    const float refL = std::tan(view.unionFov.angleLeft), refR = std::tan(view.unionFov.angleRight);
    const float refU = std::tan(view.unionFov.angleUp), refD = std::tan(view.unionFov.angleDown);
    const float tanL = std::tan(view.fov.angleLeft), tanR = std::tan(view.fov.angleRight);
    const float tanU = std::tan(view.fov.angleUp), tanD = std::tan(view.fov.angleDown);
    const float fx = 0.5f * clip[0] / clip[3] + 0.5f, fy = 0.5f - 0.5f * clip[1] / clip[3];  // Anteil im Auge, y von oben
    out.x = ((tanL - refL) + fx * (tanR - tanL)) / (refR - refL);
    out.y = ((refU - tanU) + fy * (tanU - tanD)) / (refU - refD);
    const float scale = std::clamp(r.anchorDist / clip[3], 0.05f, 20.0f);
    out.width = r.width * scale;
    out.height = r.height * scale;
    out.feather = std::min(0.5f, r.feather * scale);
    return std::isfinite(out.x) && std::isfinite(out.y);
}

// Setzt Viewport, Raster-, Blend- und Tiefenzustand selbst; Ziel und Tiefenpuffer bindet der Aufrufer.
class RegionMask {
public:
    bool Create(ID3D11Device* device) {
        auto compile = [](const char* entry, const char* target, ComPtr<ID3DBlob>& blob) {
            ComPtr<ID3DBlob> log;
            return SUCCEEDED(D3DCompile(kMaskShaderSource, std::strlen(kMaskShaderSource), "mask.hlsl", nullptr,
                                        nullptr, entry, target, 0, 0, &blob, &log));
        };
        ComPtr<ID3DBlob> vsScreen, psScreen, vsMesh, psMesh;
        if (!compile("VSScreen", "vs_5_0", vsScreen) || !compile("PSScreen", "ps_5_0", psScreen) ||
            !compile("VSMesh", "vs_5_0", vsMesh) || !compile("PSMesh", "ps_5_0", psMesh)) {
            return false;
        }
        if (FAILED(device->CreateVertexShader(vsScreen->GetBufferPointer(), vsScreen->GetBufferSize(), nullptr, &vsScreen_)) ||
            FAILED(device->CreatePixelShader(psScreen->GetBufferPointer(), psScreen->GetBufferSize(), nullptr, &psScreen_)) ||
            FAILED(device->CreateVertexShader(vsMesh->GetBufferPointer(), vsMesh->GetBufferSize(), nullptr, &vsMesh_)) ||
            FAILED(device->CreatePixelShader(psMesh->GetBufferPointer(), psMesh->GetBufferSize(), nullptr, &psMesh_))) {
            return false;
        }
        const D3D11_INPUT_ELEMENT_DESC il[] = {
            {"POSITION", 0, DXGI_FORMAT_R32G32B32_FLOAT, 0, 0, D3D11_INPUT_PER_VERTEX_DATA, 0}};
        if (FAILED(device->CreateInputLayout(il, 1, vsMesh->GetBufferPointer(), vsMesh->GetBufferSize(), &layout_))) {
            return false;
        }
        std::vector<Vertex> mesh = BuildCube();
        cubeCount_ = static_cast<UINT>(mesh.size());
        const std::vector<Vertex> sphere = BuildSphere();
        sphereCount_ = static_cast<UINT>(sphere.size());
        mesh.insert(mesh.end(), sphere.begin(), sphere.end());
        D3D11_BUFFER_DESC bd{};
        bd.ByteWidth = static_cast<UINT>(mesh.size() * sizeof(Vertex));
        bd.Usage = D3D11_USAGE_IMMUTABLE;
        bd.BindFlags = D3D11_BIND_VERTEX_BUFFER;
        D3D11_SUBRESOURCE_DATA data{mesh.data(), 0, 0};
        if (FAILED(device->CreateBuffer(&bd, &data, &vertices_))) return false;
        bd = {};
        bd.ByteWidth = sizeof(MaskConstants);
        bd.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
        if (FAILED(device->CreateBuffer(&bd, nullptr, &constants_))) return false;

        D3D11_RASTERIZER_DESC rd{};
        rd.FillMode = D3D11_FILL_SOLID;
        rd.CullMode = D3D11_CULL_NONE;
        rd.DepthClipEnable = TRUE;
        if (FAILED(device->CreateRasterizerState(&rd, &raster_))) return false;

        // Maske: Ziel (RGB und Alpha, premultiplied) mit (1 - mask) multiplizieren; mehrere ergeben die Vereinigung.
        D3D11_BLEND_DESC blend{};
        auto& rt = blend.RenderTarget[0];
        rt.BlendEnable = TRUE;
        rt.SrcBlend = rt.SrcBlendAlpha = D3D11_BLEND_ZERO;
        rt.DestBlend = rt.DestBlendAlpha = D3D11_BLEND_INV_SRC_ALPHA;
        rt.BlendOp = rt.BlendOpAlpha = D3D11_BLEND_OP_ADD;
        rt.RenderTargetWriteMask = D3D11_COLOR_WRITE_ENABLE_ALL;
        if (FAILED(device->CreateBlendState(&blend, &erase_))) return false;
        rt.SrcBlend = rt.SrcBlendAlpha = D3D11_BLEND_ONE;  // Rahmen: ueber das Bild legen
        if (FAILED(device->CreateBlendState(&blend, &over_))) return false;

        D3D11_DEPTH_STENCIL_DESC dsd{};
        dsd.DepthEnable = TRUE;
        dsd.DepthWriteMask = D3D11_DEPTH_WRITE_MASK_ZERO;
        dsd.DepthFunc = D3D11_COMPARISON_LESS;
        if (FAILED(device->CreateDepthStencilState(&dsd, &depthTest_))) return false;
        dsd.DepthEnable = FALSE;
        return SUCCEEDED(device->CreateDepthStencilState(&dsd, &depthOff_));
    }

    // Loescht alle aktiven Aussparungen aus dem Ziel. Raumformen lassen naeher liegende Objekte stehen.
    void Erase(ID3D11DeviceContext* context, const std::vector<region::Region>& regions, const ViewInfo& view) {
        Prepare(context, view);
        context->OMSetBlendState(erase_.Get(), nullptr, 0xFFFFFFFF);
        for (const region::Region& r : regions) {
            if (!r.enabled) continue;
            if (region::Spatial(r.shape)) {
                context->OMSetDepthStencilState(depthTest_.Get(), 0);
                const float none[4] = {0, 0, 0, 0};
                Mesh(context, view, Pose(r, view.floorY), {r.width, r.height, r.depth}, r.shape == region::Shape::Sphere,
                     none);
            } else {
                context->OMSetDepthStencilState(depthOff_.Get(), 0);
                const float none[4] = {0, 0, 0, 0};
                region::Region placed;
                if (Place(r, view, placed)) Screen(context, placed, view, none, 0.0f);
            }
        }
    }

    // Rahmen um eine Aussparung (Bearbeitungsmodus), immer sichtbar.
    void Outline(ID3D11DeviceContext* context, const region::Region& r, const ViewInfo& view, const float color[4]) {
        Prepare(context, view);
        context->OMSetBlendState(over_.Get(), nullptr, 0xFFFFFFFF);
        context->OMSetDepthStencilState(depthOff_.Get(), 0);
        if (!region::Spatial(r.shape)) {
            region::Region placed;
            if (Place(r, view, placed)) Screen(context, placed, view, color, 0.004f);
            return;
        }
        // Die 12 Kanten der Huellbox als duenne Staebe.
        const XrPosef pose = Pose(r, view.floorY);
        const Mat4 rotation = ModelMatrix(pose, {1.0f, 1.0f, 1.0f});
        const float size[3] = {r.width, r.height, r.depth};
        constexpr float kThick = 0.006f;
        for (int axis = 0; axis < 3; ++axis) {
            const int a = (axis + 1) % 3, b = (axis + 2) % 3;
            for (int corner = 0; corner < 4; ++corner) {
                float local[3] = {0, 0, 0};
                local[a] = (corner & 1 ? 0.5f : -0.5f) * size[a];
                local[b] = (corner & 2 ? 0.5f : -0.5f) * size[b];
                XrPosef edge = pose;
                edge.position.x += rotation.m[0] * local[0] + rotation.m[4] * local[1] + rotation.m[8] * local[2];
                edge.position.y += rotation.m[1] * local[0] + rotation.m[5] * local[1] + rotation.m[9] * local[2];
                edge.position.z += rotation.m[2] * local[0] + rotation.m[6] * local[1] + rotation.m[10] * local[2];
                float scale[3] = {kThick, kThick, kThick};
                scale[axis] = size[axis];
                Mesh(context, view, edge, {scale[0], scale[1], scale[2]}, false, color);
            }
        }
    }

    static XrPosef Pose(const region::Region& r, float floorY) {
        const float half = r.yawDeg * 0.5f / 57.29578f;
        return {{0.0f, std::sin(half), 0.0f, std::cos(half)}, {r.x, r.y + floorY, r.z}};
    }

private:
    void Prepare(ID3D11DeviceContext* context, const ViewInfo& view) {
        const D3D11_VIEWPORT vp{0.0f, 0.0f, view.width, view.height, 0.0f, 1.0f};
        context->RSSetViewports(1, &vp);
        context->RSSetState(raster_.Get());
        context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        context->GSSetShader(nullptr, nullptr, 0);
        context->HSSetShader(nullptr, nullptr, 0);
        context->DSSetShader(nullptr, nullptr, 0);
        ID3D11Buffer* cb = constants_.Get();
        context->VSSetConstantBuffers(0, 1, &cb);
        context->PSSetConstantBuffers(0, 1, &cb);
    }

    void Screen(ID3D11DeviceContext* context, const region::Region& r, const ViewInfo& view, const float color[4],
                float border) {
        const float refL = std::tan(view.unionFov.angleLeft), refR = std::tan(view.unionFov.angleRight);
        const float refU = std::tan(view.unionFov.angleUp), refD = std::tan(view.unionFov.angleDown);
        const float tanL = std::tan(view.fov.angleLeft), tanR = std::tan(view.fov.angleRight);
        const float tanU = std::tan(view.fov.angleUp), tanD = std::tan(view.fov.angleDown);
        MaskConstants c{};
        const float rect[4] = {r.x, r.y, r.width * 0.5f, r.height * 0.5f};
        const float uv[4] = {(tanL - refL) / (refR - refL), (refU - tanU) / (refU - refD), (tanR - tanL) / (refR - refL),
                             (tanU - tanD) / (refU - refD)};
        const float params[4] = {r.feather, r.invert ? 1.0f : 0.0f, view.width, view.height};
        std::memcpy(c.rect, rect, sizeof(rect));
        std::memcpy(c.uvXform, uv, sizeof(uv));
        std::memcpy(c.params, params, sizeof(params));
        std::memcpy(c.color, color, sizeof(c.color));
        c.shape[0] = r.shape == region::Shape::Ellipse ? 1.0f : 0.0f;
        c.shape[1] = border;
        if (r.shape == region::Shape::Custom) {
            c.shape[2] = static_cast<float>(r.pointCount);
            for (int i = 0; i < r.pointCount && i < region::kMaxPoints; ++i) {
                c.poly[i * 2] = r.px[i];
                c.poly[i * 2 + 1] = r.py[i];
            }
        }
        context->UpdateSubresource(constants_.Get(), 0, nullptr, &c, 0, 0);
        context->IASetInputLayout(nullptr);
        context->VSSetShader(vsScreen_.Get(), nullptr, 0);
        context->PSSetShader(psScreen_.Get(), nullptr, 0);
        context->Draw(3, 0);
    }

    void Mesh(ID3D11DeviceContext* context, const ViewInfo& view, const XrPosef& pose, const XrVector3f& scale,
              bool sphere, const float color[4]) {
        MaskConstants c{};
        c.mvp = Multiply(view.viewProj, ModelMatrix(pose, scale));
        std::memcpy(c.color, color, sizeof(c.color));
        context->UpdateSubresource(constants_.Get(), 0, nullptr, &c, 0, 0);
        const UINT stride = sizeof(Vertex), offset = 0;
        ID3D11Buffer* vb = vertices_.Get();
        context->IASetVertexBuffers(0, 1, &vb, &stride, &offset);
        context->IASetInputLayout(layout_.Get());
        context->VSSetShader(vsMesh_.Get(), nullptr, 0);
        context->PSSetShader(psMesh_.Get(), nullptr, 0);
        context->Draw(sphere ? sphereCount_ : cubeCount_, sphere ? cubeCount_ : 0);
    }

    ComPtr<ID3D11VertexShader> vsScreen_, vsMesh_;
    ComPtr<ID3D11PixelShader> psScreen_, psMesh_;
    ComPtr<ID3D11InputLayout> layout_;
    ComPtr<ID3D11Buffer> vertices_, constants_;
    ComPtr<ID3D11RasterizerState> raster_;
    ComPtr<ID3D11BlendState> erase_, over_;
    ComPtr<ID3D11DepthStencilState> depthTest_, depthOff_;
    UINT cubeCount_ = 0, sphereCount_ = 0;
};

}  // namespace mr
