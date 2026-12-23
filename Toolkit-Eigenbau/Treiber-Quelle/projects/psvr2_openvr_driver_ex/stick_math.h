#pragma once

// Radiale Totzone, Kennlinie und Hoechsttempo eines Sticks (ohne Abhaengigkeiten, Selbsttest: stick_math_test.cpp).

#include <algorithm>
#include <cmath>

namespace psvr2_toolkit {

// Liefert den angepassten Wert der gefragten Achse. deadzone/curve/maxOut in Prozent wie in den Einstellungen.
inline float StickAxisValue(int deadzone, int curve, int maxOut, float x, float y, bool wantX) {
  double r = std::sqrt(double(x) * x + double(y) * y);
  if (r < 1e-6) return 0.0f;
  double dz = deadzone / 100.0;
  double rc = std::min(1.0, r);
  double m = rc <= dz ? 0.0 : (rc - dz) / (1.0 - dz);
  m = std::pow(m, curve / 100.0) * (maxOut / 100.0);
  return float((wantX ? x : y) * (m / r));
}

} // namespace psvr2_toolkit
