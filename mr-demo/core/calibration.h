// Eigene Entzerrung der PSVR2-Kameras: Sonys Kalibrierung (20 Werte je Kamera) auf das rohe BC4-Bild anwenden.
// Die App schreibt die Werte aus dem SteamVR-Protokoll nach mr_camera.ini.
#pragma once

#include <charconv>
#include <cmath>
#include <cstdint>
#include <string>
#include <vector>

namespace camera {

struct Calibration {
    double fx = 0, fy = 0, cx = 0, cy = 0, p[20] = {};  // Pixel des rohen 1016er Einzelbilds
};

constexpr double kRawSize = 1016.0;
constexpr int kLutSize = 512;          // Tabelle je Auge
constexpr double kMaxRadius2 = 14.0;   // tan(75 Grad)^2: darueber klappt das Polynom um

// Zeilen "cam0 = fx fy cx cy p0 ... p19" und "cam1 = ...". false, wenn eine fehlt oder Werte unplausibel sind.
inline bool ParseCalibration(const std::string& text, Calibration (&out)[2]) {
    bool found[2] = {false, false};
    size_t pos = 0;
    while (pos < text.size()) {
        size_t end = text.find('\n', pos);
        if (end == std::string::npos) end = text.size();
        const std::string line = text.substr(pos, end - pos);
        pos = end + 1;
        const size_t eq = line.find('=');
        if (eq == std::string::npos || line.compare(0, 3, "cam") != 0 || line.size() < 4) continue;
        const int cam = line[3] - '0';
        if (cam < 0 || cam > 1) continue;
        double v[24];
        int n = 0;
        const char* c = line.data() + eq + 1;
        const char* stop = line.data() + line.size();
        while (c < stop) {
            if (*c == ' ' || *c == '\t' || *c == '\r') {
                ++c;
                continue;
            }
            double value = 0;
            const auto r = std::from_chars(c, stop, value);  // unabhaengig von der Spracheinstellung des Spiels
            if (r.ec != std::errc() || !std::isfinite(value) || std::fabs(value) > 1e6 || n >= 24) return false;
            v[n++] = value;
            c = r.ptr;
        }
        if (n != 24 || v[0] < 50 || v[0] > 2000 || v[1] < 50 || v[1] > 2000 || v[2] <= 0 || v[2] >= kRawSize ||
            v[3] <= 0 || v[3] >= kRawSize) {
            return false;
        }
        Calibration& k = out[cam];
        k.fx = v[0], k.fy = v[1], k.cx = v[2], k.cy = v[3];
        for (int i = 0; i < 20; ++i) k.p[i] = v[4 + i];
        found[cam] = true;
    }
    return found[0] && found[1];
}

// Strahl (x rechts, y unten, Abstand 1) -> Position im rohen Einzelbild als Anteil 0..1. false ausserhalb des Gueltigen.
// Gegenstueck zu distort() im Handtracking (geom.py).
inline bool RawFromRay(const Calibration& k, double x, double y, double& u, double& v) {
    const double* p = k.p;
    const double r2 = x * x + y * y;
    if (!(r2 < kMaxRadius2)) return false;
    const double r8 = r2 * r2 * r2 * r2, r10 = r8 * r2, r12 = r10 * r2;
    const double num = ((p[4] * r2 + p[1]) * r2 + p[0]) * r2 + p[16] * r12 + p[15] * r10 + p[14] * r8 + 1;
    const double den = ((p[7] * r2 + p[6]) * r2 + p[5]) * r2 + p[19] * r12 + p[18] * r10 + p[17] * r8 + 1;
    const double f = num / den;
    const double xd = (p[9] * r2 + p[8]) * r2 + (2 * x * x + r2) * p[3] + 2 * x * y * p[2] + f * x;
    const double yd = (p[11] * r2 + p[10]) * r2 + (2 * y * y + r2) * p[2] + 2 * x * y * p[3] + f * y;
    // Kippung des Sensors: R = Ry(p13) * Rx(p12)
    const double ca = std::cos(p[12]), sa = std::sin(p[12]), cb = std::cos(p[13]), sb = std::sin(p[13]);
    const double xr = cb * xd + sb * sa * yd - sb * ca;
    const double yr = ca * yd + sa;
    const double zr = sb * xd - cb * sa * yd + cb * ca;
    if (!(zr > 0.05)) return false;
    u = (xr / zr * k.fx + k.cx) / kRawSize;
    v = (yr / zr * k.fy + k.cy) / kRawSize;
    return true;
}

// Speicherwert der Tabelle: Anteil -0.5..1.5 auf 0..65535; ungueltig = 0 (entspricht -0.5, also ausserhalb).
inline uint16_t LutValue(double a) {
    const double t = (a + 0.5) / 2.0;
    return static_cast<uint16_t>(t <= 0 ? 0 : t >= 1 ? 65535 : t * 65535.0 + 0.5);
}

// Tabelle fuer beide Augen nebeneinander (2*kLutSize x kLutSize, je Eintrag u und v). Sie bildet das entzerrte Bild
// (Lochkamera mit fx, fy, cx, cy als Anteil) auf das rohe ab. eyes: je Auge {fx, fy, cx, cy}.
inline std::vector<uint16_t> BuildLut(const Calibration (&k)[2], const float (&eyes)[2][4]) {
    std::vector<uint16_t> lut(static_cast<size_t>(kLutSize) * 2 * kLutSize * 2, 0);
    for (int e = 0; e < 2; ++e) {
        for (int j = 0; j < kLutSize; ++j) {
            const double y = ((j + 0.5) / kLutSize - eyes[e][3]) / eyes[e][1];
            for (int i = 0; i < kLutSize; ++i) {
                const double x = ((i + 0.5) / kLutSize - eyes[e][2]) / eyes[e][0];
                double u = 0, v = 0;
                if (!RawFromRay(k[e], x, y, u, v)) continue;
                uint16_t* out = &lut[(static_cast<size_t>(j) * 2 * kLutSize + e * kLutSize + i) * 2];
                out[0] = LutValue(u);
                out[1] = LutValue(v);
            }
        }
    }
    return lut;
}

}  // namespace camera
