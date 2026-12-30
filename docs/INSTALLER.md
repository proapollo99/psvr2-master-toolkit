# Installer

Ablauf von `Installieren.ps1` (Start über `Installieren.cmd` oder die gebaute EXE):

1. Voraussetzungen prüfen: Steam, SteamVR, PlayStation VR2 App, passende Sony-Treiberversion.
2. SteamVR beenden – nur mit Zustimmung.
3. Bisherige Treiberdateien sichern.
4. PSVR2 Toolkit installieren: gemoddeter Treiber + offizielle Toolkit-/CAPI-Dateien.
5. App installieren (bringt ihre .NET-Laufzeit mit, kein Download).
6. Verknüpfungen auf Desktop und im Startmenü.
7. Erste Schritte anzeigen.

Zielordner: `%LOCALAPPDATA%\Programs\PSVR2-Master-Toolkit` – keine Administratorrechte nötig.

## Wenn Steam die PS VR2-App aktualisiert

- Steam ersetzt den Toolkit-Treiber durch Sonys Original. Die App meldet das unter **System** und setzt den gemoddeten Treiber auf Knopfdruck wieder ein (oder Installation erneut ausführen).
- Liefert Sony eine **neue Treiberversion**, installiert der Installer den gemoddeten Treiber absichtlich **nicht**, weil er dann nicht sicher passt → auf ein Toolkit-Update warten.

## Deinstallieren

Startmenü → „PSVR2 Master Toolkit deinstallieren“ bzw. `Deinstallieren.cmd`. Die Treiberdateien der PlayStation VR2 App werden auf den Stand vor der Installation zurückgesetzt; ein inzwischen von Steam eingesetzter neuerer Sony-Treiber bleibt. Foveated-Module in Spielordnern werden zurückgebaut.
