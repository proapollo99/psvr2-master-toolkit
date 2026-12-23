#include "four_cameras.h"

#include "driver_interface/share_manager.h"
#include "util.h"

#include <windows.h>

#include <atomic>
#include <cstring>

namespace psvr2_toolkit {

namespace {

constexpr uint32_t kModeFourCameras = 3; // unteres und oberes Paar mit gleichem Zeitstempel, je 640x640
constexpr uint32_t kModeDefault = 0x10;  // setzt Sonys Treiber beim Verbinden
constexpr uint64_t kRequestTimeoutMs = 2000;
constexpr uint64_t kCheckIntervalMs = 250;
constexpr uint16_t kLowerPair = 0, kUpperPair = 3;
constexpr size_t kHeaderSize = 0x100;
constexpr size_t kImageSize = FourCameraMemory::kSize;

std::atomic<FourCameraMemory *> g_memory{nullptr};

template <typename T> T Read(const uint8_t *p, size_t offset) {
  T v;
  std::memcpy(&v, p + offset, sizeof(v));
  return v;
}

FourCameraMemory *CreateMemory() {
  // Das Handle bleibt absichtlich bis zum Prozessende offen.
  HANDLE mapping = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, sizeof(FourCameraMemory), L"Local\\PSVR2Tools_VierKameras");
  void *view = mapping ? MapViewOfFile(mapping, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(FourCameraMemory)) : nullptr;
  if (!view) {
    Util::DriverLog("Vier Kameras: gemeinsamer Speicher nicht verfuegbar (Fehler {})", GetLastError());
    return nullptr;
  }
  auto *memory = static_cast<FourCameraMemory *>(view);
  memory->version = FourCameraMemory::kVersion;
  return memory;
}

// Zeilenweise verschraenktes Bildpaar in zwei einzelne Bilder trennen
void CopyPair(const uint8_t *packet, uint8_t *left, uint8_t *right) {
  const uint8_t *src = packet + kHeaderSize;
  for (size_t y = 0; y < kImageSize; y++, src += 2 * kImageSize) {
    std::memcpy(left + y * kImageSize, src, kImageSize);
    std::memcpy(right + y * kImageSize, src + kImageSize, kImageSize);
  }
}

} // namespace

void FourCameras::RunFrame() {
  static uint64_t lastCheck = 0;
  static bool active = false;
  const uint64_t now = GetTickCount64();
  if (now - lastCheck < kCheckIntervalMs)
    return;
  lastCheck = now;

  static FourCameraMemory *memory = CreateMemory();
  ShareManager *share = ShareManager::GetInstance();
  if (!memory || !share)
    return;
  g_memory = memory;

  const uint64_t requestedAt = std::atomic_ref<uint64_t>(memory->requestedAt).load();
  const bool wanted = requestedAt != 0 && requestedAt <= now + kRequestTimeoutMs && now < requestedAt + kRequestTimeoutMs;
  if (!wanted && !active)
    return;

  uint32_t setting[4]{};
  share->ReadImageSetting_0x803c(setting, nullptr);
  const uint32_t mode = wanted ? kModeFourCameras : kModeDefault;
  if (setting[0] != mode) { // auch nach einem Neuverbinden, dann hat Sonys Treiber zurueckgestellt
    if (wanted) {
      uint32_t counter = 0;
      share->ReadCalib_0x50c(memory->calibration, &counter);
    }
    uint32_t next[4] = {mode, 0, 0, 0};
    share->WriteImageSetting_0x803c(next);
    Util::DriverLog("Vier Kameras: Modus {} -> {}", setting[0], mode);
  }
  active = wanted;
}

void FourCameras::OnImage(const uint8_t *packet, uint64_t ticks) {
  static uint32_t lowerTimestamp = 0, number = 0;
  static bool lowerWaiting = false;
  FourCameraMemory *memory = g_memory;
  const uint16_t type = Read<uint16_t>(packet, 0x10);
  if (!memory || (type != kLowerPair && type != kUpperPair) || Read<uint32_t>(packet, 4) != kHeaderSize + 2 * kImageSize * kImageSize)
    return;

  // Der Bild-Thread ist der einzige Schreiber; slot.number = 0 haelt Leser fern, bis alle vier Bilder da sind.
  const uint32_t timestamp = Read<uint32_t>(packet, 8);
  const uint32_t next = number + 1 == 0 ? 1 : number + 1;
  auto &slot = memory->slots[next % FourCameraMemory::kSlots];
  std::atomic_ref<uint32_t> slotNumber(slot.number);

  if (type == kLowerPair) {
    slotNumber.store(0);
    CopyPair(packet, slot.images[0], slot.images[1]);
    lowerTimestamp = timestamp;
    lowerWaiting = true;
  } else if (lowerWaiting && timestamp == lowerTimestamp) {
    CopyPair(packet, slot.images[2], slot.images[3]);
    slot.timestamp = timestamp;
    slot.ticks = ticks;
    slotNumber.store(next);
    std::atomic_ref<uint32_t>(memory->latest).store(next);
    number = next;
    lowerWaiting = false;
  }
}

} // namespace psvr2_toolkit
