# Drittanbieter-Code im Mixed-Reality-Kamerapfad

## AMD FidelityFX Super Resolution 1.0 (EASU)

`core/camera.h` enthält in `kShaderSource` (Funktionen `FetchEasu`, `EasuSet`, `EasuAdd`) eine Anpassung des
Kantengefuehrten Hochskalierers (EASU) aus AMD FidelityFX FSR 1.0.

- Quelle: https://github.com/GPUOpen-Effects/FidelityFX-FSR (`ffx-fsr/ffx_fsr1.h`)
- Anpassung: 12 Einzelzugriffe statt Gather4, Berechnung im Wurzelraum (Näherung an Gamma), ein Kanal-Luma wie im Original
- Lizenz: MIT

```
Copyright (c) 2021 Advanced Micro Devices, Inc.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```

(Der Wortlaut folgt der MIT-Lizenz; den Originaltext der Quelle vor einer Weitergabe außerhalb des Projekts gegenprüfen.)

## Nicht übernommen

RCAS (Schärfen), das ReShade-Portierungen ohne Lizenzangabe nutzen, ist nicht enthalten; die Schärfung im Projekt ist
eine eigene, rauschbegrenzte Variante (`Enhance` in `kShaderSource`).
