#pragma once

#include <algorithm>
#include <cmath>

namespace psvr2_toolkit {

// Sprungwaechter (Option toolsJumpGuard, Standard aus): faengt Positionsspruenge der Kamera-Ortung ab, bei denen der
// Beschleunigungssensor des Controllers ruhig bleibt. Echte Bewegung laeuft immer unveraendert durch.
//
// Erkennung je Messwert: Abweichung von "letzte Position + letzte Geschwindigkeit * Zeit" ab kMinJump UND die dafuer noetige
// Beschleunigung (2*Weg/Zeit^2) ist viel groesser als alles, was der Sensor zuletzt gemessen hat.
// Handhabung: Ausgabe = Messwert + Versatz. Der Versatz haelt die Ausgabe auf der Bahn von vor dem Sprung, die Bewegung danach
// (relative Messwerte, vom Sensor gestuetzt) laeuft weiter. Nach kHold wird der Versatz weich abgebaut (kTau), nach kMaxAge
// spaetestens - der Controller haengt also nie dauerhaft falsch. Ein einzelner Ausreisser hebt sich beim Zurueckspringen selbst auf.
struct JumpGuard {
  static constexpr double kMinJump = 0.05;      // m: Abweichung von der Vorhersage, ab der es ein Kandidat ist
  static constexpr double kPlausible = 10.0;    // Faktor: noetige Beschleunigung / (gemessene + 1 g)
  static constexpr double kMaxGap = 0.1;        // s: nach laengeren Luecken ist die Vorhersage wertlos
  static constexpr double kHold = 0.12;         // s: so lange bleibt der Versatz voll stehen
  static constexpr double kMaxAge = 0.5;        // s: laenger darf ein Versatz nie bestehen (dann wird er abgebaut)
  static constexpr double kTau = 0.15;          // s: Zeitkonstante des weichen Abbaus
  static constexpr double kMaxOffset = 0.5;     // m: groesser = echte Neuausrichtung, sofort uebernehmen
  static constexpr double kGravity = 9.81;

  bool init = false;
  double raw[3]{}, vel[3]{}, offset[3]{}, held = 0, age = 0;

  void Reset() { *this = JumpGuard{}; }

  // position/velocity werden bei Bedarf veraendert. imuPeakG: groesster Ausschlag des Beschleunigungssensors der letzten ~0,1 s in g
  // (ohne die Erdbeschleunigung). Rueckgabe: true, wenn dieser Messwert als Sprung behandelt wurde.
  bool Apply(double *position, double *velocity, double dt, double imuPeakG) {
    if (!init || dt <= 0 || dt > kMaxGap) {
      for (int i = 0; i < 3; i++) { raw[i] = position[i]; vel[i] = velocity[i]; offset[i] = 0; }
      held = age = 0;
      init = true;
      return false;
    }
    dt = std::max(dt, 0.001);
    double res[3], len = 0;
    for (int i = 0; i < 3; i++) {
      res[i] = position[i] - (raw[i] + vel[i] * dt);
      len += res[i] * res[i];
      raw[i] = position[i];
    }
    len = std::sqrt(len);
    const double needed = 2.0 * len / (dt * dt);
    const bool jumped = len >= kMinJump && needed > kPlausible * (std::max(0.0, imuPeakG) + 1.0) * kGravity;
    if (jumped) {
      for (int i = 0; i < 3; i++) offset[i] -= res[i];
      held = 0;
    } else {
      held += dt;
      for (int i = 0; i < 3; i++) vel[i] = velocity[i];
    }

    double off = std::sqrt(offset[0] * offset[0] + offset[1] * offset[1] + offset[2] * offset[2]);
    if (off > kMaxOffset) { for (double &o : offset) o = 0; off = 0; }
    if (off > 1e-4) {
      age += dt;
      if (held > kHold || age > kMaxAge) {
        const double keep = std::exp(-dt / kTau);
        for (double &o : offset) o *= keep;
      }
    } else {
      for (double &o : offset) o = 0;
      age = 0;
    }
    for (int i = 0; i < 3; i++) {
      position[i] += offset[i];
      if (jumped) velocity[i] = vel[i]; // Geschwindigkeit des Sprung-Messwerts nicht an SteamVR weitergeben
    }
    return jumped;
  }
};

} // namespace psvr2_toolkit
