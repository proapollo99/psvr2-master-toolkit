# Eigenbau-Treiber

`Treiber-Quelle/` ist der vollständige Quellcode: [PSVR2Toolkit](https://github.com/BnuuySolutions/PSVR2Toolkit) (Stand `96e5608`) mit unseren Änderungen und der Uhren-Synchronisation aus Upstream `8c0d8c4`.

**Lizenz:** Der Originalcode steht unter MIT, © Bnuuy Solutions (`Treiber-Quelle/LICENSE`). Fremdbibliotheken unter `externals/` haben eigene Lizenzen.

`build.cmd` holt beim ersten Bauen PolyHook, SDL und libusb auf festem Stand.

```powershell
.\Toolkit-Eigenbau\build.cmd
```

| Einstellung (`playstation_vr2_ex`) | Wirkung |
|---|---|
| `toolsPoseSmoothing`, `toolsPosePitchDeg` | Zitterfilter, Handwinkel |
| `toolsStickDeadzone`, `toolsStickCurve`, `toolsStickMax` (20..100 %) | Sticks: Totzone, Kennlinie, Höchsttempo |
| `toolsLedExtra` (-3..10, Standard 1) | Leuchtdauer der LED-Ringe: Teilschritte zu ~0,105 ms relativ zum Toolkit; unter 0 Aussetzer-Risiko |
| `toolsHapticStrength` (0..200 %) | Vibrationsstärke, live |
| `useEnhancedHaptics` | aus = Sonys Original-Vibration, live umschaltbar |
| `toolsHapticPitch`, `toolsHapticTest` | Tonhöhe, Testimpuls |

Diagnosezeile in `vrserver.txt`: `[LedDiag]` (sichtbare Kameras/LEDs je Sekunde, auch je Kamera: 0 = unten links, 1 = unten rechts).

**Vier Kameras:** `four_cameras.cpp` stellt die Bilder aller vier Headset-Kameras im gemeinsamen Speicher `Local\PSVR2Tools_VierKameras` bereit (Aufbau in `four_cameras.h`, Leser `HandTracking/kamera4.py`). Der Modus ist nur an, solange ein Programm ihn anfordert; so lange stehen Durchsicht und SteamVR-Kamera. Passt nur zu Sonys Treiber mit SHA-256 `AA0E1202…CFD77E6`.
Sprungwächter: `toolsJumpGuard` (Standard aus), Quelle `jump_guard.h`, Selbsttest `jump_guard_test.cpp`.

Aufzeichnung für den Controller-Test: `toolsPoseLog` (nur während des Tests an) schreibt rohe Positionen und Sensorwerte nach `%LOCALAPPDATA%\PSVR2-Master-Toolkit` (`psvr2_pose_L/R.csv`, `psvr2_imu_L/R.csv`).
