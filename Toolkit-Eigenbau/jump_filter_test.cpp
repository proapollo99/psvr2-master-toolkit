// cl /EHsc /std:c++20 /I Treiber-Quelle\projects\psvr2_openvr_driver_ex jump_filter_test.cpp
#include "jump_filter.h"
#include <cstdio>
#include <cstdlib>

using psvr2_toolkit::JumpFilter;

#define CHECK(x) if (!(x)) { std::printf("FEHLER Zeile %d: %s\n", __LINE__, #x); std::exit(1); }

int main() {
  const double dt = 0.004, hold = 0.1;
  JumpFilter f;
  double p[3]{}, v[3]{};
  auto step = [&](double x, double vx) {
    p[0] = x; p[1] = p[2] = 0; v[0] = vx; v[1] = v[2] = 0;
    f.Apply(p, v, dt, hold);
    return p[0];
  };

  // Schneller echter Schwung (8 m/s mit Beschleunigung): unveraendert
  double x = 0, vx = 0;
  for (int i = 0; i < 250; i++) { vx = vx < 8 ? vx + 0.4 : 8; x += vx * dt; CHECK(std::fabs(step(x, vx) - x) < 1e-12); }

  // Ausreisser hin und zurueck waehrend der Haltezeit: komplett weg
  f.Reset(); step(1, 0); step(1, 0);
  for (int i = 0; i < 10; i++) CHECK(std::fabs(step(1.15, 0) - 1) < 1e-9);
  CHECK(std::fabs(step(1, 0) - 1) < 1e-9);

  // Bleibende neue Position: erst gehalten, dann erreicht
  f.Reset(); step(1, 0); step(1, 0);
  CHECK(std::fabs(step(1.2, 0) - 1) < 1e-9);
  for (int i = 0; i < 20; i++) CHECK(std::fabs(step(1.2, 0) - 1) < 1e-9);
  for (int i = 0; i < 150; i++) step(1.2, 0);
  CHECK(std::fabs(p[0] - 1.2) < 0.001);

  // Neuausrichtung (weit) und Luecke: sofort uebernehmen
  f.Reset(); step(0, 0); CHECK(step(2, 0) == 2);
  f.Reset(); step(0, 0); p[0] = 0.3; f.Apply(p, v, 0.2, hold); CHECK(p[0] == 0.3);

  std::puts("JumpFilter OK");
}
