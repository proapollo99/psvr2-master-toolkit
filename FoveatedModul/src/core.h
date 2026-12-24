// Gemeinsamer Kern des PSVR2-Foveated-Moduls (OpenVR-Proxy und OpenXR-Layer).
#pragma once
#include <windows.h>
#include <cstdint>
#include <string>

namespace fov {

struct Config {
    bool  enabled = true;
    bool  useGaze = true;
    float innerRadius = 0.30f;
    float midRadius = 0.55f;
    bool  outer4x4 = true;
    bool  flipX = false, flipY = false;
    float tolerance = 0.03f;
    int   eyeWidth = 0, eyeHeight = 0;
    bool  log = true;
};
extern Config g_cfg;
extern std::wstring g_dir;   // Ordner der ini/log-Datei

void Log(const char* fmt, ...);
void LoadConfig(const std::wstring& dir);

// Linsen-Projektion als Tangenten im OpenVR-Format (top < 0, Bild-y nach unten)
struct Proj { float l = -1, r = 1, t = -1, b = 1; };
void SetProjection(int eye, const Proj& p);
void SetRecommendedSize(uint32_t w, uint32_t h);

// Augenbild-Zuordnung, wenn sie exakt bekannt ist (OpenXR): Textur -> Layout
enum class Layout : int { LeftEye = 0, RightEye = 1, SideBySide = 2, Array = 3 };
void RegisterEyeResource(void* resource, Layout layout);
void ForgetEyeResource(void* resource);

// Startet Blickdaten und installiert die Grafik-Hooks (idempotent).
// api: 0 = automatisch (geladene DLLs), 11 = D3D11, 12 = D3D12
void Start(int api);
// OpenXR: zusaetzlich das echte Geraet der Anwendung einhaken (nach Start)
void HookAppDevice11(void* d3d11Device);
void HookAppDevice12(void* d3d12Device);
uint64_t EyeBinds();

}  // namespace fov
