// Einstellungen (mr_region.ini): Bildverbesserung und Aussparungen lesen, pruefen, zurueckschreiben.
// Teil des Kerns: Demo, OpenXR-Layer und PSVR2 Master Tools nutzen dasselbe Format (SCHNITTSTELLE.md).
#pragma once

#include <windows.h>

#include <algorithm>
#include <charconv>
#include <cmath>
#include <filesystem>
#include <fstream>
#include <iterator>
#include <map>
#include <sstream>
#include <string>
#include <utility>
#include <vector>

namespace region {

enum class Mode { Off, Window, Box };
enum class Shape { Window, Ellipse, Box, Sphere, Custom };  // Window/Ellipse/Custom haengen am Kopf, Box/Sphere im Raum

inline bool Spatial(Shape s) { return s == Shape::Box || s == Shape::Sphere; }

constexpr const char* kShapeNames[] = {"window", "ellipse", "box", "sphere", "custom"};
constexpr const char* kTintNames[] = {"none", "warm", "green", "blue", "amber"};
// klar_*: Stufen fuer das grobe Schwarz-Weiss-Kamerabild (Rauschen mindern, Kontrast, hochskalieren, schaerfen).
constexpr const char* kPresetNames[] = {"eigene", "normal", "dunkel", "kontrast", "rauscharm", "klar_schnell", "klar_ausgewogen", "klar_beste"};
constexpr const char* kUpscaleNames[] = {"bilinear", "scharf", "kante"};  // 0 weich, 1 bikubisch scharf, 2 kantengefuehrt (FSR1 EASU)
constexpr int kShapeCount = 5, kTintCount = 5, kPresetCount = 8, kUpscaleCount = 3;
constexpr int kMaxRegions = 16;
constexpr int kMinPoints = 3, kMaxPoints = 16;  // Eckpunkte einer eigenen Form
constexpr int kSchemaVersion = 1;  // erhoehen, wenn Schluessel ihre Bedeutung aendern

// Bildverbesserung des Kamerabilds. Die Standardwerte lassen das Bild unveraendert.
struct Image {
    float brightness = 0.0f, contrast = 1.0f, gamma = 1.0f, exposure = 0.0f, sharpness = 0.0f, denoise = 0.0f;
    float zoom = 1.0f, offsetX = 0.0f, offsetY = 0.0f;
    float localContrast = 0.0f;  // 0..1: Kontrast in kleinen Bereichen anheben (Naeherung an CLAHE)
    float clean = 0.0f;          // 0..1: Rauschen je Bild nach Aehnlichkeit der Umgebung mindern (Non-Local-Means)
    int tint = 0;
    int upscale = 0;             // siehe kUpscaleNames
    bool invert = false, smooth = false;
};

// Eine Aussparung. Window/Ellipse/Custom: x, y, width, height als Anteil des Blickfelds (y von oben).
// Custom: Eckpunkte px/py relativ zur Mitte im Einheitsquadrat -0.5..0.5 (x rechts, y unten); die Form wird
// auf width x height gestreckt. Box/Sphere: Meter, y ueber dem Boden, z negativ = vorne.
struct Region {
    int id = 1;
    Shape shape = Shape::Window;
    bool enabled = true, invert = false;
    float x = 0.5f, y = 0.5f, z = 0.0f, width = 0.4f, height = 0.3f, depth = 0.4f, yawDeg = 0.0f, feather = 0.03f;
    int pointCount = 0;  // nur Custom
    float px[kMaxPoints] = {}, py[kMaxPoints] = {};
    // Window/Ellipse/Custom: world = true haelt die Form an einem Punkt im Raum fest (Schild, das beim Kopfdrehen
    // stehen bleibt). Der Punkt entsteht aus x/y (Blickrichtung) und anchorDist (Tiefe in m); eine neue anchorReq
    // loest ein erneutes Festlegen aus. hasAnchor/ax/ay/az (y ueber dem Boden) setzt nur ResolveAnchors zur Laufzeit.
    bool world = false;
    int anchorReq = 0;
    float anchorDist = 1.0f;
    bool hasAnchor = false;
    float ax = 0.0f, ay = 0.0f, az = 0.0f;
};

struct Config {
    Mode mode = Mode::Window;
    bool enabled = true;  // Hauptschalter (Layer)
    std::string apps;     // allowed_apps: Programme, in denen der Layer zeichnen darf (klein, "*" = alle); leer = keines
    bool invert = false;
    float windowCenterX = 0.5f, windowCenterY = 0.5f, windowWidth = 0.4f, windowHeight = 0.3f, feather = 0.03f;
    float boxX = 0.0f, boxY = 1.1f, boxZ = -0.8f, boxWidth = 0.6f, boxHeight = 0.4f, boxDepth = 0.4f, boxYawDeg = 0.0f;
    bool ownCamera = true, cameraFlip = false, cameraSwap = false;
    float cameraDistance = 1.5f;
    bool debugBackground = false;
    bool floorAuto = true;
    float floorHeight = 0.0f;  // nur wenn floorAuto == false
    Image image;
    int preset = 0;           // 0 = eigene Werte, sonst eingebaute Voreinstellung
    bool regionList = false;  // true: [regionN]-Abschnitte gelten, mode-Form und window_*/box_* nicht
    std::vector<Region> regions;
};

// Wirksame Bildwerte; Zoom und Verschiebung gehoeren nicht zu den Voreinstellungen.
inline Image Effective(const Config& c) {
    if (c.preset <= 0 || c.preset >= kPresetCount) return c.image;
    Image p;
    p.zoom = c.image.zoom;
    p.offsetX = c.image.offsetX;
    p.offsetY = c.image.offsetY;
    if (c.preset == 2) {  // dunkel
        p.exposure = 1.0f;
        p.gamma = 1.3f;
        p.denoise = 0.6f;
    } else if (c.preset == 3) {  // kontrast
        p.contrast = 1.4f;
        p.sharpness = 0.8f;
    } else if (c.preset == 4) {  // rauscharm
        p.denoise = 0.8f;
        p.smooth = true;
    } else if (c.preset == 5) {  // klar_schnell: nur billige Schritte
        p.denoise = 0.6f;
        p.localContrast = 0.4f;
        p.upscale = 1;
        p.sharpness = 0.4f;
    } else if (c.preset == 6) {  // klar_ausgewogen
        p.denoise = 0.8f;
        p.clean = 0.5f;
        p.localContrast = 0.5f;
        p.upscale = 2;
        p.sharpness = 0.5f;
    } else if (c.preset == 7) {  // klar_beste
        p.denoise = 1.0f;
        p.clean = 1.0f;
        p.localContrast = 0.6f;
        p.upscale = 2;
        p.sharpness = 0.6f;
    }
    return p;
}

// Aussparungen: die Abschnitte oder (alte Dateien) eine aus den Einzelschluesseln der Form `legacy`.
inline std::vector<Region> Regions(const Config& c, Mode legacy) {
    if (c.regionList) return c.regions;
    Region r;
    if (legacy == Mode::Box) {
        r.shape = Shape::Box;
        r.x = c.boxX;
        r.y = c.boxY;
        r.z = c.boxZ;
        r.width = c.boxWidth;
        r.height = c.boxHeight;
        r.depth = c.boxDepth;
        r.yawDeg = c.boxYawDeg;
    } else {
        r.invert = c.invert;
        r.x = c.windowCenterX;
        r.y = c.windowCenterY;
        r.width = c.windowWidth;
        r.height = c.windowHeight;
        r.feather = c.feather;
    }
    return {r};
}

// Standardform einer eigenen Aussparung: Sechseck.
inline void SetDefaultPoints(Region& r) {
    static const float kHex[6][2] = {{0.0f, -0.5f}, {0.5f, -0.25f}, {0.5f, 0.25f}, {0.0f, 0.5f}, {-0.5f, 0.25f}, {-0.5f, -0.25f}};
    r.pointCount = 6;
    for (int i = 0; i < 6; ++i) {
        r.px[i] = kHex[i][0];
        r.py[i] = kHex[i][1];
    }
}

// Grenzen je nach Form; NaN/inf werden durch den Standardwert ersetzt. Ungueltige Eckpunkte -> Standardform.
inline void Normalize(Region& r) {
    auto fix = [](float& v, float lo, float hi, float fallback) { v = std::isfinite(v) ? std::clamp(v, lo, hi) : fallback; };
    const bool s = Spatial(r.shape);
    fix(r.x, s ? -50.0f : 0.0f, s ? 50.0f : 1.0f, s ? 0.0f : 0.5f);
    fix(r.y, s ? -50.0f : 0.0f, s ? 50.0f : 1.0f, s ? 1.1f : 0.5f);
    fix(r.z, -50.0f, 50.0f, s ? -0.8f : 0.0f);
    fix(r.width, 0.01f, s ? 50.0f : 1.0f, s ? 0.6f : 0.4f);
    fix(r.height, 0.01f, s ? 50.0f : 1.0f, s ? 0.4f : 0.3f);
    fix(r.depth, 0.01f, 50.0f, 0.4f);
    fix(r.yawDeg, -360.0f, 360.0f, 0.0f);
    fix(r.feather, 0.0f, 0.5f, 0.03f);
    fix(r.anchorDist, 0.2f, 20.0f, 1.0f);
    r.anchorReq = std::clamp(r.anchorReq, 0, 1000000000);
    if (s) r.world = false;
    if (r.shape != Shape::Custom) return;
    bool ok = r.pointCount >= kMinPoints && r.pointCount <= kMaxPoints;
    for (int i = 0; ok && i < r.pointCount; ++i) ok = std::isfinite(r.px[i]) && std::isfinite(r.py[i]);
    if (!ok) {
        SetDefaultPoints(r);
        return;
    }
    for (int i = 0; i < r.pointCount; ++i) {
        r.px[i] = std::clamp(r.px[i], -0.5f, 0.5f);
        r.py[i] = std::clamp(r.py[i], -0.5f, 0.5f);
    }
}

inline Region DefaultRegion(int id, Shape shape) {
    Region r;
    r.id = id;
    r.shape = shape;
    if (shape == Shape::Custom) SetDefaultPoints(r);
    if (Spatial(shape)) {
        r.x = 0.0f;
        r.y = 1.1f;
        r.z = -0.8f;
        r.width = 0.6f;
        r.height = 0.4f;
    }
    return r;
}

// Kleinste freie Nummer, 0 wenn alle belegt sind.
inline int FreeId(const std::vector<Region>& regions) {
    for (int id = 1; id <= kMaxRegions; ++id) {
        if (std::none_of(regions.begin(), regions.end(), [id](const Region& r) { return r.id == id; })) return id;
    }
    return 0;
}

// Liegt der Punkt (u, v) im Blickfeldanteil innerhalb der eigenen Form? Gerade-ungerade-Regel: bei sich
// selbst schneidenden Umrissen bleiben die doppelt umschlossenen Flaechen offen. Gleiche Regel wie im Shader.
inline bool Inside(const Region& r, float u, float v) {
    if (r.shape != Shape::Custom || r.pointCount < kMinPoints || r.width <= 0.0f || r.height <= 0.0f) return false;
    const float lx = (u - r.x) / r.width, ly = (v - r.y) / r.height;
    bool in = false;
    for (int i = 0, j = r.pointCount - 1; i < r.pointCount; j = i++) {
        if ((r.py[i] > ly) != (r.py[j] > ly) &&
            lx < (r.px[j] - r.px[i]) * (ly - r.py[i]) / (r.py[j] - r.py[i]) + r.px[i]) {
            in = !in;
        }
    }
    return in;
}

// Freihand gezeichneter Umriss (Punkte im Blickfeldanteil 0..1, y von oben) -> eigene Form: Mitte und Groesse aus
// dem Umgrenzungsrechteck, Punkte darauf normiert und auf hoechstens kMaxPoints vereinfacht (Douglas-Peucker mit
// wachsender Toleranz). false bei zu wenig Punkten, Punkten ausserhalb von 0..1 sowie zu kleinen oder flachen Formen.
inline bool FromStroke(const std::vector<std::pair<float, float>>& stroke, Region& r) {
    if (stroke.size() < static_cast<size_t>(kMinPoints)) return false;
    float x0 = 2.0f, x1 = -1.0f, y0 = 2.0f, y1 = -1.0f;
    for (const auto& p : stroke) {
        if (!std::isfinite(p.first) || !std::isfinite(p.second)) return false;
        x0 = std::min(x0, p.first);
        x1 = std::max(x1, p.first);
        y0 = std::min(y0, p.second);
        y1 = std::max(y1, p.second);
    }
    const float w = x1 - x0, h = y1 - y0;
    if (w < 0.03f || h < 0.03f || w > 1.0f || h > 1.0f) return false;
    std::vector<std::pair<float, float>> pts;
    for (const auto& p : stroke) pts.emplace_back((p.first - x0) / w - 0.5f, (p.second - y0) / h - 0.5f);
    // Der Umriss schliesst sich von selbst: ein letzter Punkt nahe dem ersten ist nur der Rueckweg.
    if (pts.size() > 3 && std::hypot(pts.back().first - pts.front().first, pts.back().second - pts.front().second) < 0.15f) {
        pts.pop_back();
    }
    std::vector<std::pair<float, float>> out;
    for (float eps = 0.01f; eps < 2.0f; eps *= 1.5f) {
        std::vector<bool> keep(pts.size(), false);
        keep.front() = keep.back() = true;
        std::vector<std::pair<size_t, size_t>> todo = {{0, pts.size() - 1}};
        while (!todo.empty()) {
            const auto [a, b] = todo.back();
            todo.pop_back();
            float worst = 0.0f;
            size_t at = 0;
            const float dx = pts[b].first - pts[a].first, dy = pts[b].second - pts[a].second;
            const float len = std::hypot(dx, dy);
            for (size_t i = a + 1; i < b; ++i) {
                const float ex = pts[i].first - pts[a].first, ey = pts[i].second - pts[a].second;
                const float d = len > 1e-6f ? std::fabs(dx * ey - dy * ex) / len : std::hypot(ex, ey);
                if (d > worst) {
                    worst = d;
                    at = i;
                }
            }
            if (worst > eps) {
                keep[at] = true;
                todo.push_back({a, at});
                todo.push_back({at, b});
            }
        }
        out.clear();
        for (size_t i = 0; i < pts.size(); ++i) {
            if (keep[i]) out.push_back(pts[i]);
        }
        if (out.size() <= static_cast<size_t>(kMaxPoints)) break;
    }
    if (out.size() < static_cast<size_t>(kMinPoints) || out.size() > static_cast<size_t>(kMaxPoints)) return false;
    r.shape = Shape::Custom;
    r.x = x0 + w * 0.5f;
    r.y = y0 + h * 0.5f;
    r.width = w;
    r.height = h;
    r.pointCount = static_cast<int>(out.size());
    for (size_t i = 0; i < out.size(); ++i) {
        r.px[i] = out[i].first;
        r.py[i] = out[i].second;
    }
    Normalize(r);
    return true;
}

// Festgelegte Raumpunkte (je Aussparungsnummer), getrennt von mr_region.ini: Die Datei gehoert den Schreibern der
// Einstellungen (App, Brille), die Punkte dem, der die Kopfhaltung kennt (Layer, Demo). Ueberlebt Neustarts.
struct AnchorEntry {
    int req = 0;
    bool fixed = false;       // false: Rueckzaehlung laeuft (since), Form haengt bis dahin noch am Kopf
    double since = 0.0;
    float x = 0.0f, y = 0.0f, z = 0.0f;  // y ueber dem Boden
};
using AnchorBook = std::map<int, AnchorEntry>;

inline void RotateByQuat(const float q[4], const float v[3], float out[3]) {  // q = x, y, z, w
    const float cx = q[1] * v[2] - q[2] * v[1], cy = q[2] * v[0] - q[0] * v[2], cz = q[0] * v[1] - q[1] * v[0];
    const float dx = q[1] * cz - q[2] * cy, dy = q[2] * cx - q[0] * cz, dz = q[0] * cy - q[1] * cx;
    out[0] = v[0] + 2.0f * (q[3] * cx + dx);
    out[1] = v[1] + 2.0f * (q[3] * cy + dy);
    out[2] = v[2] + 2.0f * (q[3] * cz + dz);
}

// Legt die Raumpunkte der Aussparungen mit world = true fest und traegt sie in die Kopien ein. Ein Punkt entsteht
// nach `delay` Sekunden seit der ersten Sicht auf die Nummer anchorReq (Zeit, den Blick auf die Stelle zu richten;
// bis dahin haengt die Form am Kopf): Blickrichtung = Mitte (x, y) der Form im vereinigten Blickfeld
// (tans = tan links/rechts/oben/unten), Tiefe anchorDist. headPos/headQuat in der Lage des Spiels (x, y, z / x, y, z, w).
// Rueckgabe: ob sich das Buch geaendert hat (speichern). Aussparungen ohne world verlieren ihren Eintrag.
inline bool ResolveAnchors(std::vector<Region>& regions, AnchorBook& book, const float headPos[3], const float headQuat[4],
                           const float tans[4], float floorY, double now, double delay) {
    bool changed = false;
    for (auto it = book.begin(); it != book.end();) {
        const bool alive = std::any_of(regions.begin(), regions.end(), [&](const Region& r) {
            return r.id == it->first && r.world && !Spatial(r.shape);
        });
        if (alive) {
            ++it;
        } else {
            changed = changed || it->second.fixed;
            it = book.erase(it);
        }
    }
    bool valid = std::isfinite(floorY) && std::isfinite(static_cast<float>(now));
    for (int i = 0; i < 3; ++i) valid = valid && std::isfinite(headPos[i]);
    for (int i = 0; i < 4; ++i) valid = valid && std::isfinite(headQuat[i]) && std::isfinite(tans[i]);
    for (Region& r : regions) {
        if (!r.world || Spatial(r.shape)) continue;
        const auto found = book.find(r.id);
        if (found == book.end() || found->second.req != r.anchorReq) {
            changed = changed || (found != book.end() && found->second.fixed);
            book[r.id] = AnchorEntry{r.anchorReq, false, now, 0.0f, 0.0f, 0.0f};
        }
        AnchorEntry& e = book[r.id];
        if (!e.fixed && valid && now - e.since >= delay) {
            const float tx = tans[0] + r.x * (tans[1] - tans[0]), ty = tans[2] - r.y * (tans[2] - tans[3]);
            const float local[3] = {tx * r.anchorDist, ty * r.anchorDist, -r.anchorDist};
            float world[3];
            RotateByQuat(headQuat, local, world);
            e.x = headPos[0] + world[0];
            e.y = headPos[1] + world[1] - floorY;
            e.z = headPos[2] + world[2];
            e.fixed = true;
            changed = true;
        }
        if (e.fixed) {
            r.hasAnchor = true;
            r.ax = e.x;
            r.ay = e.y;
            r.az = e.z;
        }
    }
    return changed;
}

struct Number {
    const char* key;
    float Config::*field;
    float min, max;
};

inline const Number kNumbers[] = {
    {"window_center_x", &Config::windowCenterX, 0.0f, 1.0f}, {"window_center_y", &Config::windowCenterY, 0.0f, 1.0f},
    {"window_width", &Config::windowWidth, 0.01f, 1.0f},     {"window_height", &Config::windowHeight, 0.01f, 1.0f},
    {"feather", &Config::feather, 0.0f, 0.5f},               {"box_x", &Config::boxX, -50.0f, 50.0f},
    {"box_y", &Config::boxY, -50.0f, 50.0f},                 {"box_z", &Config::boxZ, -50.0f, 50.0f},
    {"box_width", &Config::boxWidth, 0.01f, 50.0f},          {"box_height", &Config::boxHeight, 0.01f, 50.0f},
    {"box_depth", &Config::boxDepth, 0.01f, 50.0f},          {"box_yaw_deg", &Config::boxYawDeg, -360.0f, 360.0f},
    {"camera_distance", &Config::cameraDistance, 0.3f, 20.0f},  {"floor_height", &Config::floorHeight, -5.0f, 5.0f},
};

struct ImageNumber {
    const char* key;
    float Image::*field;
    float min, max, step;
};

inline const ImageNumber kImageNumbers[] = {
    {"brightness", &Image::brightness, -0.5f, 0.5f, 0.02f}, {"contrast", &Image::contrast, 0.2f, 3.0f, 0.05f},
    {"gamma", &Image::gamma, 0.3f, 3.0f, 0.05f},            {"exposure", &Image::exposure, -3.0f, 3.0f, 0.1f},
    {"sharpness", &Image::sharpness, 0.0f, 2.0f, 0.1f},     {"denoise", &Image::denoise, 0.0f, 1.0f, 0.05f},
    {"camera_zoom", &Image::zoom, 0.5f, 4.0f, 0.05f},       {"camera_offset_x", &Image::offsetX, -0.5f, 0.5f, 0.01f},
    {"camera_offset_y", &Image::offsetY, -0.5f, 0.5f, 0.01f},
    {"local_contrast", &Image::localContrast, 0.0f, 1.0f, 0.05f}, {"clean", &Image::clean, 0.0f, 1.0f, 0.05f},
};

inline const char* kDefaultText =
    "# Mixed-Reality-Bereich. Aenderungen werden nach etwa 1 Sekunde uebernommen.\n"
    "schema_version = 1\n"
    "# false = der OpenXR-Layer veraendert nichts\n"
    "enabled = true\n"
    "# mode: off = alles ausser den Objekten ist echt, window = Fenster im Blickfeld, box = Quader im Raum\n"
    "mode = window\n"
    "# nur window: true = nur der Bereich ist virtuell, aussen die echte Umgebung\n"
    "invert = false\n"
    "# Fenster in Anteilen des Blickfelds (0..1), feather = weiche Kante (0..0.5)\n"
    "window_center_x = 0.5\n"
    "window_center_y = 0.5\n"
    "window_width = 0.4\n"
    "window_height = 0.3\n"
    "feather = 0.03\n"
    "# Quader in Metern: x rechts, y Hoehe ueber dem Boden, z negativ = vorne\n"
    "box_x = 0\n"
    "box_y = 1.1\n"
    "box_z = -0.8\n"
    "box_width = 0.6\n"
    "box_height = 0.4\n"
    "box_depth = 0.4\n"
    "box_yaw_deg = 0\n"
    "# Eigener Passthrough ueber die Brillenkamera (nur wenn kein Layer vorhanden ist)\n"
    "camera = true\n"
    "# angenommene Entfernung der Umgebung in Metern\n"
    "camera_distance = 1.5\n"
    "# falls das Bild auf dem Kopf steht bzw. die Augen vertauscht sind\n"
    "camera_flip = false\n"
    "camera_swap = false\n"
    "# Hoehe des echten Bodens im Raum in Metern; auto = aus der Kopfhoehe bestimmen\n"
    "floor_height = auto\n"
    "# true = Test-Hintergrund (Magenta/Cyan-Schachbrett) statt der dunklen Welt\n"
    "debug_background = false\n"
    "# Bildverbesserung. preset: eigene, normal, dunkel, kontrast, rauscharm, klar_schnell, klar_ausgewogen, klar_beste\n"
    "# (ausser eigene: Werte unten ruhen)\n"
    "preset = eigene\n"
    "brightness = 0\n"
    "contrast = 1\n"
    "gamma = 1\n"
    "exposure = 0\n"
    "sharpness = 0\n"
    "denoise = 0\n"
    "tint = none\n"
    "image_invert = false\n"
    "smooth = false\n"
    "# klarer machen: local_contrast 0..1, clean 0..1 (Rauschen je Bild), upscale = bilinear | scharf | kante\n"
    "local_contrast = 0\n"
    "clean = 0\n"
    "upscale = bilinear\n"
    "camera_zoom = 1\n"
    "camera_offset_x = 0\n"
    "camera_offset_y = 0\n"
    "# Mehrere Aussparungen: Abschnitte [region1] bis [region16] ans Ende setzen (siehe README) oder\n"
    "# im Menue in der Brille anlegen. Sobald es Abschnitte gibt, ruhen window_* und box_*.\n";

inline std::string Trim(const std::string& s) {
    const size_t a = s.find_first_not_of(" \t\r\n");
    if (a == std::string::npos) return {};
    return s.substr(a, s.find_last_not_of(" \t\r\n") - a + 1);
}

// Liefert den Schluessel einer Zeile "key = value" (leer bei Kommentar- oder Leerzeilen).
inline std::string SplitLine(const std::string& raw, std::string& value) {
    const std::string line = Trim(raw.substr(0, raw.find('#')));
    const size_t eq = line.find('=');
    value = eq == std::string::npos ? std::string() : Trim(line.substr(eq + 1));
    return Trim(line.substr(0, eq));
}

// "[name]" -> name; sonst false.
inline bool SectionHeader(const std::string& raw, std::string& name) {
    const std::string line = Trim(raw.substr(0, raw.find('#')));
    if (line.size() < 2 || line.front() != '[' || line.back() != ']') return false;
    name = Trim(line.substr(1, line.size() - 2));
    return true;
}

// Zahl mit Punkt oder Komma, unabhaengig vom Gebietsschema.
inline bool ParseFloat(std::string value, float& out) {
    if (value.find('.') == std::string::npos) std::replace(value.begin(), value.end(), ',', '.');
    float f = 0.0f;
    const char* end = value.data() + value.size();
    const auto r = std::from_chars(value.data(), end, f);
    if (r.ec != std::errc() || r.ptr != end || !std::isfinite(f)) return false;
    out = f;
    return true;
}

inline bool ParseBool(const std::string& value, bool& out) {
    if (value != "true" && value != "false") return false;
    out = value == "true";
    return true;
}

inline bool ParseName(const std::string& value, const char* const* names, int count, int& out) {
    for (int i = 0; i < count; ++i) {
        if (value == names[i]) {
            out = i;
            return true;
        }
    }
    return false;
}

inline bool ParseMainKey(Config& cfg, const std::string& key, const std::string& value) {
    if (key == "mode") {
        if (value != "off" && value != "window" && value != "box") return false;
        cfg.mode = value == "off" ? Mode::Off : value == "box" ? Mode::Box : Mode::Window;
        return true;
    }
    if (key == "enabled") return ParseBool(value, cfg.enabled);
    if (key == "allowed_apps") {
        if (value.size() > 512) return false;
        cfg.apps = value;
        for (char& ch : cfg.apps) ch = static_cast<char>(std::tolower(static_cast<unsigned char>(ch)));
        return true;
    }
    if (key == "invert") return ParseBool(value, cfg.invert);
    if (key == "camera") return ParseBool(value, cfg.ownCamera);
    if (key == "camera_flip") return ParseBool(value, cfg.cameraFlip);
    if (key == "camera_swap") return ParseBool(value, cfg.cameraSwap);
    if (key == "debug_background") return ParseBool(value, cfg.debugBackground);
    if (key == "image_invert") return ParseBool(value, cfg.image.invert);
    if (key == "smooth") return ParseBool(value, cfg.image.smooth);
    if (key == "tint") return ParseName(value, kTintNames, kTintCount, cfg.image.tint);
    if (key == "upscale") return ParseName(value, kUpscaleNames, kUpscaleCount, cfg.image.upscale);
    if (key == "preset") return ParseName(value, kPresetNames, kPresetCount, cfg.preset);
    if (key == "region_list") return ParseBool(value, cfg.regionList);
    float f = 0.0f;
    // Neuere Dateien werden gelesen, aber gemeldet.
    if (key == "schema_version") return ParseFloat(value, f) && f >= 1.0f && f <= static_cast<float>(kSchemaVersion);
    if (key == "floor_height" && value == "auto") {
        cfg.floorAuto = true;
        return true;
    }
    for (const Number& n : kNumbers) {
        if (key != n.key) continue;
        if (!ParseFloat(value, f)) return false;
        cfg.*n.field = std::clamp(f, n.min, n.max);
        if (key == "floor_height") cfg.floorAuto = false;
        return true;
    }
    for (const ImageNumber& n : kImageNumbers) {
        if (key != n.key) continue;
        if (!ParseFloat(value, f)) return false;
        cfg.image.*n.field = std::clamp(f, n.min, n.max);
        return true;
    }
    return false;
}

// "x,y; x,y; ..." (Punkt als Dezimalzeichen) -> 3..16 Eckpunkte; sonst false und r bleibt unveraendert.
inline bool ParsePoints(const std::string& value, Region& r) {
    float xs[kMaxPoints], ys[kMaxPoints];
    int n = 0;
    size_t pos = 0;
    while (pos <= value.size()) {
        size_t end = value.find(';', pos);
        if (end == std::string::npos) end = value.size();
        const std::string item = Trim(value.substr(pos, end - pos));
        pos = end + 1;
        if (item.empty() && end == value.size()) break;  // Semikolon am Ende erlaubt
        const size_t comma = item.find(',');
        if (n == kMaxPoints || comma == std::string::npos || item.find(',', comma + 1) != std::string::npos) return false;
        if (!ParseFloat(Trim(item.substr(0, comma)), xs[n]) || !ParseFloat(Trim(item.substr(comma + 1)), ys[n])) return false;
        ++n;
    }
    if (n < kMinPoints) return false;
    r.pointCount = n;
    std::copy(xs, xs + n, r.px);
    std::copy(ys, ys + n, r.py);
    return true;
}

inline bool ParseRegionKey(Region& r, const std::string& key, const std::string& value) {
    if (key == "type") return true;  // schon vorab ausgewertet
    if (key == "points") return r.shape == Shape::Custom && ParsePoints(value, r);
    if (key == "enabled") return ParseBool(value, r.enabled);
    if (key == "invert") return ParseBool(value, r.invert);
    if (key == "anchor") {
        if (value != "view" && value != "world") return false;
        r.world = value == "world";
        return true;
    }
    float req = 0.0f;
    if (key == "anchor_req") {  // ganze Zahl; ParseFloat genuegt, bis 1e9 ist float auf 64 genau
        if (!ParseFloat(value, req) || req != std::floor(req) || req < 0.0f) return false;
        r.anchorReq = static_cast<int>(std::min(req, 1.0e9f));
        return true;
    }
    const std::pair<const char*, float*> fields[] = {
        {"x", &r.x},           {"y", &r.y},     {"z", &r.z},           {"width", &r.width},
        {"height", &r.height}, {"depth", &r.depth}, {"yaw_deg", &r.yawDeg}, {"feather", &r.feather},
        {"anchor_dist", &r.anchorDist}};
    for (const auto& f : fields) {
        if (key == f.first) return ParseFloat(value, *f.second);
    }
    return false;
}

// "region7" -> 7, sonst 0.
inline int RegionId(const std::string& section) {
    if (section.rfind("region", 0) != 0 || section.size() < 7 || section.size() > 8) return 0;
    int id = 0;
    const char* end = section.data() + section.size();
    const auto r = std::from_chars(section.data() + 6, end, id);
    return r.ec == std::errc() && r.ptr == end && id >= 1 && id <= kMaxRegions && section[6] != '0' ? id : 0;
}

// Uebernimmt gueltige Werte in cfg; ungueltige Einzelwerte lassen den alten Wert stehen und landen in der
// Rueckgabe. Die Abschnitte werden bei jedem Aufruf vollstaendig neu aufgebaut.
inline std::vector<std::string> Parse(std::string text, Config& cfg) {
    constexpr size_t kMaxErrors = 20;
    std::vector<std::string> errors;
    auto error = [&](int number, const std::string& raw) {
        if (errors.size() < kMaxErrors) {
            errors.push_back("Zeile " + std::to_string(number) + " ignoriert: " + Trim(raw).substr(0, 80));
        }
    };
    if (text.rfind("\xEF\xBB\xBF", 0) == 0) text.erase(0, 3);  // BOM (Editor/PowerShell)
    cfg.regions.clear();
    cfg.regionList = false;

    struct Entry {
        std::string key, value, raw;
        int line;
    };
    std::vector<Entry> sections[kMaxRegions + 1];
    bool present[kMaxRegions + 1] = {};
    int current = 0;  // 0 = Hauptteil, -1 = unbekannter Abschnitt
    std::istringstream in(text);
    std::string raw, value, name;
    for (int number = 1; std::getline(in, raw); ++number) {
        if (SectionHeader(raw, name)) {
            current = RegionId(name);
            if (current == 0) {
                current = -1;
                error(number, raw);
            } else {
                if (present[current]) error(number, Trim(raw) + " (doppelt, spaetere Werte gelten)");
                present[current] = true;
            }
            continue;
        }
        const std::string key = SplitLine(raw, value);
        if (key.empty() && value.empty()) continue;
        if (current == 0) {
            if (!ParseMainKey(cfg, key, value)) error(number, raw);
        } else if (current > 0) {
            sections[current].push_back({key, value, raw, number});
        }
    }
    for (int id = 1; id <= kMaxRegions; ++id) {
        if (!present[id]) continue;
        int shape = 0;
        for (const Entry& e : sections[id]) {
            if (e.key == "type" && !ParseName(e.value, kShapeNames, kShapeCount, shape)) error(e.line, e.raw);
        }
        Region r = DefaultRegion(id, static_cast<Shape>(shape));
        for (const Entry& e : sections[id]) {
            if (!ParseRegionKey(r, e.key, e.value)) error(e.line, e.raw);
        }
        Normalize(r);
        cfg.regions.push_back(r);
        cfg.regionList = true;
    }
    return errors;
}

using Values = std::vector<std::pair<std::string, std::string>>;

inline std::string Format(float v) {
    char buf[64];
    const auto r = std::to_chars(buf, buf + sizeof(buf), v, std::chars_format::fixed, 3);
    return r.ec == std::errc() ? std::string(buf, r.ptr) : std::string("0");
}

// Ersetzt Schluessel eines Abschnitts ("" = Hauptteil); Kommentare und uebrige Zeilen bleiben erhalten.
// Fehlende Schluessel kommen ans Ende des Abschnitts, ein fehlender Abschnitt ans Ende der Datei.
// Ein BOM wuerde nach dem Einfuegen mitten in der Datei stehen und die erste Zeile unlesbar machen.
inline std::string WithoutBom(const std::string& text) {
    return text.rfind("\xEF\xBB\xBF", 0) == 0 ? text.substr(3) : text;
}

// Leer oder nur Leerraum: wird vermutlich gerade geschrieben.
inline bool Blank(const std::string& text) { return WithoutBom(text).find_first_not_of(" \t\r\n") == std::string::npos; }

inline std::string Update(const std::string& text, const std::string& section, const Values& values) {
    std::istringstream in(WithoutBom(text));
    std::string out, raw, value, current, name;
    std::vector<bool> done(values.size(), false);
    bool found = section.empty();
    auto flush = [&]() {
        for (size_t i = 0; i < values.size(); ++i) {
            if (!done[i]) out += values[i].first + " = " + values[i].second + "\n";
            done[i] = true;
        }
    };
    while (std::getline(in, raw)) {
        if (!raw.empty() && raw.back() == '\r') raw.pop_back();
        if (SectionHeader(raw, name)) {
            if (current == section && found) flush();
            current = name;
            if (current == section) found = true;
        } else if (current == section) {
            const std::string key = SplitLine(raw, value);
            for (size_t i = 0; i < values.size(); ++i) {
                if (key == values[i].first) {
                    const size_t hash = raw.find('#');  // Kommentar am Zeilenende behalten
                    raw = values[i].first + " = " + values[i].second +
                          (hash == std::string::npos ? std::string() : " " + raw.substr(hash));
                    done[i] = true;
                }
            }
        }
        out += raw + "\n";
    }
    if (!found) {
        out += "\n[" + section + "]\n";
        flush();
    } else if (current == section) {
        flush();
    }
    return out;
}

inline std::string UpdateText(const std::string& text, const std::vector<std::pair<std::string, float>>& values) {
    Values formatted;
    for (const auto& v : values) formatted.emplace_back(v.first, Format(v.second));
    return Update(text, "", formatted);
}

inline std::string RemoveSection(const std::string& text, const std::string& section) {
    std::istringstream in(WithoutBom(text));
    std::string out, raw, name, value, kept;  // kept: Kommentare am Ende des geloeschten Abschnitts
    bool skip = false;
    while (std::getline(in, raw)) {
        if (!raw.empty() && raw.back() == '\r') raw.pop_back();
        if (SectionHeader(raw, name)) {
            out += kept;
            kept.clear();
            skip = name == section;
        }
        if (!skip) {
            out += raw + "\n";
        } else if (!SectionHeader(raw, name)) {
            if (SplitLine(raw, value).empty() && value.empty()) {
                kept += raw + "\n";
            } else {
                kept.clear();
            }
        }
    }
    return out + kept;
}

inline std::string FormatPoints(const Region& r) {
    std::string out;
    for (int i = 0; i < r.pointCount; ++i) out += (i ? "; " : "") + Format(r.px[i]) + "," + Format(r.py[i]);
    return out;
}

// mr_anchor.ini: [regionN] req = ..., pos = x, y, z (nur festgelegte Punkte).
inline std::string FormatAnchors(const AnchorBook& book) {
    std::string out = "# Vom Layer verwaltet (festgelegte Raumpunkte der Aussparungen); nicht von Hand bearbeiten.\n";
    for (const auto& [id, e] : book) {
        if (!e.fixed) continue;
        out += "[region" + std::to_string(id) + "]\nreq = " + std::to_string(e.req) + "\npos = " + Format(e.x) + ", " +
               Format(e.y) + ", " + Format(e.z) + "\n";
    }
    return out;
}

inline AnchorBook ParseAnchors(const std::string& text) {
    AnchorBook book;
    std::istringstream in(WithoutBom(text));
    std::string raw, value, name;
    int id = 0;
    AnchorEntry e;
    bool havePos = false;
    auto flush = [&]() {
        if (id > 0 && havePos) {
            e.fixed = true;
            book[id] = e;
        }
        e = AnchorEntry{};
        havePos = false;
    };
    while (std::getline(in, raw)) {
        if (SectionHeader(raw, name)) {
            flush();
            id = RegionId(name);
            continue;
        }
        const std::string key = SplitLine(raw, value);
        float f = 0.0f;
        if (key == "req" && ParseFloat(value, f) && f >= 0.0f && f <= 1.0e9f) {
            e.req = static_cast<int>(f);
        } else if (key == "pos") {
            float p[3];
            const size_t a = value.find(','), b = a == std::string::npos ? a : value.find(',', a + 1);
            havePos = b != std::string::npos && ParseFloat(Trim(value.substr(0, a)), p[0]) &&
                      ParseFloat(Trim(value.substr(a + 1, b - a - 1)), p[1]) && ParseFloat(Trim(value.substr(b + 1)), p[2]);
            if (havePos) {
                e.x = std::clamp(p[0], -1000.0f, 1000.0f);
                e.y = std::clamp(p[1], -1000.0f, 1000.0f);
                e.z = std::clamp(p[2], -1000.0f, 1000.0f);
            }
        }
    }
    flush();
    return book;
}

inline Values RegionValues(const Region& r) {
    auto flag = [](bool b) { return std::string(b ? "true" : "false"); };
    Values v = {{"type", kShapeNames[static_cast<int>(r.shape)]},
            {"enabled", flag(r.enabled)},
            {"invert", flag(r.invert)},
            {"x", Format(r.x)},
            {"y", Format(r.y)},
            {"z", Format(r.z)},
            {"width", Format(r.width)},
            {"height", Format(r.height)},
            {"depth", Format(r.depth)},
            {"yaw_deg", Format(r.yawDeg)},
            {"feather", Format(r.feather)}};
    if (r.shape == Shape::Custom) v.emplace_back("points", FormatPoints(r));
    if (!Spatial(r.shape)) {
        v.emplace_back("anchor", r.world ? "world" : "view");
        v.emplace_back("anchor_req", std::to_string(r.anchorReq));
        v.emplace_back("anchor_dist", Format(r.anchorDist));
    }
    return v;
}

inline Values ImageValues(const Config& c) {
    Values v = {{"preset", kPresetNames[std::clamp(c.preset, 0, kPresetCount - 1)]},
                {"tint", kTintNames[std::clamp(c.image.tint, 0, kTintCount - 1)]},
                {"image_invert", c.image.invert ? "true" : "false"},
                {"smooth", c.image.smooth ? "true" : "false"},
                {"upscale", kUpscaleNames[std::clamp(c.image.upscale, 0, kUpscaleCount - 1)]},
                {"camera_distance", Format(c.cameraDistance)}};
    for (const ImageNumber& n : kImageNumbers) v.emplace_back(n.key, Format(c.image.*n.field));
    return v;
}

inline Values BoxValues(const Config& c) {
    return {{"box_x", Format(c.boxX)}, {"box_y", Format(c.boxY)}, {"box_z", Format(c.boxZ)},
            {"box_yaw_deg", Format(c.boxYawDeg)}};
}

// Beide Listen haben dieselben Schluessel in derselben Reihenfolge.
inline Values Differences(const Values& before, const Values& after) {
    Values out;
    for (size_t i = 0; i < after.size() && i < before.size(); ++i) {
        if (before[i].second != after[i].second) out.push_back(after[i]);
    }
    return out;
}

// Schreibt nur, was sich seit dem zuletzt gelesenen Stand (base) geaendert hat: Aenderungen der App oder
// eines Editors an anderen Werten und Abschnitten bleiben erhalten.
inline std::string UpdateChanges(std::string text, const Config& base, const Config& now) {
    Values main = Differences(ImageValues(base), ImageValues(now));
    for (const auto& v : Differences(BoxValues(base), BoxValues(now))) main.push_back(v);
    // Auch nach dem Loeschen der letzten Aussparung: sonst kaeme das alte Einzelfenster zurueck.
    if (now.regionList && (!base.regionList || now.regions.empty())) main.emplace_back("region_list", "true");
    if (!main.empty()) text = Update(text, "", main);
    auto find = [](const Config& c, int id) -> const Region* {
        for (const Region& r : c.regions) {
            if (c.regionList && r.id == id) return &r;
        }
        return nullptr;
    };
    for (int id = 1; id <= kMaxRegions; ++id) {
        const std::string section = "region" + std::to_string(id);
        const Region* before = find(base, id);
        const Region* after = find(now, id);
        if (after && !before) {
            text = Update(text, section, RegionValues(*after));
        } else if (after) {
            const Values changed = Differences(RegionValues(*before), RegionValues(*after));
            if (!changed.empty()) text = Update(text, section, changed);
        } else if (before) {
            text = RemoveSection(text, section);
        }
    }
    return text;
}

constexpr size_t kMaxFileSize = 64 * 1024;

inline bool ReadText(const std::filesystem::path& path, std::string& text) {
    std::error_code ec;
    if (!std::filesystem::is_regular_file(path, ec) || ec) return false;
    const auto size = std::filesystem::file_size(path, ec);
    if (ec || size > kMaxFileSize) return false;
    std::ifstream in(path, std::ios::binary);
    if (!in) return false;
    // Hoechstens kMaxFileSize + 1 lesen: die Datei kann zwischen Pruefen und Lesen wachsen.
    text.assign(kMaxFileSize + 1, '\0');
    in.read(&text[0], static_cast<std::streamsize>(text.size()));
    text.resize(static_cast<size_t>(in.gcount()));
    return !in.bad() && text.size() <= kMaxFileSize;
}

// Atomar: erst vollstaendig in eine temporaere Datei, dann ersetzen.
inline bool WriteText(const std::filesystem::path& path, const std::string& text, bool replace = true,
                      bool durable = true) {
    std::filesystem::path tmp = path;
    tmp += L"." + std::to_wstring(GetCurrentProcessId()) + L".tmp";  // mehrere Schreiber (Spiel, App)
    const HANDLE file =
        CreateFileW(tmp.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return false;
    DWORD written = 0;
    // Erst auf die Platte, dann umbenennen: sonst kann nach einem Stromausfall eine leere Datei bleiben.
    // Nicht schreiben, was ReadText danach ablehnen wuerde.
    const bool stored = text.size() <= kMaxFileSize &&
                        WriteFile(file, text.data(), static_cast<DWORD>(text.size()), &written, nullptr) &&
                        written == text.size() && (!durable || FlushFileBuffers(file));
    CloseHandle(file);
    const DWORD flags = (durable ? MOVEFILE_WRITE_THROUGH : 0u) | (replace ? MOVEFILE_REPLACE_EXISTING : 0u);
    if (stored && MoveFileExW(tmp.c_str(), path.c_str(), flags)) return true;
    DeleteFileW(tmp.c_str());
    return false;
}

// Uebernimmt die Controller-Lage fuer den Quader; unbrauchbare Werte (NaN/inf) lassen ihn stehen.
inline bool SetBoxPose(Config& cfg, float x, float y, float z, float yawDeg) {
    if (!std::isfinite(x) || !std::isfinite(y) || !std::isfinite(z) || !std::isfinite(yawDeg)) return false;
    cfg.boxX = std::clamp(x, -50.0f, 50.0f);
    cfg.boxY = std::clamp(y, -50.0f, 50.0f);
    cfg.boxZ = std::clamp(z, -50.0f, 50.0f);
    cfg.boxYawDeg = std::clamp(yawDeg, -360.0f, 360.0f);
    return true;
}

inline std::wstring EnvironmentValue(const wchar_t* name) {
    std::wstring buf(32768, L'\0');
    const DWORD n = GetEnvironmentVariableW(name, &buf[0], static_cast<DWORD>(buf.size()));
    buf.resize(n < buf.size() ? n : 0);
    return buf;
}

// Gemeinsame Datei von Demo, Layer und PSVR2 Master Tools: im Ordner MixedReality der Master Tools
// (%LOCALAPPDATA%\Programs\PSVR2-Master-Toolkit\MixedReality\mr_region.ini; die Layer-DLL liegt in dessen bin).
// Per Umgebungsvariable MR_REGION_INI umlenkbar. Leer, wenn kein Ordner bestimmbar ist.
inline std::filesystem::path SharedPath() {
    const std::wstring custom = EnvironmentValue(L"MR_REGION_INI");
    if (!custom.empty() && std::filesystem::path(custom).is_absolute()) return custom;
    const std::wstring local = EnvironmentValue(L"LOCALAPPDATA");
    if (local.empty()) return {};
    return std::filesystem::path(local) / L"Programs" / L"PSVR2-Master-Toolkit" / L"MixedReality" / L"mr_region.ini";
}

// Ort der Datei in frueheren Staenden (nur zum einmaligen Uebernehmen).
inline std::filesystem::path PreviousSharedPath() {
    const std::wstring local = EnvironmentValue(L"LOCALAPPDATA");
    return local.empty() ? std::filesystem::path() : std::filesystem::path(local) / L"PSVR2-MR" / L"mr_region.ini";
}

// Ordner der exe.
inline std::filesystem::path DefaultPath() {
    std::wstring buf(32768, L'\0');
    const DWORD n = GetModuleFileNameW(nullptr, &buf[0], static_cast<DWORD>(buf.size()));
    if (n == 0 || n >= buf.size()) return L"mr_region.ini";
    buf.resize(n);
    return std::filesystem::path(buf).parent_path() / L"mr_region.ini";
}

}  // namespace region
