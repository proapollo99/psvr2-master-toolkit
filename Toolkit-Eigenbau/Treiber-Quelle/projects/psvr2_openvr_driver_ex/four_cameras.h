#pragma once

// Eigenbau PSVR2-Tools: Live-Bilder aller vier Kameras fuer andere Programme (Gegenstueck: HandTracking/kamera4.py).
// Der Vier-Kamera-Modus ist nur an, solange ein Programm im gemeinsamen Speicher danach fragt. Waehrenddessen
// liefert das Headset keine BC4-Bilder, die SteamVR-Kamera (Durchsicht) steht also.

#include <cstdint>

namespace psvr2_toolkit {

/** Aufbau des gemeinsamen Speichers "Local\PSVR2Tools_VierKameras". */
struct FourCameraMemory {
  static constexpr uint32_t kVersion = 1, kSlots = 4, kSize = 640;

  struct Slot {
    uint32_t number; // Bildnummer, 0 = wird gerade beschrieben
    uint32_t timestamp; // Headset-Uhr in Mikrosekunden
    uint64_t ticks; // Aufnahmezeit als QueryPerformanceCounter
    uint8_t pad[48];
    uint8_t images[4][kSize * kSize]; // unten links, unten rechts, oben links, oben rechts; 8 Bit Grau
  };

  uint32_t version;
  uint32_t latest;      // Nummer des neuesten Bildes, liegt in slots[latest % kSlots]
  uint64_t requestedAt; // GetTickCount64 des lesenden Programms, mindestens jede Sekunde erneuern
  uint8_t pad[48];
  uint8_t calibration[0x800]; // Sonys Kalibrierblock mit allen vier Kameras
  uint8_t pad2[4096 - 64 - 0x800];
  Slot slots[kSlots];
};
static_assert(sizeof(FourCameraMemory::Slot) == 64 + 4 * 640 * 640);
static_assert(sizeof(FourCameraMemory) == 4096 + 4 * sizeof(FourCameraMemory::Slot));

class FourCameras {
public:
  /** Schaltet den Kameramodus nach Bedarf um; aus DeviceProviderProxy::RunFrame aufrufen. */
  static void RunFrame();

  /** Rohes "VI"-Paket (Kopf + Bild) aus dem Bild-Thread. */
  static void OnImage(const uint8_t *packet, uint64_t ticks);
};

} // namespace psvr2_toolkit
