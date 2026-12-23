#pragma once

#include <openvr_driver.h>

namespace psvr2_toolkit {

// Eigenbau PSVR2-Tools: Klick am Kopf-Zeiger (Verweil-Klick ohne Controller) und Aktionen per Lidschlag.
// Ohne eine eingeschaltete Option wird nie geklickt.
class HeadClick {
public:
  /** Nach Sonys Activate der Brille: Klick-Eingaben anlegen (geklickt wird nur bei eingeschalteter Option). */
  static void Activate(vr::PropertyContainerHandle_t hmd);

  /** Bei jeder Brillen-Pose (ein Thread): Verweil-Klick pruefen und Klicks ausgeben. */
  static void OnHmdPose(const vr::DriverPose_t &pose);

  /** Lidschlag-Zustand aus dem Blickstrom (eigener Thread). */
  static void OnGaze(bool eyesClosed);
};

} // namespace psvr2_toolkit
