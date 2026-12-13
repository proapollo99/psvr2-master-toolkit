// Menue in der Brille: Eintraege, ihre Wirkung auf die Einstellungen und die Textflaeche.
#pragma once

#include "compositor.h"

#include <algorithm>
#include <string>
#include <vector>

namespace menu {

enum Item {
    Preset, Brightness, Contrast, Gamma, Exposure, Sharpness, Denoise, LocalContrast, Clean, Upscale, Tint, Negative, Smooth, Zoom, OffsetX, OffsetY,
    Distance, Select, Enabled, Inside, Feather, Anchor, Fix, Point, NewWindow, NewEllipse, NewBox, NewSphere, NewCustom, Draw, AddPoint,
    DeletePoint, Delete, kItemCount
};

enum Changed { kNothing = 0, kImage = 1, kRegions = 2 };

struct State {
    int row = 0;
    int selected = 1;  // Nummer der gewaehlten Aussparung
    int point = 0;     // gewaehlter Eckpunkt einer eigenen Form
};

inline region::Region* Find(std::vector<region::Region>& list, int id) {
    for (region::Region& r : list) {
        if (r.id == id) return &r;
    }
    return nullptr;
}

// Alte Dateien (eine Aussparung aus Einzelschluesseln) werden beim ersten Bearbeiten zu Abschnitten.
inline void Migrate(region::Config& c, region::Mode legacy) {
    if (c.regionList) return;
    c.regions = region::Regions(c, legacy);
    c.regionList = true;
}

// Freihand gezeichneten Umriss als neue eigene Form uebernehmen (Rueckgabe wie Change).
inline int AddStroke(region::Config& c, State& s, const std::vector<std::pair<float, float>>& stroke, region::Mode legacy) {
    region::Region r;
    if (!region::FromStroke(stroke, r)) return kNothing;
    std::vector<region::Region> current = region::Regions(c, legacy);
    const int id = region::FreeId(current);
    if (id == 0) return kNothing;
    Migrate(c, legacy);
    r.id = id;
    c.regions.push_back(r);
    std::sort(c.regions.begin(), c.regions.end(),
              [](const region::Region& a, const region::Region& b) { return a.id < b.id; });
    s.selected = id;
    s.point = 0;
    return kRegions;
}

// Index in region::kImageNumbers, -1 fuer andere Zeilen.
inline int ImageIndex(int item) {
    if (item >= Brightness && item <= Denoise) return item - Brightness;
    if (item >= Zoom && item <= OffsetY) return 6 + item - Zoom;
    if (item == LocalContrast || item == Clean) return 9 + item - LocalContrast;  // am Ende von kImageNumbers
    return -1;
}

// Wirkt auf eine Zeile: direction -1/+1 vom Stick, execute vom rechten Trigger (Aktionszeilen).
// placement liefert Lage und Drehung fuer neue Quader/Kugeln. Rueckgabe: was gespeichert werden muss.
inline int Change(region::Config& c, State& s, int item, int direction, bool execute, const region::Region& placement,
                  region::Mode legacy) {
    if (item >= NewWindow) {
        if (!execute || item == Draw) return kNothing;  // Zeichnen: Trigger halten, siehe AddStroke
        // Erst pruefen, dann umstellen: ohne Wirkung bleiben alte Dateien unangetastet.
        std::vector<region::Region> current = region::Regions(c, legacy);
        if (item == Delete ? !Find(current, s.selected) : region::FreeId(current) == 0) return kNothing;
        if (item == AddPoint || item == DeletePoint) {
            const region::Region* sel = Find(current, s.selected);
            if (!sel || sel->shape != region::Shape::Custom) return kNothing;
            if (item == AddPoint ? sel->pointCount >= region::kMaxPoints : sel->pointCount <= region::kMinPoints) return kNothing;
            Migrate(c, legacy);
            region::Region* r = Find(c.regions, s.selected);
            if (!r) return kNothing;
            const int at = std::clamp(s.point, 0, r->pointCount - 1);
            if (item == AddPoint) {  // neuer Punkt in der Mitte der Kante zum naechsten Punkt
                const int next = (at + 1) % r->pointCount;
                const float mx = 0.5f * (r->px[at] + r->px[next]), my = 0.5f * (r->py[at] + r->py[next]);
                for (int i = r->pointCount; i > at + 1; --i) {
                    r->px[i] = r->px[i - 1];
                    r->py[i] = r->py[i - 1];
                }
                r->px[at + 1] = mx;
                r->py[at + 1] = my;
                ++r->pointCount;
                s.point = at + 1;
            } else {
                for (int i = at; i + 1 < r->pointCount; ++i) {
                    r->px[i] = r->px[i + 1];
                    r->py[i] = r->py[i + 1];
                }
                --r->pointCount;
                s.point = std::min(at, r->pointCount - 1);
            }
            region::Normalize(*r);
            return kRegions;
        }
        Migrate(c, legacy);
        if (item == Delete) {
            const auto before = c.regions.size();
            c.regions.erase(std::remove_if(c.regions.begin(), c.regions.end(),
                                           [&](const region::Region& r) { return r.id == s.selected; }),
                            c.regions.end());
            if (c.regions.size() == before) return kNothing;
            s.selected = c.regions.empty() ? 1 : c.regions.front().id;
            return kRegions;
        }
        const int id = region::FreeId(c.regions);
        region::Region r = region::DefaultRegion(id, static_cast<region::Shape>(item - NewWindow));
        if (region::Spatial(r.shape)) {
            r.x = placement.x;
            r.y = placement.y;
            r.z = placement.z;
            r.yawDeg = placement.yawDeg;
            r.width = r.height = r.depth = 0.4f;
        }
        region::Normalize(r);
        c.regions.push_back(r);
        std::sort(c.regions.begin(), c.regions.end(),
                  [](const region::Region& a, const region::Region& b) { return a.id < b.id; });
        s.selected = id;
        s.point = 0;
        return kRegions;
    }
    if (execute) direction = 1;
    if (direction == 0) return kNothing;
    const int step = direction > 0 ? 1 : -1;
    auto cycle = [step](int v, int count) { return (v + step + count) % count; };

    if (item == Preset) {
        c.preset = cycle(c.preset, region::kPresetCount);
        return kImage;
    }
    if (item == Distance) {
        c.cameraDistance = std::clamp(c.cameraDistance + 0.1f * step, 0.3f, 20.0f);
        return kImage;
    }
    if (item < Distance) {
        // Wer an einer Voreinstellung dreht, uebernimmt ihre Werte als eigene.
        const bool geometry = item == Zoom || item == OffsetX || item == OffsetY;
        if (c.preset != 0 && !geometry) {
            c.image = region::Effective(c);
            c.preset = 0;
        }
        if (item == Tint) c.image.tint = cycle(c.image.tint, region::kTintCount);
        if (item == Negative) c.image.invert = !c.image.invert;
        if (item == Smooth) c.image.smooth = !c.image.smooth;
        if (item == Upscale) c.image.upscale = cycle(c.image.upscale, region::kUpscaleCount);
        const int n = ImageIndex(item);
        if (n >= 0) {
            const region::ImageNumber& k = region::kImageNumbers[n];
            float& v = c.image.*k.field;
            v = std::clamp(std::round((v + k.step * step) / k.step) * k.step, k.min, k.max);
        }
        return kImage;
    }
    if (item == Point) {
        std::vector<region::Region> list = region::Regions(c, legacy);
        const region::Region* r = Find(list, s.selected);
        if (r && r->shape == region::Shape::Custom) s.point = cycle(std::clamp(s.point, 0, r->pointCount - 1), r->pointCount);
        return kNothing;
    }
    if (item == Select) {
        const std::vector<region::Region> list = region::Regions(c, legacy);
        if (list.empty()) return kNothing;
        int index = 0;
        for (int i = 0; i < static_cast<int>(list.size()); ++i) {
            if (list[i].id == s.selected) index = i;
        }
        s.selected = list[cycle(index, static_cast<int>(list.size()))].id;
        s.point = 0;
        return kNothing;
    }
    std::vector<region::Region> current = region::Regions(c, legacy);
    if (!Find(current, s.selected)) return kNothing;
    Migrate(c, legacy);
    region::Region* r = Find(c.regions, s.selected);
    if (!r) return kNothing;
    if (item == Enabled) r->enabled = !r->enabled;
    if (item == Inside) r->invert = !r->invert;
    if (item == Feather) r->feather = std::clamp(r->feather + 0.01f * step, 0.0f, 0.5f);
    if ((item == Anchor || item == Fix) && region::Spatial(r->shape)) return kNothing;  // Quader/Kugel sind schon im Raum
    if (item == Anchor) {
        r->world = !r->world;
        if (r->world) ++r->anchorReq;
    }
    if (item == Fix && execute) {  // an der Stelle festlegen, auf die die Mitte der Form gerade zeigt (auch wenn sie am Kopf hing)
        r->world = true;
        ++r->anchorReq;
    }
    return kRegions;
}

inline std::vector<std::wstring> Lines(const region::Config& c, const State& s, region::Mode legacy) {
    static const wchar_t* const kLabels[kItemCount] = {
        L"Voreinstellung", L"Helligkeit", L"Kontrast", L"Gamma", L"Belichtung", L"Schärfe", L"Rauschfilter",
        L"Lokaler Kontrast", L"Bereinigen", L"Hochskalieren", L"Tönung", L"Negativ", L"Glätten", L"Zoom", L"Versatz X", L"Versatz Y", L"Entfernung (m)",
        L"Aussparung", L"  aktiv", L"  innen/außen", L"  weiche Kante", L"  Position", L"  hier fixieren", L"  Eckpunkt", L"Neu: Fenster", L"Neu: Ellipse",
        L"Neu: Quader", L"Neu: Kugel", L"Neu: Eigene Form", L"Neu: Freihand zeichnen", L"  Punkt einfügen", L"  Punkt löschen", L"Aussparung löschen"};
    static const wchar_t* const kPresets[] = {L"eigene", L"normal", L"dunkel", L"Kontrast", L"rauscharm",
                                              L"klar schnell", L"klar ausgew.", L"klar beste"};
    static const wchar_t* const kUpscales[] = {L"weich", L"scharf", L"Kante"};
    static const wchar_t* const kTints[] = {L"keine", L"warm", L"grün", L"blau", L"bernstein"};
    static const wchar_t* const kShapes[] = {L"Fenster", L"Ellipse", L"Quader", L"Kugel", L"Eigene"};
    auto number = [](float v) {
        wchar_t buf[32];
        std::swprintf(buf, 32, L"%.2f", v);
        return std::wstring(buf);
    };
    auto onOff = [](bool b) { return std::wstring(b ? L"an" : L"aus"); };
    const region::Image image = region::Effective(c);
    std::vector<region::Region> list = region::Regions(c, legacy);
    const region::Region* r = Find(list, s.selected);

    std::vector<std::wstring> lines = {L"Mixed Reality"};
    for (int i = 0; i < kItemCount; ++i) {
        std::wstring value;
        if (i == Preset) value = kPresets[std::clamp(c.preset, 0, region::kPresetCount - 1)];
        if (i == Tint) value = kTints[std::clamp(image.tint, 0, region::kTintCount - 1)];
        if (i == Negative) value = onOff(image.invert);
        if (i == Smooth) value = onOff(image.smooth);
        if (i == Upscale) value = kUpscales[std::clamp(image.upscale, 0, region::kUpscaleCount - 1)];
        if (i == Distance) value = number(c.cameraDistance);
        if (ImageIndex(i) >= 0) value = number(image.*region::kImageNumbers[ImageIndex(i)].field);
        if (i == Select) {
            value = r ? L"#" + std::to_wstring(r->id) + L" " + kShapes[static_cast<int>(r->shape)] : L"keine";
        }
        if (i == Enabled && r) value = onOff(r->enabled);
        if (i == Inside && r) value = region::Spatial(r->shape) ? L"-" : onOff(r->invert);
        if (i == Feather && r) value = region::Spatial(r->shape) ? L"-" : number(r->feather);
        if (i == Anchor && r) value = region::Spatial(r->shape) ? L"Raum" : r->world ? L"Raum" : L"Kopf";
        if (i == Draw) value = L"Trigger halten";
        if (i == Point && r) {
            value = r->shape == region::Shape::Custom
                        ? std::to_wstring(std::clamp(s.point, 0, r->pointCount - 1) + 1) + L"/" + std::to_wstring(r->pointCount)
                        : L"-";
        }
        std::wstring line = (i == s.row ? L"> " : L"  ") + std::wstring(kLabels[i]);
        if (!value.empty()) {
            line.resize(std::max<size_t>(line.size() + 1, 22), L' ');
            line += value;
        }
        lines.push_back(line);
    }
    lines.push_back(L"L-Stick wählen/ändern, Dreieck zu");
    lines.push_back(L"R-Trigger ausführen, R-Stick Form");
    lines.push_back(L"L-Trigger halten: ziehen");
    return lines;
}

constexpr int kPanelWidth = 512, kPanelHeight = 912, kRowHeight = 24;

inline const char* kPanelShaderSource = R"HLSL(
cbuffer Panel : register(b0) { float4x4 mvp; };
Texture2D text : register(t0);
SamplerState linearClamp : register(s0);
struct V { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
V VSMain(uint id : SV_VertexID) {
    static const float2 corners[6] = {float2(0, 0), float2(1, 0), float2(1, 1), float2(0, 0), float2(1, 1), float2(0, 1)};
    V o;
    o.uv = corners[id];
    o.pos = mul(mvp, float4(o.uv.x - 0.5, 0.5 - o.uv.y, 0, 1));
    return o;
}
float4 PSMain(V i) : SV_TARGET { return float4(text.Sample(linearClamp, i.uv).rgb, 1); }
)HLSL";

// Text mit Windows-GDI in eine Textur schreiben und als Flaeche im Raum zeichnen (keine Zusatzdateien).
class Panel {
public:
    Panel() = default;
    Panel(const Panel&) = delete;
    Panel& operator=(const Panel&) = delete;
    ~Panel() {
        if (dc_ && oldBitmap_) SelectObject(dc_, oldBitmap_);
        if (bitmap_) DeleteObject(bitmap_);
        if (font_) DeleteObject(font_);
        if (dc_) DeleteDC(dc_);
    }

    bool Create(ID3D11Device* device) {
        using Microsoft::WRL::ComPtr;
        dc_ = CreateCompatibleDC(nullptr);
        if (!dc_) return false;
        BITMAPINFO info{};
        info.bmiHeader.biSize = sizeof(info.bmiHeader);
        info.bmiHeader.biWidth = kPanelWidth;
        info.bmiHeader.biHeight = -kPanelHeight;
        info.bmiHeader.biPlanes = 1;
        info.bmiHeader.biBitCount = 32;
        info.bmiHeader.biCompression = BI_RGB;
        void* bits = nullptr;
        bitmap_ = CreateDIBSection(dc_, &info, DIB_RGB_COLORS, &bits, nullptr, 0);
        if (!bitmap_ || !bits) return false;
        bits_ = static_cast<uint32_t*>(bits);
        oldBitmap_ = SelectObject(dc_, bitmap_);
        font_ = CreateFontW(-22, 0, 0, 0, FW_NORMAL, FALSE, FALSE, FALSE, DEFAULT_CHARSET, OUT_DEFAULT_PRECIS,
                            CLIP_DEFAULT_PRECIS, ANTIALIASED_QUALITY, FIXED_PITCH | FF_MODERN, L"Consolas");
        if (!font_) return false;

        ComPtr<ID3DBlob> vs, ps, log;
        const size_t length = std::strlen(kPanelShaderSource);
        if (FAILED(D3DCompile(kPanelShaderSource, length, "panel.hlsl", nullptr, nullptr, "VSMain", "vs_5_0", 0, 0, &vs, &log))) return false;
        log.Reset();
        if (FAILED(D3DCompile(kPanelShaderSource, length, "panel.hlsl", nullptr, nullptr, "PSMain", "ps_5_0", 0, 0, &ps, &log))) return false;
        if (FAILED(device->CreateVertexShader(vs->GetBufferPointer(), vs->GetBufferSize(), nullptr, &vs_))) return false;
        if (FAILED(device->CreatePixelShader(ps->GetBufferPointer(), ps->GetBufferSize(), nullptr, &ps_))) return false;
        D3D11_BUFFER_DESC bd{};
        bd.ByteWidth = sizeof(mr::Mat4);
        bd.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
        if (FAILED(device->CreateBuffer(&bd, nullptr, &constants_))) return false;
        D3D11_SAMPLER_DESC sd{};
        sd.Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR;
        sd.AddressU = sd.AddressV = sd.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
        sd.MaxLOD = D3D11_FLOAT32_MAX;
        if (FAILED(device->CreateSamplerState(&sd, &sampler_))) return false;
        D3D11_TEXTURE2D_DESC td{};
        td.Width = kPanelWidth;
        td.Height = kPanelHeight;
        td.MipLevels = td.ArraySize = td.SampleDesc.Count = 1;
        td.Format = DXGI_FORMAT_B8G8R8A8_UNORM_SRGB;  // Byte-Reihenfolge wie im GDI-Bitmap
        td.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        return SUCCEEDED(device->CreateTexture2D(&td, nullptr, &texture_)) &&
               SUCCEEDED(device->CreateShaderResourceView(texture_.Get(), nullptr, &view_));
    }

    // Zeichnet die Zeilen; highlight = Index der hervorgehobenen Zeile. Ohne Tiefenpuffer binden.
    void Draw(ID3D11DeviceContext* context, const std::vector<std::wstring>& lines, int highlight,
              const mr::Mat4& mvp) {
        if (!view_) return;
        if (lines != shown_ || highlight != highlight_) Render(context, lines, highlight);
        context->UpdateSubresource(constants_.Get(), 0, nullptr, &mvp, 0, 0);
        context->IASetInputLayout(nullptr);
        context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        context->VSSetShader(vs_.Get(), nullptr, 0);
        context->PSSetShader(ps_.Get(), nullptr, 0);
        context->VSSetConstantBuffers(0, 1, constants_.GetAddressOf());
        context->PSSetShaderResources(0, 1, view_.GetAddressOf());
        context->PSSetSamplers(0, 1, sampler_.GetAddressOf());
        context->OMSetBlendState(nullptr, nullptr, 0xFFFFFFFF);
        context->Draw(6, 0);
        ID3D11ShaderResourceView* none = nullptr;
        context->PSSetShaderResources(0, 1, &none);
    }

private:
    void Render(ID3D11DeviceContext* context, const std::vector<std::wstring>& lines, int highlight) {
        shown_ = lines;
        highlight_ = highlight;
        auto fill = [&](int top, int bottom, COLORREF color) {
            const RECT area{0, top, kPanelWidth, bottom};
            const HBRUSH brush = CreateSolidBrush(color);
            if (!brush) return;
            FillRect(dc_, &area, brush);
            DeleteObject(brush);
        };
        fill(0, kPanelHeight, RGB(14, 18, 28));
        const HGDIOBJ oldFont = SelectObject(dc_, font_);
        SetBkMode(dc_, TRANSPARENT);
        for (int i = 0; i < static_cast<int>(lines.size()) && (i + 1) * kRowHeight <= kPanelHeight; ++i) {
            if (i == highlight) fill(i * kRowHeight, (i + 1) * kRowHeight, RGB(30, 80, 160));
            SetTextColor(dc_, i == 0 ? RGB(120, 190, 255) : RGB(235, 235, 235));
            TextOutW(dc_, 12, i * kRowHeight + 1, lines[i].c_str(), static_cast<int>(lines[i].size()));
        }
        SelectObject(dc_, oldFont);
        GdiFlush();
        context->UpdateSubresource(texture_.Get(), 0, nullptr, bits_, kPanelWidth * 4, 0);
    }

    HDC dc_ = nullptr;
    HBITMAP bitmap_ = nullptr;
    HFONT font_ = nullptr;
    HGDIOBJ oldBitmap_ = nullptr;
    uint32_t* bits_ = nullptr;
    std::vector<std::wstring> shown_;
    int highlight_ = -1;
    Microsoft::WRL::ComPtr<ID3D11VertexShader> vs_;
    Microsoft::WRL::ComPtr<ID3D11PixelShader> ps_;
    Microsoft::WRL::ComPtr<ID3D11Buffer> constants_;
    Microsoft::WRL::ComPtr<ID3D11SamplerState> sampler_;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> texture_;
    Microsoft::WRL::ComPtr<ID3D11ShaderResourceView> view_;
};

}  // namespace menu
