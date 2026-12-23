# Architektur

## Überblick

```
┌──────────────────────── PSVR2 Master Toolkit (WPF, .NET 11) ────────────────────────┐
│ MainWindow ── Navigation (Gruppen) ── Pages/*  (eine Klasse je Menüseite)            │
│                     │                                                               │
│                Core/*  (Logik, ohne UI)                                             │
│   SteamVr / VrConfig ── steamvr.vrsettings, Steam-Pfad, SteamVR starten/beenden      │
│   Backups            ── Sicherung vor jeder Änderung, Wiederherstellen               │
│   Measurement / Nvml ── Frame-Zeiten (SteamVR), NVIDIA-Werte (NVML), CPU/GPU (PDH)   │
│   Recenter / EyeCheck / HmdProbe / ControllerCheck / CameraZoneTest / DeviceMonitor │
│   Foveated / NativeFoveated ── FoveatedModul (OpenVR-Proxy, OpenXR-Layer)            │
│   MixedReality       ── mr-demo-Layer (HKCU-Eintrag, mr_region.ini)                  │
│   ToolkitApi / ToolkitGuard ── PSVR2-Toolkit-CAPI, Treiber-Wächter                   │
│   SonyConfig / WindowsTweaks / Optimizer / Hotkeys / Speech / AppLog / AppSettings   │
│                     │                                                               │
│           OpenVRBridge.cs (gemeinsam mit der Konsolenversion)                       │
└─────────────────────┼───────────────────────────────────────────────────────────────┘
                      ▼
        SteamVR (OpenVR/OpenXR) ── PS VR2-Treiber (Sony bzw. Toolkit-Eigenbau)
```

## Komponenten

| Teil | Sprache | Zweck |
|---|---|---|
| `Desktop/` | C# / WPF | Die App. `FramePacer.csproj`, Namespace `FramePacer.App` (historisch), EXE `PSVR2-Master-Toolkit.exe` |
| `OpenVRBridge.cs` | C# | P/Invoke-Anbindung an `openvr_api.dll`, von App und Konsolenversion genutzt |
| `PSVR2-FramePacer.ps1` | PowerShell 7 | Vorgänger als Konsolenmenü; gleiches Sicherungsformat |
| `FoveatedModul/` | C++17 | `openvr_api.dll`-Proxy (D3D11/12) und OpenXR-API-Layer `psvr2_foveated_xr.dll`; nutzt Blickdaten des Toolkits + NVIDIA VRS |
| `mr-demo/` | C++ / CMake | Mixed-Reality-Demo und OpenXR-API-Layer `XR_APILAYER_mr_region` (Kamerabild in Bereichen einblenden) |
| `Toolkit-Eigenbau/` | Build-Skript | Baut nur `driver_playstation_vr2.dll` aus einem Fork von BnuuySolutions/PSVR2Toolkit |
| `Installer/` | PowerShell | Baut und installiert das Gesamtpaket |
| `Tests/` | C# / xUnit | 70 Tests (u. a. Sicherungen, Konfiguration, Mixed Reality, Menü, Blick & Lidschlag) |

## Wichtige Dateien zur Laufzeit

| Datei / Ordner | Inhalt |
|---|---|
| `<Installationsordner>\PSVR2-Master-Toolkit.json` | App-Einstellungen (früher `PSVR2-Tools.json`, wird beim Start migriert) |
| `<Installationsordner>\PSVR2-Master-Toolkit.log` | Protokoll (früher `FramePacer.log`) |
| `<Installationsordner>\Backups\<Zeit>_<Grund>\` | Sicherungen |
| `<Installationsordner>\Messungen\`, `Berichte\` | Mess- und Testergebnisse |
| `%LOCALAPPDATA%\Programs\PSVR2-Master-Toolkit\MixedReality\` | MR-Layer, bewusst außerhalb von `App\` (Updates berühren ihn nicht) |
| `%LOCALAPPDATA%\Sony\PlayStation VR2\config.ini` | Sonys Einstellungen (gelesen/geschrieben über `SonyConfig`) |
| `<Steam>\config\steamvr.vrsettings` | SteamVR-Einstellungen (global + pro Spiel) |

## Sicherungskonzept

- Vor **jeder** Änderung an SteamVR-/Sony-Dateien wird automatisch gesichert.
- Wiederherstellen prüft zuerst alles (nichts halb zurückspielen), beendet SteamVR sicher (es würde die Dateien sonst beim Beenden überschreiben) und sichert jede überschriebene Datei zusätzlich in `vor-wiederherstellung`.
- Leere Dateien gelten nicht als gültige Sicherung.
- Aufräumen: von „ausrichtung“ bleiben die neuesten 20, sonst die neuesten 150; Treiber-Sicherungen werden nie gelöscht.

## Grundsätze im Code

- Prüf- und Testfunktionen lesen nur und ändern nichts.
- SteamVR-Verbindung nie im UI-Thread; die App startet SteamVR nie ungefragt.
- Steam-Pfad: der Registry-Eintrag kann veraltet sein → erster existierender Kandidat wird genommen.
- Mixed Reality: Spiele mit Anti-Cheat werden nie automatisch freigegeben.
- Tastenkürzel melden sich per Sprachansage (mit Brille sieht man den Bildschirm nicht).
