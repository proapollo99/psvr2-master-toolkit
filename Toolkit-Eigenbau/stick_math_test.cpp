// Selbsttest: cl /EHsc /std:c++17 stick_math_test.cpp && stick_math_test.exe
#include "Treiber-Quelle/projects/psvr2_openvr_driver_ex/stick_math.h"

#include <cmath>
#include <cstdio>

using psvr2_toolkit::StickAxisValue;

static int fails = 0;
static void Check(const char *what, float got, float want) {
  if (std::fabs(got - want) > 1e-4f) { std::printf("FEHLER %s: %f statt %f\n", what, got, want); fails++; }
}

int main() {
  Check("neutral", StickAxisValue(0, 100, 100, 0.5f, 0, true), 0.5f);
  Check("Vollausschlag 40 %", StickAxisValue(0, 100, 40, 1, 0, true), 0.4f);
  Check("negativ 40 %", StickAxisValue(0, 100, 40, 0, -1, false), -0.4f);
  Check("Kennlinie + Tempo", StickAxisValue(0, 300, 50, 0.5f, 0, true), 0.0625f);
  Check("Totzone", StickAxisValue(20, 100, 50, 0.1f, 0, true), 0.0f);
  Check("Diagonale begrenzt", std::hypot(StickAxisValue(0, 100, 40, 1, 1, true), StickAxisValue(0, 100, 40, 1, 1, false)), 0.4f);
  Check("Mitte", StickAxisValue(0, 100, 40, 0, 0, true), 0.0f);
  if (!fails) std::printf("stick_math: alle Tests bestanden\n");
  return fails ? 1 : 0;
}
