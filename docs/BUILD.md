# Bauen & Testen

## App und Tests (.NET 11)

Voraussetzung: .NET 11 SDK. Liegt es nicht global installiert vor, vorher `DOTNET_ROOT` setzen:

```powershell
$env:DOTNET_ROOT = "$env:LOCALAPPDATA\Microsoft\dotnet-sdk11"   # Beispiel: benutzerlokales SDK
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"

dotnet build Desktop\FramePacer.csproj -c Release
dotnet test  Tests\FramePacer.Tests.csproj                     # erwartet: 76/76 grün
dotnet publish Desktop\FramePacer.csproj -c Release -r win-x64 --self-contained false -o App
```

- `dotnet publish` statt nur `build`, wenn `App\` aktualisiert werden soll: nur dabei schreibt das SDK die Laufzeitsuche (zuerst `App\dotnet`) in die EXE.
- Liegen die MR-Layer-Dateien unter `mr-demo\build\layer\Release\`, kopiert der Build sie nach `MixedReality\bin`; fehlen sie, baut die App trotzdem.

### Selbsttest der fertigen App

```powershell
App\PSVR2-Master-Toolkit.exe --selftest C:\Temp\selftest
```

Ruft jede Seite auf, speichert sie als PNG und schreibt Fehler in `selftest.txt`.

## C++-Module

Benötigt Visual Studio 2022 Build Tools (C++-Workload) und CMake.

| Modul | Befehl | Abhängigkeiten (nicht im Repo) |
|---|---|---|
| FoveatedModul | `FoveatedModul\build.cmd` | `FoveatedModul\deps\`: nvapi, minhook, openxr (Header), psvr2toolkit; OpenXR-Manifest und Standard-ini kommen aus `src\` |
| mr-demo | `cmake -S mr-demo -B mr-demo\build -G "Visual Studio 17 2022" -A x64` und `cmake --build mr-demo\build --config Release` | openvr aus `FoveatedModul\deps\openvr` |
| Toolkit-Eigenbau | `Toolkit-Eigenbau\build.cmd` | Fork von BnuuySolutions/PSVR2Toolkit in `Toolkit-Eigenbau\PSVR2Toolkit\` (eigenes Git, Branch `eigenbau`) |

Die `deps`-Ordner und der Toolkit-Fork sind eigenständige Fremd-Repos und deshalb per `.gitignore` ausgeschlossen.

## Installer

```powershell
pwsh -File Installer\Installer-bauen.ps1
```

- Sucht .NET 11 in `DOTNET_ROOT`, `%LOCALAPPDATA%\Microsoft\dotnet-sdk11`, `C:\Program Files\dotnet`.
- Baut sein Payload in einem Temp-Ordner, **nicht** in `App\` → `App\` bei Bedarf separat per `dotnet publish` aktualisieren.
- Ausgabe: `Installer\Ausgabe\PSVR2-Master-Toolkit-Installation.exe` / `.zip` (nicht im Repo).
- Braucht Steam mit installierter „PlayStation VR2 App“ (offizielle Toolkit-/Sony-Dateien werden von dort gelesen).
