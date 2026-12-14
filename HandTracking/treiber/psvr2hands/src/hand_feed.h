#pragma once
// Gemeinsames Speicherformat zwischen Hintergrunddienst (schreibt) und Treiber (liest).
// Name der Mapping-Datei: Local\PSVR2HandTrackingFeed. Alles little endian, keine Zeiger.
// Version 1: Posen kopfrelativ. Version 2: Posen im Treiberraum (Raw). Version 3: wie 2, dazu Flags (Modus, Aussehen)
// und je Hand Controller-Index + Versatz (Controller am Handgelenk).
#include <cstdint>
#pragma pack(push, 1)
struct HandData {
  uint32_t valid;          // 1 = Hand wird gerade von der Kamera getrackt (Finger/Tasten gueltig)
  float pinch;             // 0..1  (Daumen an Zeigefinger)
  float grip;              // 0..1  (Faust)
  uint32_t hflags;         // V3: Bit 0-7 = Controller-Geraeteindex + 1 (0 = keiner), Bit 8 = Versatz gueltig, Bit 16-23 = Handform-Variante
  float pos[3];            // Handgelenk im Treiberraum, Meter; V3 mit Bit 8: Handgelenk im Controllerraum (Versatz)
  float quat[4];           // Handgelenk-Drehung x,y,z,w (wie pos)
  float bone_pos[31][4];   // VRBoneTransform_t.position (Elternraum), w = 1
  float bone_quat[31][4];  // VRBoneTransform_t.orientation als x,y,z,w (Elternraum)
};
struct HandFeed {
  uint32_t magic;          // 'PHT1' = 0x31544850
  uint32_t version;        // 1..3
  uint32_t seq;            // ungerade = Schreibvorgang laeuft
  uint32_t flags;          // V3: Bit 0 = Controller-Modus, Bit 8-15 = Aussehen (0 quest3, 1 hell, 2 dunkel, 3 controller, 4 unsichtbar)
  double timestamp;        // Sekunden (QueryPerformanceCounter / Frequenz), vom Dienst gesetzt
  HandData hands[2];       // 0 = links, 1 = rechts
};
#pragma pack(pop)
static_assert(sizeof(HandData) == 16 + 12 + 16 + 31 * 16 * 2, "HandData Groesse");
static_assert(sizeof(HandFeed) == 24 + 2 * sizeof(HandData), "HandFeed Groesse");
constexpr uint32_t kFeedMagic = 0x31544850u;
constexpr uint32_t kFeedVersionMin = 1, kFeedVersionMax = 3;
