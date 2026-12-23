// Selbsttest des Sprungwaechters. Bauen: cl /EHsc /I Treiber-Quelle\projects\psvr2_openvr_driver_ex jump_guard_test.cpp
#include "jump_guard.h"
#include <cstdio>
#include <cstdlib>
using psvr2_toolkit::JumpGuard;
static int fails = 0;
#define CHECK(c) do { if (!(c)) { printf("FEHLER Zeile %d: %s\n", __LINE__, #c); fails++; } } while (0)
static double Run(JumpGuard &g, double &t, double x, double v, double imu, int *jumped = nullptr) {
  double p[3] = {x, 0, 0}, vel[3] = {v, 0, 0};
  t += 0.002;
  bool j = g.Apply(p, vel, 0.002, imu);
  if (jumped && j) (*jumped)++;
  return p[0];
}
int main() {
  { // gleichmaessige Bewegung, 3 m/s: nie ein Eingriff
    JumpGuard g; double t = 0, x = 0; int j = 0;
    for (int i = 0; i < 2000; i++) { x += 3.0 * 0.002; double o = Run(g, t, x, 3.0, 0.5, &j); CHECK(std::fabs(o - x) < 1e-9); }
    CHECK(j == 0);
  }
  { // 12-cm-Sprung bei ruhigem Sensor, Position bleibt dort: Ausgabe bleibt stetig, danach weich wieder bei der Messung
    JumpGuard g; double t = 0, x = 0; int j = 0;
    for (int i = 0; i < 200; i++) { x += 0.5 * 0.002; Run(g, t, x, 0.5, 0.2, &j); }
    double before = x; x += 0.12;
    double o = Run(g, t, x, 0.5, 0.2, &j);
    CHECK(j == 1); CHECK(std::fabs(o - (before + 0.5 * 0.002)) < 0.002);
    for (int i = 0; i < 100; i++) { x += 0.5 * 0.002; o = Run(g, t, x, 0.5, 0.2, &j); CHECK(o < x - 0.05); } // Haltezeit 0,12 s
    for (int i = 0; i < 1500; i++) { x += 0.5 * 0.002; o = Run(g, t, x, 0.5, 0.2, &j); }          // 3 s spaeter: wieder auf der Messung
    CHECK(std::fabs(o - x) < 0.002);
  }
  { // einzelner Ausreisser (springt sofort zurueck): Ausgabe bleibt auf der Bahn, Versatz hebt sich auf
    JumpGuard g; double t = 0, x = 0; int j = 0;
    for (int i = 0; i < 200; i++) { x += 0.002; Run(g, t, x, 1.0, 0.2, &j); }
    x += 0.002; double o = Run(g, t, x + 0.11, 1.0, 0.2, &j); CHECK(std::fabs(o - x) < 0.002);
    x += 0.002; o = Run(g, t, x, 1.0, 0.2, &j); CHECK(std::fabs(o - x) < 0.002);
    for (int i = 0; i < 50; i++) { x += 0.002; o = Run(g, t, x, 1.0, 0.2, &j); CHECK(std::fabs(o - x) < 0.002); }
    CHECK(j == 2);
  }
  { // schnelle echte Bewegung mit kleiner Luecke (50 ms, 6 cm = rund 5 g) bei starkem Sensorausschlag: unveraendert durchreichen
    JumpGuard g; double p[3] = {0, 0, 0}, v[3] = {0, 0, 0};
    g.Apply(p, v, 0.002, 5.0);
    double q[3] = {0.06, 0, 0}; bool j = g.Apply(q, v, 0.05, 5.0);
    CHECK(!j); CHECK(q[0] == 0.06);
  }
  { // lange Luecke: keine Vorhersage, Neustart
    JumpGuard g; double p[3] = {0, 0, 0}, v[3] = {1, 0, 0}; g.Apply(p, v, 0.002, 0);
    double q[3] = {0.5, 0, 0}; CHECK(!g.Apply(q, v, 0.3, 0)); CHECK(q[0] == 0.5);
  }
  printf(fails ? "%d Fehler\n" : "alle Tests ok\n", fails);
  return fails ? 1 : 0;
}
