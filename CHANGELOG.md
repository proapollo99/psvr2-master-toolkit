# Changelog

Format angelehnt an [Keep a Changelog](https://keepachangelog.com/de/1.1.0/). Daten = Commit-Daten der lokalen Historie.

## [2.4.0] – 2026-12-23
### Hinzugefügt
- Treiber: Live-Bilder aller vier Headset-Kameras (640×640, 60 Bilder/s, vom Headset entzerrt), nur an, solange ein Programm sie anfordert; Python-Leser `HandTracking/kamera4.py`.
- Treiber: Kalibrierdaten im Treiberlog (Diagnose).
### Geändert
- Lizenz: MIT statt GNU GPL v3.

## [2.3.0] – 2026-12-20
### Hinzugefügt
- Controller-Test: Positions-Aufzeichnung des Treibers samt Beschleunigungssensor, in der Auswertung je Sprung: Fehler der Kamera-Ortung oder echte Bewegung.
- Treiber: Einstellung `toolsPoseLog` (nur während des Tests an) schreibt rohe Positionen und Sensorwerte nach `%LOCALAPPDATA%\PSVR2-Master-Toolkit`.

## [2.2.1] – 2026-12-20
### Geändert
- Name unter dem Programmtitel entfernt.
- Feinabstimmung: Hinweis „Hand-Tracking ohne Controller“ entfernt.

## [2.2.0] – 2026-12-20
### Hinzugefügt
- Controller: Tausch-Test (welcher Controller springt?) und Technik-Übersicht nach jedem Test.
- Vibration: Stärke 0–200 %, Tonhöhe, sofort spürbare Vorschau mit gemeinsamem „Übernehmen“.
- Regler „Leuchtdauer der Ringe“ (Standard: Toolkit + 0,1 ms).
- Treiber: Vibration live umschaltbar, sicherer Abbruch beim Lesen (CancelIo), Uhren-Synchronisation aus PSVR2Toolkit, Sicht-Diagnose je Kamera.
- Lizenz wieder GNU GPL v3; vollständige Treiberquelle im Repo.
- Übersicht: Karte „Wichtigste Einstellungen“; Motion Smoothing grün (aus) / rot (an).
- Spiele: OpenVR/OpenXR-Erkennung (auch außerhalb von Steam) und Foveated Rendering pro Spiel als Schalter.
- System: alle Windows-Einstellungen mit Rot/Grün und einem Knopf (zusätzlich Energieplan, PCIe-Energiesparen, Ruhezustand).

## [2.1.0] – 2026-12-12
### Hinzugefügt
- Mixed Reality als **Versuch** (experimentell): Kamerabild in gewählten Bereichen einblenden, OpenXR-Layer aus `mr-demo`.
### Geändert
- App heißt jetzt **PSVR2 Master Toolkit**: Log `PSVR2-Master-Toolkit.log`, Einstellungen `PSVR2-Master-Toolkit.json`; alte Dateien (`FramePacer.log`, `PSVR2-Tools.json`) werden beim Start migriert.
- Tests: 39.

## 2026-12-05 bis 2026-12-06
### Geändert
- Oberfläche nach Apple HIG überarbeitet: Typografie, Kontrast, Abstände, Trefferflächen, Fokus, dunkle Scrollleisten.
- Regler mit **Übernehmen**-Knopf und engerer Wertanzeige; Hinweis zu HAGS.
- Menü nach Zweck gegliedert (Start / Einstellen / Prüfen & Messen / Verwalten), Standby zu SteamVR verschoben.
### Behoben
- `steamvr.vrsettings` robust lesen/schreiben; keine leeren Sicherungen; Ausrichtungs-Sicherungen gedrosselt und zurückspielbar; alte Sicherungen werden aufgeräumt.
- Steam-Pfad robust (veralteter Registry-Eintrag).
- Review-Fixes: Wiederherstellen, Sperren, Lesen.
- Erste automatische Tests (16).

## 2026-12-05 – Ausgangsstand
- Stand vor der Fehlerbehebung (erste Versionierung).
