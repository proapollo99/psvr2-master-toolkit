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
| `toolsJumpHold` (ms, 0 = aus) | Sprungfilter (`jump_filter.h`, Selbsttest `jump_filter_test.cpp`) |
| `useEnhancedHaptics` | aus = Sonys Original-Vibration, live umschaltbar |
| `toolsHapticPitch`, `toolsHapticTest` | Tonhöhe, Testimpuls |

Diagnosezeilen in `vrserver.txt`: `[LedDiag]` (sichtbare Kameras/LEDs je Sekunde), `[HaptikDiag]` (Sonys Vibrationspaket).
