#pragma once

#include <algorithm>
#include <cmath>

namespace psvr2_toolkit {

// Zaehlt absichtliche Lidschlaege (beide Augen). Ergebnis 2..4, sobald nach dem letzten Lidschlag `gap` Sekunden Ruhe ist.
struct BlinkCounter {
  static constexpr double kMinClosed = 0.05; // s: kuerzer = Messflackern
  static constexpr double kMaxClosed = 0.6;  // s: laenger = Augen bewusst zu, Folge verwerfen
  static constexpr double kMinOpen = 0.012;  // s: ein einzelner Messwert "offen" = Aussetzer; ab zwei (16 ms) echtes Oeffnen

  bool closed = false;
  double since = 0, lastEnd = 0;
  int count = 0;

  int Update(double now, bool eyesClosed, double gap) {
    if (eyesClosed != closed) {
      closed = eyesClosed;
      if (closed) {
        if (count > 0 && now - lastEnd < kMinOpen) count--; // derselbe Lidschlag geht weiter
        else since = now;
      } else {
        const double d = now - since;
        if (d > kMaxClosed) count = 0;
        else if (d >= kMinClosed) { count++; lastEnd = now; } // Augen zu = genau ein Lidschlag, egal wie lange
      }
      return 0;
    }
    if (!closed && count > 0 && now - lastEnd > gap) {
      const int n = count;
      count = 0;
      return (n >= 2 && n <= 4) ? n : 0; // 1 = normales Blinzeln, mehr als 4 = Geflatter
    }
    return 0;
  }
};

// Verweil-Klick: Kopf bleibt `seconds` lang innerhalb von kRadius -> ein Klick. Danach erst wieder nach Wegschauen.
struct Dwell {
  static constexpr double kRadius = 2.5; // Grad
  static constexpr double kWorn = 0.1;   // Grad: liegt die Brille auf dem Tisch, bewegt sie sich weniger -> kein Klick

  bool init = false, armed = false;
  static constexpr double kShow = 0.6, kHold = 0.3; // s: Ladekreis erst nach kShow, nach dem Klick kHold voll
  double anchor[3]{}, start = 0, moved = 0, clicked = -100;

  // Fuellstand des Ladekreises 0..1
  double Progress(double now, double seconds) const {
    if (now - clicked < kHold) return 1;
    return armed && moved >= kWorn && now - start >= kShow ? std::min(1.0, (now - start) / seconds) : 0;
  }

  void Reset() { *this = Dwell{}; }

  // f = Blickrichtung des Kopfs (Einheitsvektor)
  bool Update(double now, const double (&f)[3], double seconds) {
    const double dot = anchor[0] * f[0] + anchor[1] * f[1] + anchor[2] * f[2];
    const double deg = std::acos(std::max(-1.0, std::min(1.0, dot))) * 57.29577951308232;
    if (!init || deg > kRadius) {
      armed = init; // direkt nach dem Start erst nach einer Bewegung
      init = true;
      std::copy(f, f + 3, anchor);
      start = now;
      moved = 0;
      return false;
    }
    moved = std::max(moved, deg);
    if (!armed || now - start < seconds) return false;
    armed = false;
    if (moved < kWorn) return false;
    clicked = now;
    return true;
  }
};

} // namespace psvr2_toolkit
