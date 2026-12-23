// Selbsttest: cl /EHsc /std:c++17 head_click_test.cpp && head_click_test.exe
#include "Treiber-Quelle/projects/psvr2_openvr_driver_ex/head_click_logic.h"
#include <cstdio>
using namespace psvr2_toolkit;
static int fails = 0;
#define CHECK(x) do { if (!(x)) { printf("FEHLER Zeile %d: %s\n", __LINE__, #x); fails++; } } while (0)

// n Lidschlaege (closed s zu, open s auf), danach 1 s Ruhe; liefert die gemeldete Zahl
static int Blinks(int n, double closed, double open) {
  BlinkCounter c;
  double t = 0;
  int result = 0;
  auto run = [&](bool shut, double d) { for (double e = t + d; t < e; t += 0.008) if (int r = c.Update(t, shut, 0.30)) result = r; };
  run(false, 0.2);
  for (int i = 0; i < n; i++) { run(true, closed); run(false, open); }
  run(false, 1.0);
  return result;
}

// Kopf haelt `deg` Grad Zittern; liefert die Zahl der Klicks in `seconds`
static int Clicks(double jitter, double seconds, bool lookAround) {
  Dwell d;
  int clicks = 0;
  for (int i = 0; i < seconds * 100; i++) {
    const double t = i / 100.0;
    double deg = (i % 2) * jitter + (lookAround && t > 1.0 ? 20.0 : 0.0);
    const double a = deg / 57.29577951308232, f[3] = {std::sin(a), 0, -std::cos(a)};
    if (d.Update(t, f, 5.0)) clicks++;
  }
  return clicks;
}

int main() {
  CHECK(Blinks(1, 0.15, 0.2) == 0);
  CHECK(Blinks(2, 0.15, 0.2) == 2);
  CHECK(Blinks(3, 0.15, 0.2) == 3);
  CHECK(Blinks(4, 0.15, 0.2) == 4);
  CHECK(Blinks(5, 0.15, 0.2) == 0);
  CHECK(Blinks(2, 0.2, 0.24) == 2);   // laengste gemessene absichtliche Pause
  CHECK(Blinks(2, 0.2, 0.38) == 0);   // kuerzeste gemessene natuerliche Pause
  CHECK(Blinks(2, 0.15, 0.008) == 0); // Aussetzer mitten im Lidschlag zaehlt nicht doppelt
  CHECK(Blinks(2, 0.15, 0.7) == 0);   // zu weit auseinander
  CHECK(Blinks(2, 1.0, 0.2) == 0);    // Augen lange zu
  CHECK(Blinks(1, 0.55, 0.2) == 0);   // Augen laenger zu bleibt ein Lidschlag
  CHECK(Blinks(2, 0.45, 0.2) == 2);
  CHECK(Blinks(2, 0.15, 0.016) == 2); // kurzes echtes Oeffnen (zwei Messwerte) trennt
  CHECK(Blinks(3, 0.02, 0.2) == 0);   // Flackern
  CHECK(Clicks(0.5, 20, false) == 0); // ohne vorherige Bewegung nie
  CHECK(Clicks(0.5, 20, true) == 1);  // hinschauen -> genau ein Klick
  CHECK(Clicks(0.0, 20, true) == 0);  // Brille liegt still
  CHECK(Clicks(0.5, 5.5, true) == 0); // noch keine 5 s
  // Ladekreis: leer bis 0,6 s, waechst, beim Klick kurz voll, danach leer
  Dwell d;
  const double weg[3] = {0, 0, -1}, ziel[3] = {sin(0.1745), 0, -cos(0.1745)}, nah[3] = {sin(0.1780), 0, -cos(0.1780)}; // 10 Grad, dann 0,2 Grad daneben
  d.Update(0, weg, 5); d.Update(1, ziel, 5); d.Update(1.1, nah, 5);
  CHECK(d.Progress(1.5, 5) == 0);
  CHECK(d.Progress(3.5, 5) > 0.49 && d.Progress(3.5, 5) < 0.51);
  CHECK(d.Update(6.1, ziel, 5));
  CHECK(d.Progress(6.2, 5) == 1);
  CHECK(d.Progress(6.5, 5) == 0);
  printf(fails ? "%d Fehler\n" : "OK\n", fails);
  return fails != 0;
}
