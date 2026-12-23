#pragma once

#include <openvr_driver.h>

namespace psvr2_toolkit {

// Virtueller rechter Controller am Kopf, damit Trigger, Griff und Kreuz-Taste auch ohne echte Controller bei Programmen ankommen.
// Er meldet sich nur, wenn eine Blick-Option an ist und kein anderer Controller verbunden ist (auch nicht vom Handtracking);
// sonst ist er fuer SteamVR abgeschaltet. Alle Aufrufe ausser Activate kommen aus dem Thread der Brillen-Pose.
class GazeController : public vr::ITrackedDeviceServerDriver {
public:
  static GazeController *Instance();

  /** Welche anderen Controller sind verbunden: echte bzw. irgendeiner (auch Handtracking)? Hoechstens alle 0,25 s neu gefragt. */
  struct Others { bool real, any; };
  Others OthersConnected(long long nowMs);

  /** Pose nachfuehren (Kopf-Pose) bzw. abschalten. */
  void Update(bool wanted, const vr::DriverPose_t &hmd, long long nowMs);

  /** true: Geraet ist fuer SteamVR da und nimmt Tasten an. */
  bool Active() const;

  void Confirm(); // Trigger (im SteamVR-Menue = linke Maustaste)
  void Context(); // Kreuz-Taste und Griff (im SteamVR-Menue = rechte Maustaste)

  vr::EVRInitError Activate(uint32_t unObjectId) override;
  void Deactivate() override;
  void EnterStandby() override {}
  void *GetComponent(const char *) override { return nullptr; }
  void DebugRequest(const char *, char *pchResponseBuffer, uint32_t unResponseBufferSize) override {
    if (unResponseBufferSize > 0) pchResponseBuffer[0] = 0;
  }
  vr::DriverPose_t GetPose() override;

private:
  void Press(bool trigger, bool down);
};

} // namespace psvr2_toolkit
