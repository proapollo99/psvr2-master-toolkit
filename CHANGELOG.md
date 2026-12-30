# Changelog

Format angelehnt an [Keep a Changelog](https://keepachangelog.com/de/1.1.0/). Daten = Commit-Daten der lokalen Historie.

## [2.15.0] – 2026-12-30
### Hinzugefügt
- Experimentell → Hand & Finger: das Handtracking starten und beenden, zwischen Normal (alle Finger einzeln) und Safe (einfachere Griffe) umschalten. Python und alle Pakete liegen im Installationspaket, die App richtet sie selbst ein und repariert sie.
- Nachtrainiertes Erkennungsnetz im Installationspaket (CC BY-NC-SA 4.0, **nicht kommerziell**, siehe HandTracking/LIZENZ-MODELLE.md).

Mit vier Kameras läuft das Handtracking nur mit eigener Kamera-Einmessung; ohne sie mit den zwei Kameras von SteamVR.

## [2.14.2] – 2026-12-31
### Behoben
- Original-Treiber: Prüfsumme wird bei jedem Einsetzen geprüft, nicht nur beim Download.
- Treiberwechsel nur noch bei der unterstützten Sony-Version; immer nur ein Tausch gleichzeitig.
- Sicherungen vom Treiberwechsel werden nicht mehr automatisch aufgeräumt.
- Gemoddeter Treiber wird auch nach einem unterbrochenen Tausch erkannt.

Noch nicht mit Brille getestet.

## [2.14.1] – 2026-12-31
### Geändert
- Der eigene Treiber heißt in App und Texten „Gemoddeter Treiber“.

## [2.14.0] – 2026-12-31
### Neu
- Seite „System“: Umschalter „Gemoddeter Treiber“ / „Original-Treiber“ (PSVR2 Toolkit v1.0.0-experimental-4, Download mit fester Prüfsumme). Beim Original sind die Funktionen ausgegraut, die es nur mit dem gemoddeten Treiber gibt.

Noch nicht mit Brille getestet.

## [2.13.0] – 2026-12-24
### Behoben
- App beendet die OpenVR-Verbindung, wenn SteamVR sich schließt (vorher wurde sie hart beendet).
- Deinstallation stellt den Sony-Treiber zuverlässig wieder her; ein Update bricht bei laufendem Spiel nicht mehr halb ab.
- Treiber: Speicherfehler beim Controller, Endlos-Warten beim Start und abgeschnittene Verzerrungswerte der rechten Kamera; SHA-256-Prüfung der Sony-DLL.
### Entfernt
- PowerShell-Konsolenversion, OpenVR-/OpenXR-Testszenen, ungenutzte Testschalter und toter Code.

Noch nicht mit Brille getestet.

## [2.12.8] – 2026-12-24
### Neu
- Schalter „Blickpunkt anzeigen“ auf der Seite „Blick & Lidschlag“ (Standard: aus; noch nicht mit Brille getestet).

## [2.12.7] – 2026-12-24
### Geändert
- Blickpunkt im SteamVR-Menü folgt der angeschauten Menüfläche und bleibt knapp davor: so weit hinten wie möglich, ohne dahinter zu verschwinden (noch nicht mit Brille getestet).

## [2.12.6] – 2026-12-24
### Behoben
- Blickpunkt im SteamVR-Menü liegt jetzt knapp vor der Menüfläche (0,95 m statt 0,5 m): kein Schielen und kein seitlicher Versatz zum Klickpunkt mehr (mit Brille geprüft).

## [2.12.5] – 2026-12-24
### Geändert
- SteamVR-Menü ohne Controller: Dort steht jetzt der eigene Blickpunkt; der virtuelle Controller meldet sich nur zum Klicken kurz an, so bleibt sein Laserstrahl weg (mit Brille geprüft).

## [2.12.4] – 2026-12-24
### Hinzugefügt
- Blick & Lidschlag: Schalter „Laserstrahl ausblenden“ gegen die zwei Striche neben dem Punkt. Gilt für alle Controller und wirkt nach einem SteamVR-Neustart; beim Ausschalten und beim Deinstallieren kommen die vorherigen Werte zurück.

## [2.12.3] – 2026-12-24
### Behoben
- Mit Blick-Funktionen an stand ein weißer Controller im Sichtfeld: Der virtuelle Controller hat jetzt ein unsichtbares Modell.
- Der virtuelle Controller zeigt im SteamVR-Status ein Auge statt eines grauen Sechsecks (Bilder aus dem Handtracking-Treiber; ohne ihn bleibt das Standardsymbol).

## [2.12.2] – 2026-12-24
### Geändert
- Virtueller Controller: Der Laserstrahl beginnt jetzt 0,5 m vor dem Gesicht und ist dadurch kaum noch zu sehen (noch nicht mit Brille getestet).

## [2.12.1] – 2026-12-24
### Behoben
- Ohne Controller war im SteamVR-Menü (z. B. nach 4× blinzeln) kein Punkt da und nichts auswählbar: Der virtuelle Controller bleibt jetzt auch im Menü an (mit Brille geprüft).
- Der Blickpunkt bleibt auch in nicht freigegebenen Spielen sichtbar; Klicken bleibt dort gesperrt.

## [2.12.0] – 2026-12-23
### Hinzugefügt
- Blick & Lidschlag: „Blinzeln einmessen“ mit Ansagen. Misst normales und absichtliches Blinzeln, schlägt die Pause zwischen zwei Lidschlägen vor und übernimmt sie erst nach Bestätigung. Währenddessen lösen Blinzeln und Verweil-Klick nichts aus (braucht den Eigenbau-Treiber aus dieser Version).

## [2.11.0] – 2026-12-23
### Geändert
- Geschlossene Augen zählen wieder als genau ein Lidschlag, egal wie lange (Regel „ab 0,33 s doppelt“ entfernt).
- Ein kurzes Öffnen ab etwa 16 ms trennt zwei Lidschläge (vorher 20 ms).

## [2.10.0] – 2026-12-23

- Mixed Reality (weiter „Experimentell“): deutlich schärferes Kamerabild, weil das Rohbild der unteren Kameras selbst entzerrt wird. Die Durchsicht bleibt an. Nach dem Update unter Mixed Reality „Layer aktualisieren“ drücken.
- Nutzt das Handtracking die vier Kameras, sagt die Seite das, statt nur „kein Kamerabild“ zu melden.

## [2.9.0] – 2026-12-23

- Umschalter „Standard / Erweitert" unten im Menü: „Erweiterte Einstellungen" und „Experimentell" nur bei „Erweitert".
- Menü: „System" steht unter „Start", die Seite „Erweiterte Einstellungen" heißt „Controller & Vibration".
- Spiele: Einträge lassen sich aus der Liste entfernen (nichts auf der Festplatte wird geändert).
- Foveated Rendering: „Entfernen" trägt den Eintrag auch aus, wenn Spiel oder Original fehlen.
- Einrichtung: Tastenkürzel stehen unten. Testen-Knopf der Vibration hat normale Größe.

## [2.8.0] – 2026-12-23
### Hinzugefügt
- Blick & Lidschlag pro Spiel freigeben (Reiter „Spiele“). Ohne Freigabe bleibt im Spiel nur 4× blinzeln (SteamVR-Menü); mit echten Controllern ruht alles. Dafür muss die App laufen.
- Schnelles Blinzeln: Ein Schließen ab 0,33 s zählt als zwei Lidschläge (der Sensor sieht das Auge dazwischen nicht offen).
- Ladekreis um den Blickpunkt: füllt sich während der Verweilzeit, auch im SteamVR-Menü.
- Virtueller Controller am Kopf (nur mit eingeschalteter Blick-Option und ohne andere Controller): Bestätigen und Kontextmenü kommen als Trigger bzw. Grifftaste auch in Apps an.
### Geändert
- Standardbelegung: 2× blinzeln = Bestätigen (Trigger / linke Maustaste), 3× = Kontextmenü (Griff / rechte Maustaste), 4× = SteamVR-Menü. Belegungen heißen jetzt nach ihrer Wirkung.

## [2.7.0] – 2026-12-23

- Sticks: neuer Regler „Höchsttempo" (20–100 %, Standard 100 %); braucht den neuen Eigenbau-Treiber.
- Menü neu gegliedert: Seite „Feinabstimmung" heißt „Erweiterte Einstellungen", „Blick & Lidschlag" ist eine eigene Seite, Brillen-Vibration steht bei „SteamVR & Brille", „Einrichtung" steht unter „Start", Reiter in der Reihenfolge Einrichten, Einstellen, Prüfen, Erweitert, neuer Bereich „Experimentell" (Mixed Reality, Hand & Finger als Platzhalter).
- Versionsnummer steht oben in der Titelzeile.
### Behoben
- Punkt ohne Controller: Im SteamVR-Menü nur noch der Punkt von SteamVR (unserer lag dort hinter dem Menü).
- Verweil-Klick und Lidschlag wirken ohne SteamVR-Neustart nach dem Einschalten.

## [2.6.0] – 2026-12-23

### Hinzugefügt
- Sind die Controller aus und eine der beiden Funktionen an, bleibt ein Punkt in der Blickmitte sichtbar, auch in Spielen (die App muss laufen).
- Verweil-Klick (Feinabstimmung, Standard aus): Sind die Controller aus, klickt der Kopf-Zeiger nach einstellbarer Ruhezeit (Standard 5 s).
- Lidschlag-Befehle (Standard aus), vorbelegt und änderbar: 2× = Klick am Kopf-Zeiger, 3× = SteamVR-Menü, 4× = Zentrieren; auch Tasten wählbar.

## [2.5.0] – 2026-12-23
### Hinzugefügt
- Sprungwächter (Feinabstimmung, Standard aus): fängt Positionssprünge der Kamera-Ortung ab, wenn der Beschleunigungssensor ruhig bleibt; echte Bewegung läuft unverändert durch, die Hand gleicht sich nach 0,1–0,5 s weich an.
### Geändert
- Controller-Test: Sprünge zählen ab 8 cm (vorher 12 cm), wie die Aufzeichnung im Treiber; ohne Aufzeichnung steht nicht mehr „Keine Sprünge“.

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
