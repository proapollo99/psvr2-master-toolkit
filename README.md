# PSVR2 Master Toolkit

Windows-App zum **Einstellen, Prüfen und Messen der PlayStation VR2 am PC** (SteamVR + PS VR2 PC-Adapter).
Version **2.15.0** · © 2026 PSVR2 Master Toolkit · früherer Projektname: *PSVR2-FramePacer*

> Freie Software unter der MIT-Lizenz (siehe [Lizenz](#lizenz)).

![Übersicht](docs/screenshots/01-uebersicht.png)

---

## Neu seit 2.4.0

- **Blick & Lidschlag** (anfangs aus): Verweil-Klick mit Ladekreis, Lidschlag-Befehle (2× Bestätigen, 3× Kontextmenü, 4× SteamVR-Menü), virtueller Controller am Kopf, Freigabe pro Spiel.
- **Blickpunkt ohne Controller** (2.12.8, anfangs aus): im SteamVR-Menü knapp vor der Menüfläche. Dazu der Schalter „Laserstrahl ausblenden“ (2.12.4).
- **Blinzeln einmessen** (2.12.0, noch nicht mit Brille getestet): misst mit Ansagen dein Blinzeln und schlägt die passende Pause zwischen zwei Lidschlägen vor.
- **Controller:** Sprungwächter und Höchsttempo für die Sticks.
- **App:** Umschalter „Standard / Erweitert“, neu gegliedertes Menü.
- **Mixed Reality** (experimentell): schärferes Kamerabild.

**Teststand:** Mit der Brille geprüft sind Verweil-Klick mit Ladekreis, Lidschlag-Befehle (2×, 3×, 4×, Stand 2.11.0), der Sprungwächter im Controller-Test, das Höchsttempo der Sticks, Mixed Reality in einem OpenXR-Spiel sowie im SteamVR-Menü der Blickpunkt samt Klickziel und der ausgeblendete Laserstrahl (2.12.6). Nicht mit der Brille geprüft sind der virtuelle Controller in VR-Apps, der mitwandernde Menüabstand (2.12.7), der Schalter „Blickpunkt anzeigen“ (2.12.8) und „Blinzeln einmessen“ (2.12.0). Mixed Reality bleibt experimentell.

## Inhalt

- [Funktionen](#funktionen)
- [Screenshots](#screenshots)
- [Voraussetzungen](#voraussetzungen)
- [Installation (Endnutzer)](#installation-endnutzer)
- [Bedienung in Kürze](#bedienung-in-kürze)
- [Projektaufbau](#projektaufbau)
- [Bauen & Testen](#bauen--testen)
- [Weitere Dokumentation](#weitere-dokumentation)
- [Lizenz](#lizenz)

## Funktionen

Die App hat zwei Ansichten, umschaltbar unten im Menü: **Standard** zeigt das Nötige, **Erweitert** zusätzlich „Erweiterte Einstellungen“ und „Experimentell“. Ausgeblendete Einstellungen wirken weiter.

| Gruppe | Seite | Zweck |
|---|---|---|
| Start | **Übersicht** | Aktueller Zustand von SteamVR, Brille und PC |
| | **Einrichtung** | Zentrieren, Höhe, Raum- und Blick-Kalibrierung |
| | **System** | Windows, NVIDIA-Treiber, SteamVR-Dienst |
| Einstellen | **SteamVR & Brille** | Bildrate, Auflösung, Motion Smoothing, Standby, Brillen-Vibration |
| | **Spiele** | Eigene Werte pro Spiel, Freigabe für Foveated Rendering sowie Blick & Lidschlag |
| Erweiterte Einstellungen | **Controller & Vibration** | Zitterfilter, Sprungwächter, Sticks mit Höchsttempo, Trigger, Finger, Vibration |
| | **Blick & Lidschlag** | Bedienen ohne Controller: Verweil-Klick und Blinzel-Befehle, Blinzeln einmessen |
| | **Foveated Rendering** | Scharf nur dort rendern, wo man hinschaut |
| Prüfen & Messen | **Gesamttest** | Alle Prüfungen nacheinander |
| | **Headset-Test** | Anschluss, Sensoren, Display, Vibration, Eye-Tracking, Tracking |
| | **Controller-Test** | Verbindungs- und Tracking-Abbrüche finden |
| | **Messung & Optimal** | Frame-Zeiten messen, Hz und Auflösung anpassen |
| Experimentell | **Mixed Reality** | Kamerabild an gewählten Stellen ins Spiel einblenden (nur OpenXR, graues Bild) |
| | **Hand & Finger** | Handtracking mit den Headset-Kameras (experimentell): Starten/Beenden, Normal (alle Finger) oder Safe (einfachere Griffe) |
| Verwalten | **Sicherungen** | Sicherung vor jeder Änderung, wiederherstellbar |
| | **Protokoll** | Was die App in dieser Sitzung getan hat |

Dazu: globale Tastenkürzel (auch im Spiel), Infobereich-Symbol, Selbsttest-Modus.

## Screenshots

<table>
  <tr>
    <td><img src="docs/screenshots/00-menue-standard.png" width="420" alt="Menü „Standard“"><br><sub>Menü „Standard“</sub></td>
    <td><img src="docs/screenshots/15-blick-lidschlag.png" width="420" alt="Blick &amp; Lidschlag"><br><sub>Blick &amp; Lidschlag</sub></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/03-spiele.png" width="420" alt="Spiele"><br><sub>Spiele</sub></td>
    <td><img src="docs/screenshots/05-feinabstimmung.png" width="420" alt="Controller &amp; Vibration"><br><sub>Controller &amp; Vibration</sub></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/06-foveated-rendering.png" width="420" alt="Foveated Rendering"><br><sub>Foveated Rendering</sub></td>
    <td><img src="docs/screenshots/07-mixed-reality.png" width="420" alt="Mixed Reality (experimentell)"><br><sub>Mixed Reality (experimentell)</sub></td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/09-gesamttest.png" width="420" alt="Gesamttest"><br><sub>Gesamttest</sub></td>
    <td><img src="docs/screenshots/10-messung-optimal.png" width="420" alt="Messung &amp; Optimal"><br><sub>Messung &amp; Optimal</sub></td>
  </tr>
</table>

Alle Seiten: [docs/BEDIENUNG.md](docs/BEDIENUNG.md)

## Voraussetzungen

- Windows 10/11 (64 Bit)
- Steam, SteamVR, „PlayStation VR2 App“ aus Steam (einmal gestartet), PS VR2 PC-Adapter
- Zum **Bauen**: .NET 11 SDK; für die C++-Module zusätzlich Visual Studio 2022 Build Tools + CMake

## Installation (Endnutzer)

1. `PSVR2-Master-Toolkit-Installation.exe` von der [Release-Seite](https://github.com/proapollo99/psvr2-master-toolkit/releases) herunterladen und starten (selbst bauen: `Installer\Installer-bauen.ps1`).
2. Der Assistent prüft Voraussetzungen, sichert die bisherigen Treiberdateien, installiert den gemoddeten Treiber + App
   nach `%LOCALAPPDATA%\Programs\PSVR2-Master-Toolkit` (keine Adminrechte) und legt Verknüpfungen an.
3. Blockiert ein Virenscanner die EXE: ZIP entpacken und `Installieren.cmd` starten.

Deinstallation: Startmenü → „PSVR2 Master Toolkit deinstallieren“. Sonys Treiberdateien werden auf den Stand vor der Installation zurückgesetzt; ein neuerer Sony-Treiber von Steam bleibt.
Details: [`Installer/LIESMICH.txt`](Installer/LIESMICH.txt) und [docs/INSTALLER.md](docs/INSTALLER.md).

## Bedienung in Kürze

1. SteamVR starten, Brille aufsetzen.
2. **Einrichtung**: Raum- und Blick-Kalibrierung (je einmalig).
3. **Headset-Test** bzw. **Gesamttest**: Brille komplett prüfen.
4. **Controller & Vibration** (Ansicht „Erweitert“): Zitterfilter, Sticks, Trigger, Finger, Vibration.

| Kürzel | Aktion |
|---|---|
| `Strg+Alt+Z` | Zentrieren |
| `Strg+Alt+↑ / ↓` | Höhe |
| `Strg+Alt+← / →` | Drehen |
| `Strg+Alt+F` | Zitterfilter an/aus |
| `Strg+Alt+V` | Brillen-Vibration |
| `Strg+Alt+G` | Blick-Kalibrierung |
| `Strg+Alt+R` | Raumkalibrierung |

Ausführlich: [docs/BEDIENUNG.md](docs/BEDIENUNG.md)

## Projektaufbau

```
Desktop/            WPF-App (C#, .NET 11) – Projekt FramePacer.csproj, EXE: PSVR2-Master-Toolkit.exe
  Core/             Logik: SteamVR-Konfig, Messung, Sicherungen, Recenter, Eye-Check, MR, NVML …
  Pages/            Eine Klasse pro Menüseite
  Controls/         Eigene Steuerelemente (Ui, ZoneMap, ShapeEditor, Overlays …)
Tests/              xUnit-Tests (79 Tests)
OpenVRBridge.cs     OpenVR-Anbindung der App
FoveatedModul/      C++: OpenVR-Proxy + OpenXR-Layer für Foveated Rendering
mr-demo/            C++: Mixed-Reality-Demo + OpenXR-API-Layer (CMake)
Toolkit-Eigenbau/   Build-Skript für den Eigenbau des PSVR2-Toolkit-Treibers
Installer/          PowerShell-Installer (bauen, installieren, deinstallieren)
docs/               Projektdokumentation
```

Nicht im Repo (per `.gitignore`): Build-Ausgaben (`bin/`, `obj/`, `App/`, `Installer/Ausgabe/`), Laufzeitdaten
(`Backups/`, `Messungen/`, `Berichte/`, Logs, Einstellungen), Fremdcode mit eigenem Git
(`FoveatedModul/deps/`, `Toolkit-Eigenbau/PSVR2Toolkit/`), Fremdprogramme (`Werkzeuge/`).
Architektur: [docs/ARCHITEKTUR.md](docs/ARCHITEKTUR.md)

## Bauen & Testen

```powershell
# .NET 11 SDK nötig (ggf. DOTNET_ROOT auf das SDK setzen)
dotnet build Desktop\FramePacer.csproj -c Release
dotnet test  Tests\FramePacer.Tests.csproj

# App veröffentlichen (Ordner App\ aktualisieren)
dotnet publish Desktop\FramePacer.csproj -c Release -r win-x64 --self-contained false -o App

# Selbsttest: ruft jede Seite auf, speichert PNGs + selftest.txt
App\PSVR2-Master-Toolkit.exe --selftest C:\Temp\selftest

# Installer bauen
pwsh -File Installer\Installer-bauen.ps1
```

C++-Module, Abhängigkeiten und Stolperfallen: [docs/BUILD.md](docs/BUILD.md)

## Weitere Dokumentation

| Dokument | Inhalt |
|---|---|
| [docs/BEDIENUNG.md](docs/BEDIENUNG.md) | Alle Seiten, Tastenkürzel, typische Abläufe |
| [docs/ARCHITEKTUR.md](docs/ARCHITEKTUR.md) | Aufbau, Datenflüsse, Dateien, Sicherungskonzept |
| [docs/BUILD.md](docs/BUILD.md) | Bauen von App, Tests, C++-Modulen, Installer |
| [docs/INSTALLER.md](docs/INSTALLER.md) | Was der Installer tut, Update-Verhalten bei Sony-Treiber-Updates |
| [mr-demo/README.md](mr-demo/README.md) | Mixed-Reality-Demo und Layer |
| [CHANGELOG.md](CHANGELOG.md) | Versionsverlauf |

## Lizenz

© 2026 PSVR2 Master Toolkit. Eigener Code unter der **MIT-Lizenz**, siehe [LICENSE](LICENSE). Nutzen, ändern und weitergeben ist erlaubt, solange der Lizenztext mit Urheberangabe erhalten bleibt. Fassungen bis 2.3.0 wurden unter der GNU GPL v3 veröffentlicht.

Enthaltene bzw. genutzte Fremdbestandteile mit eigener Lizenz:

- **PSVR2 Toolkit** (BnuuySolutions und Mitwirkende) – MIT-Lizenz; Quelle mit unseren Änderungen in `Toolkit-Eigenbau/Treiber-Quelle/`, Lizenztext dort.
- **AMD FidelityFX FSR 1.0 (EASU)**, angepasst in `mr-demo/core/camera.h` – MIT-Lizenz, siehe [mr-demo/DRITTANBIETER.md](mr-demo/DRITTANBIETER.md).
- **.NET-Laufzeit** (Microsoft) – MIT-Lizenz; wird nur vom Installer mitgeliefert.
- **Handerkennungs-Netz (nachtrainiert)** – **CC BY-NC-SA 4.0, nicht kommerziell**; nur im Installationspaket. Herkunft, Änderungen und HOT3D-Namensnennung: [HandTracking/LIZENZ-MODELLE.md](HandTracking/LIZENZ-MODELLE.md). Die MIT-Lizenz gilt dafür nicht.
- **Basisnetze** (OpenCV Zoo, MediaPipe) – Apache 2.0. **Handmodelle**: WebXR-Hand (MIT, © 2019 Amazon), Godot-XR-Hand (CC0).
- **Python und Python-Pakete** – jeweils eigene Lizenz, liegt im Paket bei.
- Sonys Treiber wird **nicht** mitgeliefert – er stammt immer aus der eigenen PlayStation VR2 App.
