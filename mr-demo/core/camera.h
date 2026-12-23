// Eigener Passthrough: Kamerabild der Brille ueber OpenVR holen und unter die Szene legen.
// Braucht keinen Zusatz-Layer. Gedacht fuer die PSVR2 (Stereobild nebeneinander).
#pragma once

#include <windows.h>
#include <d3d11.h>
#include <d3dcompiler.h>
#include <wrl/client.h>

#pragma warning(push, 0)
#include <openvr.h>
#pragma warning(pop)

#include "calibration.h"
#include "region_config.h"

#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstdarg>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <fstream>
#include <iterator>
#include <vector>

namespace camera {

using Microsoft::WRL::ComPtr;
using Rigid = vr::HmdMatrix34_t;  // Drehung + Verschiebung, Zeilenform

inline Rigid IdentityRigid() { return {{{1, 0, 0, 0}, {0, 1, 0, 0}, {0, 0, 1, 0}}}; }

inline Rigid Mul(const Rigid& a, const Rigid& b) {
    Rigid r{};
    for (int i = 0; i < 3; ++i) {
        for (int j = 0; j < 4; ++j) {
            r.m[i][j] = a.m[i][0] * b.m[0][j] + a.m[i][1] * b.m[1][j] + a.m[i][2] * b.m[2][j] + (j == 3 ? a.m[i][3] : 0);
        }
    }
    return r;
}

inline Rigid Inverse(const Rigid& a) {
    Rigid r{};
    for (int i = 0; i < 3; ++i) {
        for (int j = 0; j < 3; ++j) r.m[i][j] = a.m[j][i];
    }
    for (int i = 0; i < 3; ++i) r.m[i][3] = -(r.m[i][0] * a.m[0][3] + r.m[i][1] * a.m[1][3] + r.m[i][2] * a.m[2][3]);
    return r;
}

// Kalibrierung je Auge; Brennweite und Bildmitte als Anteil der Einzelbildgroesse.
struct Eye {
    Rigid camToHead = IdentityRigid();
    Rigid eyeToHead = IdentityRigid();
    float fx = 0.5f, fy = 0.5f, cx = 0.5f, cy = 0.5f;
};

// Meldungen: Konsole in der Demo, Protokolldatei im Layer.
inline void (*g_report)(const char*) = [](const char* text) { std::printf("%s\n", text); };

inline void Report(const char* format, ...) {
    char buf[256];
    va_list args;
    va_start(args, format);
    std::vsnprintf(buf, sizeof(buf), format, args);
    va_end(args);
    g_report(buf);
}

struct Settings {
    float distance = 1.5f;  // angenommene Entfernung der Umgebung in Metern
    bool flip = false;
    bool swap = false;
    region::Image image;     // Bildverbesserung
    bool overlay = false;    // false: unter die Szene legen; true: Ergebnis = Bild * ausgesparter Anteil (Layer)
};

inline const char* kShaderSource = R"HLSL(
cbuffer Camera : register(b0) {
    float4 tans;      // links, rechts, oben, unten
    float4 row0, row1, row2;  // Augenkoordinaten -> Kamera zum Aufnahmezeitpunkt
    float4 intr;      // fx, fy, cx, cy (Anteil des Einzelbilds)
    float4 opt;       // Entfernung, Bildhaelfte (0/1), gespiegelt, Bild anpassen
    float4 viewport;  // Breite, Hoehe, Texel x/y im Einzelbild
    float4 tone;      // Helligkeit, Kontrast, 1/Gamma, Belichtungsfaktor
    float4 detail;    // Schaerfe, Rauschfilter, invertieren, glaetten
    float4 tint;      // Farbe, aktiv
    float4 crop;      // 1/Zoom, Versatz x/y
    float4 extra;     // Hochskalieren (0 bilinear/glaetten, 1 scharf, 2 kantengefuehrt), Rohbild entzerren (0/1)
};
Texture2D cameraImage : register(t0);
Texture2D<float2> rawLut : register(t1);  // entzerrte Position -> Position im Rohbild (calibration.h)
SamplerState linearClamp : register(s0);

float4 VSMain(uint id : SV_VertexID) : SV_POSITION {
    float2 p = float2((id << 1) & 2, id & 2);
    return float4(p * float2(2, -2) + float2(-1, 1), 0, 1);
}
// uv im Einzelbild (0..1); opt.y waehlt die Haelfte, ohne ueber die Mitte zu greifen.
float3 Fetch(float2 uv) {
    uv.x = clamp(uv.x, 0.5 * viewport.z, 1.0 - 0.5 * viewport.z);
    uv.x = (uv.x + opt.y) * 0.5;
    return cameraImage.SampleLevel(linearClamp, uv, 0).rgb;
}
// Bikubisch (B-Spline) mit vier bilinearen Zugriffen: keine Treppen beim starken Vergroessern.
float3 FetchSmooth(float2 uv) {
    float2 st = uv / viewport.zw - 0.5;
    float2 i = floor(st), f = st - i;
    float2 f2 = f * f, f3 = f2 * f;
    float2 w0 = (1 - f) * (1 - f) * (1 - f) / 6, w1 = (3 * f3 - 6 * f2 + 4) / 6;
    float2 w3 = f3 / 6, w2 = 1 - w0 - w1 - w3;
    float2 g0 = w0 + w1, g1 = w2 + w3;
    float2 h0 = (i + 0.5 - 1 + w1 / g0) * viewport.zw, h1 = (i + 0.5 + 1 + w3 / g1) * viewport.zw;
    return g0.y * (g0.x * Fetch(float2(h0.x, h0.y)) + g1.x * Fetch(float2(h1.x, h0.y))) +
           g1.y * (g0.x * Fetch(float2(h0.x, h1.y)) + g1.x * Fetch(float2(h1.x, h1.y)));
}
// Bikubisch nach Catmull-Rom (schaerfer als B-Spline) mit fuenf bilinearen Zugriffen; Ecken weggelassen, Gewichte normiert.
float3 FetchSharp(float2 uv) {
    float2 st = uv / viewport.zw;
    float2 tc = floor(st - 0.5) + 0.5, f = st - tc;
    float2 f2 = f * f, f3 = f2 * f;
    float2 w0 = f2 - 0.5 * (f3 + f), w1 = 1.5 * f3 - 2.5 * f2 + 1, w3 = 0.5 * (f3 - f2);
    float2 w2 = 1 - w0 - w1 - w3, w12 = w1 + w2;
    float2 t0 = (tc - 1) * viewport.zw, t3 = (tc + 2) * viewport.zw, t12 = (tc + w2 / w12) * viewport.zw;
    float k0 = w12.x * w0.y, k1 = w0.x * w12.y, k2 = w12.x * w12.y, k3 = w3.x * w12.y, k4 = w12.x * w3.y;
    float3 c = Fetch(float2(t12.x, t0.y)) * k0 + Fetch(float2(t0.x, t12.y)) * k1 + Fetch(t12) * k2 +
               Fetch(float2(t3.x, t12.y)) * k3 + Fetch(float2(t12.x, t3.y)) * k4;
    return max(c / (k0 + k1 + k2 + k3 + k4), 0);
}
// Kantengefuehrtes Hochskalieren nach AMD FidelityFX FSR 1.0 (EASU), MIT-Lizenz, Copyright (c) 2021 Advanced Micro Devices, Inc.
// Hier mit Einzelzugriffen auf die 12 Bildpunkte statt Gather und im Wurzelraum (naeherungsweise Gamma), siehe DRITTANBIETER.md.
float3 EasuTap(float2 fp, float2 o) { return sqrt(Fetch((fp + o + 0.5) * viewport.zw)); }
float EasuLuma(float3 c) { return c.r * 0.5 + c.g + c.b * 0.5; }
void EasuSet(inout float2 dir, inout float len, float w, float lA, float lB, float lC, float lD, float lE) {
    float lenX = max(abs(lD - lC), abs(lC - lB));
    float dirX = lD - lB;
    dir.x += dirX * w;
    lenX = saturate(abs(dirX) / max(lenX, 1e-6));
    len += lenX * lenX * w;
    float lenY = max(abs(lE - lC), abs(lC - lA));
    float dirY = lE - lA;
    dir.y += dirY * w;
    lenY = saturate(abs(dirY) / max(lenY, 1e-6));
    len += lenY * lenY * w;
}
void EasuAdd(inout float3 acc, inout float weight, float2 off, float2 dir, float2 len, float lob, float clp, float3 c) {
    float2 v = float2(off.x * dir.x + off.y * dir.y, off.x * -dir.y + off.y * dir.x) * len;
    float d2 = min(dot(v, v), clp);
    float wB = 2.0 / 5.0 * d2 - 1, wA = lob * d2 - 1;
    wB *= wB;
    wA *= wA;
    wB = 25.0 / 16.0 * wB - (25.0 / 16.0 - 1);
    float w = wB * wA;
    acc += c * w;
    weight += w;
}
float3 FetchEasu(float2 uv) {
    float2 st = uv / viewport.zw - 0.5;
    float2 fp = floor(st), pp = st - fp;
    float3 b = EasuTap(fp, float2(0, -1)), c = EasuTap(fp, float2(1, -1));
    float3 e = EasuTap(fp, float2(-1, 0)), f = EasuTap(fp, float2(0, 0)), g = EasuTap(fp, float2(1, 0)), h = EasuTap(fp, float2(2, 0));
    float3 i = EasuTap(fp, float2(-1, 1)), j = EasuTap(fp, float2(0, 1)), k = EasuTap(fp, float2(1, 1)), l = EasuTap(fp, float2(2, 1));
    float3 n = EasuTap(fp, float2(0, 2)), o = EasuTap(fp, float2(1, 2));
    float bL = EasuLuma(b), cL = EasuLuma(c), eL = EasuLuma(e), fL = EasuLuma(f), gL = EasuLuma(g), hL = EasuLuma(h);
    float iL = EasuLuma(i), jL = EasuLuma(j), kL = EasuLuma(k), lL = EasuLuma(l), nL = EasuLuma(n), oL = EasuLuma(o);
    float2 dir = 0;
    float len = 0;
    EasuSet(dir, len, (1 - pp.x) * (1 - pp.y), bL, eL, fL, gL, jL);
    EasuSet(dir, len, pp.x * (1 - pp.y), cL, fL, gL, hL, kL);
    EasuSet(dir, len, (1 - pp.x) * pp.y, fL, iL, jL, kL, nL);
    EasuSet(dir, len, pp.x * pp.y, gL, jL, kL, lL, oL);
    float dirR = dot(dir, dir);
    bool flat = dirR < 1.0 / 32768.0;
    dirR = flat ? 1.0 : rsqrt(dirR);
    dir.x = flat ? 1.0 : dir.x;
    dir *= dirR;
    len = len * 0.5;
    len *= len;
    float stretch = dot(dir, dir) / max(abs(dir.x), abs(dir.y));
    float2 len2 = float2(1 + (stretch - 1) * len, 1 - 0.5 * len);
    float lob = 0.5 + ((1.0 / 4.0 - 0.04) - 0.5) * len;
    float clp = 1.0 / lob;
    float3 lo = min(min(f, g), min(j, k)), hi = max(max(f, g), max(j, k));
    float3 acc = 0;
    float weight = 0;
    EasuAdd(acc, weight, float2(0, -1) - pp, dir, len2, lob, clp, b);
    EasuAdd(acc, weight, float2(1, -1) - pp, dir, len2, lob, clp, c);
    EasuAdd(acc, weight, float2(-1, 1) - pp, dir, len2, lob, clp, i);
    EasuAdd(acc, weight, float2(0, 1) - pp, dir, len2, lob, clp, j);
    EasuAdd(acc, weight, float2(0, 0) - pp, dir, len2, lob, clp, f);
    EasuAdd(acc, weight, float2(-1, 0) - pp, dir, len2, lob, clp, e);
    EasuAdd(acc, weight, float2(1, 1) - pp, dir, len2, lob, clp, k);
    EasuAdd(acc, weight, float2(2, 1) - pp, dir, len2, lob, clp, l);
    EasuAdd(acc, weight, float2(2, 0) - pp, dir, len2, lob, clp, h);
    EasuAdd(acc, weight, float2(1, 0) - pp, dir, len2, lob, clp, g);
    EasuAdd(acc, weight, float2(1, 2) - pp, dir, len2, lob, clp, o);
    EasuAdd(acc, weight, float2(0, 2) - pp, dir, len2, lob, clp, n);
    float3 r = min(hi, max(lo, acc / weight));
    return r * r;
}
float3 FetchUp(float2 uv) {
    if (extra.x > 1.5) return FetchEasu(uv);
    if (extra.x > 0.5) return FetchSharp(uv);
    return detail.w > 0.5 ? FetchSmooth(uv) : Fetch(uv);
}
float3 Enhance(float2 uv) {
    float3 c = FetchUp(uv);
    if (detail.x > 0 || detail.y > 0) {
        float3 sum = c, blur = 0, lo = c, hi = c;
        float weights = 1;
        for (int y = -1; y <= 1; ++y) {
            for (int x = -1; x <= 1; ++x) {
                if (x == 0 && y == 0) continue;
                float3 n = Fetch(uv + float2(x, y) * viewport.zw);
                blur += n;
                lo = min(lo, n);
                hi = max(hi, n);
                // kantenerhaltend: stark abweichende Nachbarn zaehlen kaum
                float3 d = sqrt(n) - sqrt(c);
                float w = detail.y * exp(-dot(d, d) * 60);
                sum += n * w;
                weights += w;
            }
        }
        float3 base = sum / weights;
        // Schaerfen nur, wo ein echter Unterschied ist (nicht das Rauschen), und nie ueber die Nachbarwerte hinaus (kein Saum).
        float3 high = base - blur / 8;
        float gate = smoothstep(0.01, 0.05, abs(dot(sqrt(base) - sqrt(blur / 8), 0.3333)));
        c = clamp(base + detail.x * gate * high, min(lo, base), max(hi, base));
    }
    float3 g = pow(saturate(c * tone.w), 1 / 2.2);
    g = saturate((g - 0.5) * tone.y + 0.5 + tone.x);
    g = pow(g, tone.z);
    if (detail.z > 0.5) g = 1 - g;
    if (tint.a > 0.5) g = dot(g, float3(0.299, 0.587, 0.114)) * tint.rgb;
    return pow(g, 2.2);
}
float4 PSMain(float4 pos : SV_POSITION) : SV_TARGET {
    float2 s = pos.xy / viewport.xy;
    float4 p = float4(float3(lerp(tans.x, tans.y, s.x), lerp(tans.z, tans.w, s.y), -1) * opt.x, 1);
    float3 q = float3(dot(row0, p), dot(row1, p), dot(row2, p));
    if (q.z > -0.01) return float4(0, 0, 0, 1);
    float2 uv = float2(intr.z + intr.x * q.x / -q.z, intr.w - intr.y * q.y / -q.z);
    uv = intr.zw + (uv - intr.zw) * crop.x + crop.yz;
    if (any(uv < 0) || any(uv > 1)) return float4(0, 0, 0, 1);
    if (extra.y > 0.5) {
        float2 l = float2((clamp(uv.x, 0.5 / 512, 1 - 0.5 / 512) + opt.y) * 0.5, uv.y);
        uv = rawLut.SampleLevel(linearClamp, l, 0) * 2 - 0.5;
        if (any(uv < 0) || any(uv > 1)) return float4(0, 0, 0, 1);
    }
    if (opt.z > 0.5) uv.y = 1 - uv.y;
    return float4(opt.w > 0.5 ? Enhance(uv) : Fetch(uv), 1);
}
)HLSL";

// Zeitlicher Rauschfilter: mit dem vorigen Ergebnis mischen, bei Bewegung (grosser Unterschied) kaum.
inline const char* kTemporalShaderSource = R"HLSL(
cbuffer Temporal : register(b0) { float4 strength; };
Texture2D current : register(t0);
Texture2D previous : register(t1);
float4 VSMain(uint id : SV_VertexID) : SV_POSITION {
    float2 p = float2((id << 1) & 2, id & 2);
    return float4(p * float2(2, -2) + float2(-1, 1), 0, 1);
}
float L(float3 c) { return dot(sqrt(c), float3(0.299, 0.587, 0.114)); }
// Bewegung = Unterschied der 3x3-Mittel (Rauschen mittelt sich weg, Bewegung nicht) plus grosse Einzelabweichung.
float4 PSMain(float4 pos : SV_POSITION) : SV_TARGET {
    int3 at = int3(pos.xy, 0);
    float3 c = current.Load(at).rgb, p = previous.Load(at).rgb;
    float mc = 0, mp = 0;
    [unroll] for (int y = -1; y <= 1; ++y) {
        [unroll] for (int x = -1; x <= 1; ++x) {
            mc += L(current.Load(at + int3(x, y, 0)).rgb);
            mp += L(previous.Load(at + int3(x, y, 0)).rgb);
        }
    }
    float area = abs(mc - mp) / 9, single = abs(L(c) - L(p));
    float still = saturate(1 - area * 6) * saturate(1 - max(single - 0.15, 0) * 5);
    return float4(lerp(c, p, strength.x * 0.9 * still), 1);
}
)HLSL";

// Je Kamerabild einmal in Bildaufloesung: Rauschen nach Aehnlichkeit der Umgebung mindern (Non-Local-Means),
// danach Kontrast in kleinen Bereichen anheben (Mittelwert aus der Mip-Stufe, Naeherung an CLAHE ohne Histogramm).
inline const char* kEnhanceShaderSource = R"HLSL(
cbuffer Enhance : register(b0) { float4 params; };  // clean, Kontrast, Mip-Stufe
Texture2D source : register(t0);
SamplerState linearClamp : register(s0);
float4 VSMain(uint id : SV_VertexID) : SV_POSITION {
    float2 p = float2((id << 1) & 2, id & 2);
    return float4(p * float2(2, -2) + float2(-1, 1), 0, 1);
}
float L(float3 c) { return dot(sqrt(c), float3(0.299, 0.587, 0.114)); }
float4 PSMain(float4 pos : SV_POSITION) : SV_TARGET {
    uint w, h;
    source.GetDimensions(w, h);
    int2 size = int2(w, h), at = int2(pos.xy);
    float3 d = source.Load(int3(at, 0)).rgb;
    if (params.x > 0) {
        float h2 = lerp(0.0006, 0.012, params.x);  // Quadrat des Unterschieds (Wurzelraum), der noch als gleich gilt
        const int2 taps[5] = {int2(0, 0), int2(1, 0), int2(-1, 0), int2(0, 1), int2(0, -1)};
        float mid[5];
        [unroll] for (int k = 0; k < 5; ++k) mid[k] = L(source.Load(int3(clamp(at + taps[k], 0, size - 1), 0)).rgb);
        float3 sum = d;
        float weights = 1;
        for (int y = -2; y <= 2; ++y) {
            for (int x = -2; x <= 2; ++x) {
                if (x == 0 && y == 0) continue;
                int2 o = int2(x, y);
                float dist = 0;
                [unroll] for (int k = 0; k < 5; ++k) {
                    float e = L(source.Load(int3(clamp(at + o + taps[k], 0, size - 1), 0)).rgb) - mid[k];
                    dist += e * e;
                }
                float wt = exp(-dist / (5 * h2));
                sum += wt * source.Load(int3(clamp(at + o, 0, size - 1), 0)).rgb;
                weights += wt;
            }
        }
        d = sum / weights;
    }
    if (params.y > 0) {
        float3 mean = source.SampleLevel(linearClamp, (pos.xy) / float2(size), params.z).rgb;
        float3 ds = sqrt(d), ms = sqrt(mean), delta = ds - ms;
        float spread = abs(dot(delta, 0.3333));
        // kleine Unterschiede anheben, starke Kanten kaum (Grenze wie bei CLAHE), Rauschen unterhalb der Schwelle nicht
        float boost = 1 + params.y * (1 - saturate(spread * 4)) * smoothstep(0.01, 0.05, spread);
        float3 o = ms + delta * boost;
        d = max(o, 0) * max(o, 0);
    }
    return float4(d, 1);
}
)HLSL";

struct Constants {
    float tans[4];
    float rows[3][4];
    float intr[4];
    float opt[4];
    float viewport[4];
    float tone[4];
    float detail[4];
    float tint[4];
    float crop[4];
    float extra[4];
};
static_assert(sizeof(Constants) % 16 == 0, "Konstantenpuffer muss ein Vielfaches von 16 Byte sein");

inline const float kTints[region::kTintCount][3] = {
    {1.0f, 1.0f, 1.0f}, {1.0f, 0.88f, 0.70f}, {0.55f, 1.0f, 0.60f}, {0.65f, 0.80f, 1.0f}, {1.0f, 0.72f, 0.25f}};

class Passthrough {
public:
    Passthrough() = default;
    Passthrough(const Passthrough&) = delete;
    Passthrough& operator=(const Passthrough&) = delete;
    ~Passthrough() {
        if (stream_ != INVALID_TRACKED_CAMERA_HANDLE) cam_->ReleaseVideoStreamingService(stream_);
        if (openvr_) vr::VR_Shutdown();
    }

    // true, sobald Kamerabilder angefordert sind. Sonst Begruendung in der Konsole.
    bool Start(ID3D11Device* device) {
        vr::EVRInitError init = vr::VRInitError_None;
        vr::VR_Init(&init, vr::VRApplication_Background);  // startet SteamVR nicht selbst
        if (init != vr::VRInitError_None) return Reason(vr::VR_GetVRInitErrorAsEnglishDescription(init));
        openvr_ = true;
        cam_ = vr::VRTrackedCamera();
        vr::IVRSystem* system = vr::VRSystem();
        if (!cam_ || !system) return Reason("OpenVR-Schnittstelle fehlt");
        bool has = false;
        if (cam_->HasCamera(kHmd, &has) != vr::VRTrackedCameraError_None || !has) {
            return Reason("keine Kamera (Room View in SteamVR aktivieren)");
        }
        raw_ = LoadCalibration();
        uint32_t width = 0, height = 0, bytes = 0;
        if (cam_->GetCameraFrameSize(kHmd, FrameType(), &width, &height, &bytes) != vr::VRTrackedCameraError_None) {
            return Reason("Bildgroesse nicht abrufbar");
        }
        vr::ETrackedPropertyError pe = vr::TrackedProp_Success;
        const int32_t layout = system->GetInt32TrackedDeviceProperty(kHmd, vr::Prop_CameraFrameLayout_Int32, &pe);
        // shortcut: nur Stereo nebeneinander (PSVR2); andere Anordnungen erst bei anderer Brille noetig.
        if ((layout & vr::EVRTrackedCameraFrameLayout_Stereo) == 0 ||
            (layout & vr::EVRTrackedCameraFrameLayout_HorizontalLayout) == 0) {
            return Reason("unerwartete Bildanordnung der Kamera");
        }
        if (width < 2 || height < 1 || width > 8192 || height > 8192 || bytes != width * height * 4) {
            return Reason("unerwartetes Bildformat der Kamera");
        }
        vr::HmdMatrix34_t toHead[2]{};
        const uint32_t got = system->GetArrayTrackedDeviceProperty(
            kHmd, vr::Prop_CameraToHeadTransforms_Matrix34_Array, vr::k_unHmdMatrix34PropertyTag, toHead,
            sizeof(toHead), &pe);
        if (pe != vr::TrackedProp_Success || got != sizeof(toHead)) return Reason("Kameralage nicht abrufbar");
        for (uint32_t e = 0; e < 2; ++e) {
            vr::HmdVector2_t focal{}, center{};
            if (cam_->GetCameraIntrinsics(kHmd, e, kType, &focal, &center) != vr::VRTrackedCameraError_None ||
                focal.v[0] <= 0 || focal.v[1] <= 0) {
                return Reason("Kamerakalibrierung nicht abrufbar");
            }
            const float w = static_cast<float>(width / 2), h = static_cast<float>(height);
            eyes_[e] = {toHead[e], system->GetEyeToHeadTransform(e == 0 ? vr::Eye_Left : vr::Eye_Right),
                        focal.v[0] / w, focal.v[1] / h, center.v[0] / w, center.v[1] / h};
        }
        if (raw_) {
            if (width != 2 * static_cast<uint32_t>(kRawSize) || height != static_cast<uint32_t>(kRawSize)) return Reason("unerwartete Groesse des Rohbilds");
            UseCalibration(calibration_);
        }
        if (!CreateImage(device, width, height)) return Reason("Kameratextur nicht anlegbar");
        pixels_.resize(bytes);
        if (cam_->AcquireVideoStreamingService(kHmd, &stream_) != vr::VRTrackedCameraError_None) {
            stream_ = INVALID_TRACKED_CAMERA_HANDLE;
            return Reason("Kamerastrom nicht verfuegbar");
        }
        Report("Eigener Passthrough aktiv: Kamera %ux%u, %s.", width, height,
               raw_ ? "Rohbild selbst entzerrt" : "Bild von SteamVR entzerrt (mr_camera.ini fehlt)");
        return true;
    }

    // Nach SetEye und vor CreateImage: ab dann erwartet Draw das rohe Kamerabild.
    void UseCalibration(const Calibration (&k)[2]) {
        const float eyes[2][4] = {{eyes_[0].fx, eyes_[0].fy, eyes_[0].cx, eyes_[0].cy}, {eyes_[1].fx, eyes_[1].fy, eyes_[1].cx, eyes_[1].cy}};
        lut_ = BuildLut(k, eyes);
    }

    bool CreatePipeline(ID3D11Device* device) {
        ComPtr<ID3DBlob> vs, ps, log;
        const size_t length = std::strlen(kShaderSource);
        if (FAILED(D3DCompile(kShaderSource, length, "camera.hlsl", nullptr, nullptr, "VSMain", "vs_5_0", 0, 0, &vs, &log))) return false;
        log.Reset();
        if (FAILED(D3DCompile(kShaderSource, length, "camera.hlsl", nullptr, nullptr, "PSMain", "ps_5_0", 0, 0, &ps, &log))) return false;
        if (FAILED(device->CreateVertexShader(vs->GetBufferPointer(), vs->GetBufferSize(), nullptr, &vs_))) return false;
        if (FAILED(device->CreatePixelShader(ps->GetBufferPointer(), ps->GetBufferSize(), nullptr, &ps_))) return false;
        D3D11_BUFFER_DESC bd{};
        bd.ByteWidth = sizeof(Constants);
        bd.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
        if (FAILED(device->CreateBuffer(&bd, nullptr, &constants_))) return false;
        D3D11_SAMPLER_DESC sd{};
        sd.Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR;
        sd.AddressU = sd.AddressV = sd.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
        sd.MaxLOD = D3D11_FLOAT32_MAX;
        if (FAILED(device->CreateSamplerState(&sd, &sampler_))) return false;
        // "Darunterlegen": Ergebnis = Kamera * (1 - Ziel-Alpha) + Szene (premultiplied).
        D3D11_BLEND_DESC blend{};
        auto& rt = blend.RenderTarget[0];
        rt.BlendEnable = TRUE;
        rt.SrcBlend = rt.SrcBlendAlpha = D3D11_BLEND_INV_DEST_ALPHA;
        rt.DestBlend = rt.DestBlendAlpha = D3D11_BLEND_ONE;
        rt.BlendOp = rt.BlendOpAlpha = D3D11_BLEND_OP_ADD;
        rt.RenderTargetWriteMask = D3D11_COLOR_WRITE_ENABLE_ALL;
        if (FAILED(device->CreateBlendState(&blend, &under_))) return false;
        rt.DestBlend = rt.DestBlendAlpha = D3D11_BLEND_ZERO;  // Layer: Bild * (1 - Ziel-Alpha), Alpha ebenso
        if (FAILED(device->CreateBlendState(&blend, &overlay_))) return false;

        if (!MakeShaders(device, kTemporalShaderSource, "temporal.hlsl", temporalVs_, temporalPs_) ||
            !MakeShaders(device, kEnhanceShaderSource, "enhance.hlsl", enhanceVs_, enhancePs_)) return false;
        bd.ByteWidth = 16;
        return SUCCEEDED(device->CreateBuffer(&bd, nullptr, &temporalConstants_)) &&
               SUCCEEDED(device->CreateBuffer(&bd, nullptr, &enhanceConstants_));
    }

    bool CreateImage(ID3D11Device* device, uint32_t width, uint32_t height) {
        D3D11_TEXTURE2D_DESC td{};
        td.Width = width;
        td.Height = height;
        td.MipLevels = td.ArraySize = td.SampleDesc.Count = 1;
        td.Format = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
        td.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        width_ = width;
        height_ = height;
        image_.Reset();
        imageView_.Reset();
        latest_ = -1;
        if (!CreateLut(device)) return false;
        if (FAILED(device->CreateTexture2D(&td, nullptr, &image_)) ||
            FAILED(device->CreateShaderResourceView(image_.Get(), nullptr, &imageView_))) {
            return false;
        }
        td.BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET;
        // Filterergebnisse mit voller Mip-Kette: die Mip-Stufe liefert den Mittelwert fuer den lokalen Kontrast.
        D3D11_TEXTURE2D_DESC mipped = td;
        mipped.MipLevels = 0;
        mipped.MiscFlags = D3D11_RESOURCE_MISC_GENERATE_MIPS;
        for (int i = 0; i < 2; ++i) {
            ComPtr<ID3D11Texture2D> history;
            historyTarget_[i].Reset();
            historyView_[i].Reset();
            if (FAILED(device->CreateTexture2D(&mipped, nullptr, &history)) ||
                FAILED(device->CreateRenderTargetView(history.Get(), nullptr, &historyTarget_[i])) ||
                FAILED(device->CreateShaderResourceView(history.Get(), nullptr, &historyView_[i]))) {
                return false;
            }
        }
        ComPtr<ID3D11Texture2D> enhanced;
        enhancedTarget_.Reset();
        enhancedView_.Reset();
        enhanced_ = false;
        return SUCCEEDED(device->CreateTexture2D(&td, nullptr, &enhanced)) &&
               SUCCEEDED(device->CreateRenderTargetView(enhanced.Get(), nullptr, &enhancedTarget_)) &&
               SUCCEEDED(device->CreateShaderResourceView(enhanced.Get(), nullptr, &enhancedView_));
    }

    // Neues D3D-Geraet (naechste Sitzung): Ressourcen neu anlegen, der Kamerastrom bleibt.
    bool Rebind(ID3D11Device* device) {
        haveImage_ = false;
        return width_ != 0 && CreatePipeline(device) && CreateImage(device, width_, height_);
    }

    // Alle Verweise auf das D3D-Geraet loslassen (vor dem Ende der Sitzung).
    void ReleaseDevice() {
        haveImage_ = false;
        latest_ = -1;
        image_.Reset();
        imageView_.Reset();
        lutView_.Reset();
        vs_.Reset();
        ps_.Reset();
        constants_.Reset();
        sampler_.Reset();
        under_.Reset();
        overlay_.Reset();
        for (int i = 0; i < 2; ++i) {
            historyTarget_[i].Reset();
            historyView_[i].Reset();
        }
        temporalVs_.Reset();
        temporalPs_.Reset();
        temporalConstants_.Reset();
        enhanceVs_.Reset();
        enhancePs_.Reset();
        enhanceConstants_.Reset();
        enhancedTarget_.Reset();
        enhancedView_.Reset();
        enhanced_ = false;
    }

    // Staerke des zeitlichen Filters; wirkt ab dem naechsten Bild.
    void SetDenoise(float strength) {
        denoise_ = strength;
        Idle();
    }

    // Schritte je Kamerabild (Zeitfilter, Rauschminderung, lokaler Kontrast); wirkt ab dem naechsten Bild.
    void SetImage(const region::Image& image) {
        denoise_ = image.denoise;
        clean_ = image.clean;
        localContrast_ = image.localContrast;
        Idle();
    }

    // Einmal je Frame: neues Bild uebernehmen und Kopfbewegung seit der Aufnahme bestimmen.
    void Update(ID3D11DeviceContext* context) {
        if (stream_ == INVALID_TRACKED_CAMERA_HANDLE || !image_) return;
        vr::CameraVideoStreamFrameHeader_t header{};
        if (cam_->GetVideoStreamFrameBuffer(stream_, FrameType(), nullptr, 0, &header, sizeof(header)) ==
                vr::VRTrackedCameraError_None &&
            IsNewFrame(header.nFrameSequence) &&
            // shortcut: Kopie ueber den Hauptspeicher; geteilte GPU-Textur, falls Frames ausfallen.
            cam_->GetVideoStreamFrameBuffer(stream_, FrameType(), pixels_.data(), static_cast<uint32_t>(pixels_.size()),
                                            &header, sizeof(header)) == vr::VRTrackedCameraError_None) {
            if (!haveImage_) Report("Erstes Kamerabild empfangen.");
            Upload(context, pixels_.data());
            sequence_ = header.nFrameSequence;
            CapturePose(header.ulFrameExposureTime);
        }
        vr::TrackedDevicePose_t now{};
        vr::VRSystem()->GetDeviceToAbsoluteTrackingPose(vr::TrackingUniverseStanding, 0.02f, &now, 1);
        sinceCapture_ = capture_.bPoseIsValid && now.bPoseIsValid
                            ? Mul(Inverse(capture_.mDeviceToAbsoluteTracking), now.mDeviceToAbsoluteTracking)
                            : IdentityRigid();
    }

    // Beim Start liegt oft noch das Bild eines frueheren Laufs im Puffer (Minuten alt): das erste
    // gelesene Bild gilt nur als Ausgangsstand und wird nie gezeigt.
    bool IsNewFrame(uint32_t sequence) {
        if (!primed_) {
            primed_ = true;
            sequence_ = sequence;
        }
        return sequence != sequence_;
    }

    // HMD-Pose zum Belichtungszeitpunkt, im selben Bezugssystem wie die aktuelle Pose.
    void CapturePose(uint64_t exposureTicks) {
        LARGE_INTEGER now{}, frequency{};
        QueryPerformanceCounter(&now);
        QueryPerformanceFrequency(&frequency);
        const double age = static_cast<double>(now.QuadPart - static_cast<int64_t>(exposureTicks)) /
                           static_cast<double>(frequency.QuadPart);
        const bool plausible = exposureTicks != 0 && age >= 0.0 && age < 0.3;
        capture_ = {};  // ungueltig = ohne Ausgleich der Kopfbewegung
        if (plausible) {
            vr::VRSystem()->GetDeviceToAbsoluteTrackingPose(vr::TrackingUniverseStanding,
                                                            static_cast<float>(-age), &capture_, 1);
        }
        if (!ageReported_) {
            Report("Alter des Kamerabilds: %.0f ms%s", age * 1000.0,
                   plausible ? "" : " (unplausibel, kein Bewegungsausgleich)");
            ageReported_ = true;
        }
    }

    void Upload(ID3D11DeviceContext* context, const uint8_t* rgba) {
        context->UpdateSubresource(image_.Get(), 0, nullptr, rgba, width_ * 4, 0);
        enhanced_ = false;
        if ((denoise_ > 0.0f || clean_ > 0.0f || localContrast_ > 0.0f) && temporalPs_) {
            // Nach einer Pause nicht mit einem alten Bild mischen.
            Accumulate(context, denoise_ > 0.0f && latest_ >= 0 && Fresh());
            if ((clean_ > 0.0f || localContrast_ > 0.0f) && enhancePs_) Enhance(context);
        }
        haveImage_ = true;
        lastImage_ = std::chrono::steady_clock::now();
    }

    void SetEye(int index, const Eye& eye) { eyes_[index] = eye; }

    // Nie ein eingefrorenes Bild zeigen: nach 0,5 s ohne neues Bild wird nichts gezeichnet.
    bool Fresh() const {
        return haveImage_ && std::chrono::steady_clock::now() - lastImage_ < std::chrono::milliseconds(500);
    }

    // Fuellt alle noch durchsichtigen Anteile des gebundenen Ziels mit dem Kamerabild.
    void Draw(ID3D11DeviceContext* context, int eye, const float tans[4], float width, float height,
              const Settings& s) {
        if (!Fresh()) return;
        const int source = s.swap ? 1 - eye : eye;
        const Eye& c = eyes_[source];
        const Rigid m = Mul(Inverse(c.camToHead), Mul(sinceCapture_, eyes_[eye].eyeToHead));
        Constants k{};
        std::memcpy(k.tans, tans, sizeof(k.tans));
        std::memcpy(k.rows, m.m, sizeof(k.rows));
        const float intr[4] = {c.fx, c.fy, c.cx, c.cy};
        std::memcpy(k.intr, intr, sizeof(intr));
        k.opt[0] = s.distance;
        k.opt[1] = static_cast<float>(source);
        k.opt[2] = s.flip ? 1.0f : 0.0f;
        k.viewport[0] = width;
        k.viewport[1] = height;
        k.viewport[2] = 2.0f / static_cast<float>(std::max(width_, 2u));
        k.viewport[3] = 1.0f / static_cast<float>(std::max(height_, 1u));
        const region::Image& i = s.image;
        const bool adjust = i.brightness != 0.0f || i.contrast != 1.0f || i.gamma != 1.0f || i.exposure != 0.0f ||
                            i.sharpness > 0.0f || i.denoise > 0.0f || i.tint != 0 || i.invert || i.smooth ||
                            i.upscale > 0;
        k.opt[3] = adjust ? 1.0f : 0.0f;
        k.extra[0] = static_cast<float>(std::clamp(i.upscale, 0, region::kUpscaleCount - 1));
        const float tone[4] = {i.brightness, i.contrast, 1.0f / std::max(i.gamma, 0.01f), std::exp2(i.exposure)};
        const float detail[4] = {i.sharpness, i.denoise, i.invert ? 1.0f : 0.0f, i.smooth ? 1.0f : 0.0f};
        std::memcpy(k.tone, tone, sizeof(tone));
        std::memcpy(k.detail, detail, sizeof(detail));
        const int t = std::clamp(i.tint, 0, region::kTintCount - 1);
        std::memcpy(k.tint, kTints[t], sizeof(kTints[t]));
        k.tint[3] = t != 0 ? 1.0f : 0.0f;
        k.crop[0] = 1.0f / std::max(i.zoom, 0.01f);
        k.crop[1] = i.offsetX;
        k.crop[2] = i.offsetY;
        k.extra[1] = lutView_ ? 1.0f : 0.0f;
        context->UpdateSubresource(constants_.Get(), 0, nullptr, &k, 0, 0);
        context->IASetInputLayout(nullptr);
        context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        context->VSSetShader(vs_.Get(), nullptr, 0);
        context->PSSetShader(ps_.Get(), nullptr, 0);
        context->PSSetConstantBuffers(0, 1, constants_.GetAddressOf());
        ID3D11ShaderResourceView* source_view = enhanced_       ? enhancedView_.Get()
                                                : latest_ >= 0 ? historyView_[latest_].Get()
                                                               : imageView_.Get();
        ID3D11ShaderResourceView* views[2] = {source_view, lutView_.Get()};
        context->PSSetShaderResources(0, 2, views);
        context->PSSetSamplers(0, 1, sampler_.GetAddressOf());
        context->OMSetBlendState(s.overlay ? overlay_.Get() : under_.Get(), nullptr, 0xFFFFFFFF);
        context->Draw(3, 0);
        ID3D11ShaderResourceView* none[2] = {nullptr, nullptr};
        context->PSSetShaderResources(0, 2, none);
    }

private:
    static constexpr vr::TrackedDeviceIndex_t kHmd = vr::k_unTrackedDeviceIndex_Hmd;
    static constexpr vr::EVRTrackedCameraFrameType kType = vr::VRTrackedCameraFrameType_Undistorted;

    // Rohbild nur mit Kalibrierung; sonst wie bisher das von SteamVR entzerrte. Brennweiten immer vom entzerrten.
    vr::EVRTrackedCameraFrameType FrameType() const { return raw_ ? vr::VRTrackedCameraFrameType_Distorted : kType; }

    bool LoadCalibration() {
        std::filesystem::path path = region::SharedPath();
        if (path.empty()) return false;
        std::ifstream file(path.parent_path() / L"mr_camera.ini", std::ios::binary);
        if (!file) return false;
        std::string text;
        for (char c; text.size() < 8192 && file.get(c);) text += c;
        return ParseCalibration(text, calibration_);
    }

    bool CreateLut(ID3D11Device* device) {
        lutView_.Reset();
        if (lut_.empty()) return true;
        D3D11_TEXTURE2D_DESC td{};
        td.Width = 2 * kLutSize;
        td.Height = kLutSize;
        td.MipLevels = td.ArraySize = td.SampleDesc.Count = 1;
        td.Format = DXGI_FORMAT_R16G16_UNORM;
        td.Usage = D3D11_USAGE_IMMUTABLE;
        td.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        const D3D11_SUBRESOURCE_DATA data{lut_.data(), 2 * kLutSize * 4, 0};
        ComPtr<ID3D11Texture2D> texture;
        return SUCCEEDED(device->CreateTexture2D(&td, &data, &texture)) &&
               SUCCEEDED(device->CreateShaderResourceView(texture.Get(), nullptr, &lutView_));
    }

    // Kein Schritt aktiv: Filterreste verwerfen, das Rohbild wird gezeigt.
    void Idle() {
        if (denoise_ > 0.0f || clean_ > 0.0f || localContrast_ > 0.0f) return;
        latest_ = -1;
        enhanced_ = false;
    }

    static bool MakeShaders(ID3D11Device* device, const char* source, const char* name, ComPtr<ID3D11VertexShader>& vs,
                            ComPtr<ID3D11PixelShader>& ps) {
        ComPtr<ID3DBlob> vsBlob, psBlob, log;
        const size_t length = std::strlen(source);
        if (FAILED(D3DCompile(source, length, name, nullptr, nullptr, "VSMain", "vs_5_0", 0, 0, &vsBlob, &log))) return false;
        log.Reset();
        if (FAILED(D3DCompile(source, length, name, nullptr, nullptr, "PSMain", "ps_5_0", 0, 0, &psBlob, &log))) return false;
        return SUCCEEDED(device->CreateVertexShader(vsBlob->GetBufferPointer(), vsBlob->GetBufferSize(), nullptr, &vs)) &&
               SUCCEEDED(device->CreatePixelShader(psBlob->GetBufferPointer(), psBlob->GetBufferSize(), nullptr, &ps));
    }

    // Vollbilddreieck in Bildaufloesung mit den Standardzustaenden; Ziel und Quellen werden danach wieder geloest.
    void FullPass(ID3D11DeviceContext* context, ID3D11RenderTargetView* target, ID3D11VertexShader* vs,
                  ID3D11PixelShader* ps, ID3D11Buffer* constants, const float values[4], ID3D11ShaderResourceView* a,
                  ID3D11ShaderResourceView* b) {
        context->UpdateSubresource(constants, 0, nullptr, values, 0, 0);
        context->OMSetRenderTargets(1, &target, nullptr);
        const D3D11_VIEWPORT vp{0.0f, 0.0f, static_cast<float>(width_), static_cast<float>(height_), 0.0f, 1.0f};
        context->RSSetViewports(1, &vp);
        context->RSSetState(nullptr);
        context->OMSetBlendState(nullptr, nullptr, 0xFFFFFFFF);
        context->OMSetDepthStencilState(nullptr, 0);
        context->IASetInputLayout(nullptr);
        context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        context->VSSetShader(vs, nullptr, 0);
        context->GSSetShader(nullptr, nullptr, 0);
        context->HSSetShader(nullptr, nullptr, 0);
        context->DSSetShader(nullptr, nullptr, 0);
        context->PSSetShader(ps, nullptr, 0);
        context->PSSetConstantBuffers(0, 1, &constants);
        context->PSSetSamplers(0, 1, sampler_.GetAddressOf());
        ID3D11ShaderResourceView* views[2] = {a, b};
        context->PSSetShaderResources(0, 2, views);
        context->Draw(3, 0);
        ID3D11ShaderResourceView* none[2] = {nullptr, nullptr};
        context->PSSetShaderResources(0, 2, none);
        context->OMSetRenderTargets(0, nullptr, nullptr);
    }

    void Accumulate(ID3D11DeviceContext* context, bool havePrevious) {
        const int next = latest_ == 0 ? 1 : 0;
        const float strength[4] = {havePrevious ? denoise_ : 0.0f, 0, 0, 0};
        FullPass(context, historyTarget_[next].Get(), temporalVs_.Get(), temporalPs_.Get(), temporalConstants_.Get(),
                 strength, imageView_.Get(), havePrevious ? historyView_[latest_].Get() : imageView_.Get());
        latest_ = next;
    }

    // Nach Accumulate: aus dem Zeitfilter-Ergebnis (latest_) das Bild fuers Zeichnen machen.
    void Enhance(ID3D11DeviceContext* context) {
        constexpr float kMip = 4.0f;  // 16 Bildpunkte: "kleiner Bereich" des lokalen Kontrasts
        if (localContrast_ > 0.0f) context->GenerateMips(historyView_[latest_].Get());
        const float values[4] = {clean_, localContrast_, kMip, 0};
        FullPass(context, enhancedTarget_.Get(), enhanceVs_.Get(), enhancePs_.Get(), enhanceConstants_.Get(), values,
                 historyView_[latest_].Get(), nullptr);
        enhanced_ = true;
    }

    static bool Reason(const char* why) {
        Report("Eigener Passthrough nicht verfuegbar: %s", why);
        return false;
    }

    bool openvr_ = false;
    vr::IVRTrackedCamera* cam_ = nullptr;
    vr::TrackedCameraHandle_t stream_ = INVALID_TRACKED_CAMERA_HANDLE;
    Eye eyes_[2];
    bool raw_ = false;
    Calibration calibration_[2];
    std::vector<uint16_t> lut_;
    ComPtr<ID3D11ShaderResourceView> lutView_;
    Rigid sinceCapture_ = IdentityRigid();
    vr::TrackedDevicePose_t capture_{};
    std::vector<uint8_t> pixels_;
    uint32_t width_ = 0, height_ = 0, sequence_ = 0;
    float denoise_ = 0.0f, clean_ = 0.0f, localContrast_ = 0.0f;
    bool enhanced_ = false;  // enhancedView_ gilt fuer das aktuelle Bild
    int latest_ = -1;  // gueltiges Filterergebnis, -1 = Rohbild verwenden
    bool haveImage_ = false;
    bool ageReported_ = false;
    bool primed_ = false;
    std::chrono::steady_clock::time_point lastImage_{};

    ComPtr<ID3D11Texture2D> image_;
    ComPtr<ID3D11ShaderResourceView> imageView_;
    ComPtr<ID3D11VertexShader> vs_;
    ComPtr<ID3D11PixelShader> ps_;
    ComPtr<ID3D11Buffer> constants_;
    ComPtr<ID3D11SamplerState> sampler_;
    ComPtr<ID3D11BlendState> under_, overlay_;
    ComPtr<ID3D11RenderTargetView> historyTarget_[2];
    ComPtr<ID3D11ShaderResourceView> historyView_[2];
    ComPtr<ID3D11VertexShader> temporalVs_;
    ComPtr<ID3D11PixelShader> temporalPs_;
    ComPtr<ID3D11Buffer> temporalConstants_;
    ComPtr<ID3D11VertexShader> enhanceVs_;
    ComPtr<ID3D11PixelShader> enhancePs_;
    ComPtr<ID3D11Buffer> enhanceConstants_;
    ComPtr<ID3D11RenderTargetView> enhancedTarget_;
    ComPtr<ID3D11ShaderResourceView> enhancedView_;
};

}  // namespace camera
