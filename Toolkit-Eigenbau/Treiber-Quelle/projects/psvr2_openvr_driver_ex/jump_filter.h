#pragma once

#include <cmath>

namespace psvr2_toolkit {

// Sprungfilter: faengt Positionsspruenge ab, die nicht zur gemessenen Geschwindigkeit passen.
// Ausgabe = Messwert + Versatz. Echte Bewegungen passen zur Vorhersage und laufen unveraendert durch
// (keine Verzoegerung). Ein Sprung wird als Versatz ausgeglichen, holdSeconds gehalten und dann weich abgebaut.
struct JumpFilter {
  static constexpr double kMinJump = 0.04;  // m: Abweichung von der Vorhersage, ab der es ein Sprung ist
  static constexpr double kMaxOffset = 0.6; // m: groesser = Neuausrichtung, sofort uebernehmen
  static constexpr double kMaxGap = 0.03;   // s: nach laengeren Luecken ist die Vorhersage wertlos
  static constexpr double kBlendTau = 0.05; // s: weicher Abbau nach der Haltezeit

  bool init = false;
  double pos[3]{}, vel[3]{}, offset[3]{}, held = 0;

  void Reset() { *this = JumpFilter{}; }

  // position/velocity werden bei Bedarf veraendert
  void Apply(double *position, double *velocity, double dt, double holdSeconds) {
    double r[3], jump = 0;
    const bool usable = init && dt > 0 && dt <= kMaxGap;
    for (int i = 0; i < 3; i++) {
      r[i] = usable ? position[i] - (pos[i] + vel[i] * dt) : 0;
      jump += r[i] * r[i];
      pos[i] = position[i];
    }
    const bool jumped = std::sqrt(jump) > kMinJump;
    if (jumped) {
      for (int i = 0; i < 3; i++) offset[i] -= r[i];
      held = 0;
    } else {
      held += dt;
      for (int i = 0; i < 3; i++) vel[i] = velocity[i];
    }
    init = true;

    const double len = std::sqrt(offset[0] * offset[0] + offset[1] * offset[1] + offset[2] * offset[2]);
    const double keep = len > kMaxOffset ? 0.0 : held > holdSeconds ? std::exp(-dt / kBlendTau) : 1.0;
    for (int i = 0; i < 3; i++) {
      offset[i] *= keep;
      position[i] += offset[i];
      if (jumped) velocity[i] = vel[i]; // Geschwindigkeit des Sprungbilds nicht an SteamVR weitergeben
    }
  }
};

} // namespace psvr2_toolkit
