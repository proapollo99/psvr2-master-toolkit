# Eigenbau-Treiber

Änderungen am [PSVR2Toolkit](https://github.com/BnuuySolutions/PSVR2Toolkit) (MIT, © Bnuuy Solutions) als Patch auf Commit `96e5608`.
Enthält auch die übernommene Uhren-Synchronisation aus Upstream `8c0d8c4`.

```powershell
git clone https://github.com/BnuuySolutions/PSVR2Toolkit
git -C PSVR2Toolkit checkout 96e5608
git -C PSVR2Toolkit apply --ignore-whitespace ..\eigenbau.patch
.\build.cmd
```

| Einstellung (`playstation_vr2_ex`) | Wirkung |
|---|---|
| `toolsPoseSmoothing`, `toolsPosePitchDeg` | Zitterfilter, Handwinkel |
| `toolsJumpHold` (ms, 0 = aus) | Sprungfilter (`jump_filter.h`, Selbsttest `jump_filter_test.cpp`) |
| `useEnhancedHaptics` | aus = Sonys Original-Vibration, live umschaltbar |
| `toolsHapticPitch`, `toolsHapticTest` | Tonhöhe, Testimpuls |

Diagnosezeilen in `vrserver.txt`: `[LedDiag]` (sichtbare Kameras/LEDs je Sekunde), `[HaptikDiag]` (Sonys Vibrationspaket).
