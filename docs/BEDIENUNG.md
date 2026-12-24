# Bedienung

> Bilder: Version 2.11.0, aufgenommen bei beendetem SteamVR auf dem Entwicklungs-PC; einzelne Ordnerpfade sind aus den Bildern entfernt.

## Erste Schritte

1. SteamVR starten, Brille aufsetzen.
2. **Einrichtung**: Raumkalibrierung und Blick-Kalibrierung (je einmalig).
3. **Headset-Test**: prüft die Brille komplett – oder **Gesamttest** für alle Prüfungen auf einen Knopf.
4. **Controller & Vibration**: Zitterfilter, Sticks, Trigger, Finger, Vibration.

## Menü

Unten im Menü schaltet **Standard / Erweitert** zwischen der kurzen und der vollständigen Ansicht um. „Erweiterte Einstellungen“ und „Experimentell“ gibt es nur unter **Erweitert**; die dortigen Einstellungen wirken auch ausgeblendet weiter.

  ![Menü Standard](screenshots/00-menue-standard.png)

## Seiten

### Start
- **Übersicht** – Zustand von SteamVR, Brille und PC auf einen Blick.

  ![Übersicht](screenshots/01-uebersicht.png)

- **Einrichtung** – Zentrieren, Höhe, Raum- und Blick-Kalibrierung; Tastenkürzel.

  ![Einrichtung](screenshots/04-einrichtung.png)

- **System** – Windows, NVIDIA-Treiber, SteamVR-Dienst; meldet, wenn Steam den Toolkit-Treiber ersetzt hat.

  ![System](screenshots/08-system.png)

### Einstellen
- **SteamVR & Brille** – Bildrate, Auflösung, Motion Smoothing, Standby und Brillen-Vibration. Gilt für alle Spiele ohne eigene Einstellung.

  ![SteamVR & Brille](screenshots/02-steamvr-brille.png)

- **Spiele** – Werte pro Spiel (wirken beim nächsten Spielstart), Freigabe für Foveated Rendering sowie Blick & Lidschlag, Einträge aus der Liste entfernen (auf der Festplatte ändert sich nichts).

  ![Spiele](screenshots/03-spiele.png)

### Erweiterte Einstellungen
- **Controller & Vibration** – Zitterfilter, Sprungwächter (Standard aus), Sticks mit Höchsttempo, Trigger, Fingersensoren, Vibration. Regler wirken erst nach **Übernehmen**.

  ![Controller & Vibration](screenshots/05-feinabstimmung.png)

- **Blick & Lidschlag** – Bedienen ohne Controller, beides anfangs aus. Braucht den mitgelieferten Treiber und die laufende App.
  - **Verweil-Klick:** Punkt auf einen Knopf richten und ruhig halten (Standard 5 s); ein Ring zeigt die Restzeit.
  - **Lidschlag-Befehle:** 2× Bestätigen, 3× Kontextmenü, 4× SteamVR-Menü (änderbar). Geschlossene Augen zählen als ein Lidschlag.
  - **Blickpunkt anzeigen:** weißer Punkt in der Blickmitte samt Ladekreis (Standard: aus). Ohne ihn arbeiten Verweil-Klick und Lidschlag weiter.
  - **In Spielen** pausiert, bis das Spiel im Reiter „Spiele“ freigegeben ist; nur 4× bleibt. Mit eingeschalteten Controllern ruht alles.
  - **Virtueller Controller** am Kopf: Zeiger im SteamVR-Menü (mit Brille geprüft), Bestätigen und Kontextmenü auch in Apps (dort noch nicht mit Brille getestet).
  - **Laserstrahl ausblenden** (ab 2.12.4, anfangs aus): entfernt die zwei kleinen Striche neben dem Punkt. Gilt auch für echte Controller und wirkt nach einem SteamVR-Neustart.
  - **Blinzeln einmessen** (ab 2.12.0, noch nicht mit Brille getestet): geführte Messung mit Ansagen, etwa zweieinhalb Minuten. Der vorgeschlagene Wert gilt erst nach **übernehmen**; lässt sich absichtliches nicht sicher von normalem Blinzeln trennen, wird nichts geändert. Messwerte werden nicht gespeichert.

  ![Blick & Lidschlag](screenshots/15-blick-lidschlag.png)

- **Foveated Rendering** – Nur dort scharf rendern, wo man hinschaut (Eye-Tracking + Variable Rate Shading). Spiele einzeln freigeben.

  ![Foveated Rendering](screenshots/06-foveated-rendering.png)

### Prüfen & Messen
- **Gesamttest** – Alle Prüfungen nacheinander mit klarem Ergebnis.

  ![Gesamttest](screenshots/09-gesamttest.png)

- **Headset-Test** – Anschluss, Sensoren, Display, Vibration, Eye-Tracking, Tracking.

  ![Headset-Test](screenshots/11-headset-test.png)

- **Controller-Test** – Kamera-Test, Tausch-Test und Verbindungstest der Sense-Controller.

  ![Controller-Test](screenshots/12-controller-test.png)

- **Messung & Optimal** – Echte Frame-Zeiten aus SteamVR messen; Hz und Auflösung pro Spiel anpassen.

  ![Messung & Optimal](screenshots/10-messung-optimal.png)

### Experimentell
- **Mixed Reality** – Kamerabild an gewählten Stellen ins Spiel einblenden, nur in freigegebenen OpenXR-Spielen. Graues Bild, angenommene Entfernung, keine Verdeckung.

  ![Mixed Reality](screenshots/07-mixed-reality.png)

- **Hand & Finger** – Platzhalter; in der App noch nicht eingebaut.

  ![Hand & Finger](screenshots/16-hand-finger.png)

### Verwalten
- **Sicherungen** – Jede Änderung wird vorher gesichert und ist wiederherstellbar.

  ![Sicherungen](screenshots/13-sicherungen.png)

- **Protokoll** – Alles, was die App in dieser Sitzung getan hat (auch in `PSVR2-Master-Toolkit.log`).

  ![Protokoll](screenshots/14-protokoll.png)

## Tastenkürzel (systemweit, auch im Spiel)

| Kürzel | Aktion |
|---|---|
| `Strg+Alt+Z` | Zentrieren |
| `Strg+Alt+↑ / ↓` | Höhe ändern |
| `Strg+Alt+← / →` | Drehen |
| `Strg+Alt+F` | Zitterfilter an/aus |
| `Strg+Alt+V` | Brillen-Vibration |
| `Strg+Alt+G` | Blick-Kalibrierung |
| `Strg+Alt+R` | Raumkalibrierung |

Jede Aktion bestätigt sich per Sprachansage. Die vollständige Liste steht in der App unter **Einrichtung**.

## Konsolenversion

`Start.cmd` startet die ältere PowerShell-Konsolenversion (`PSVR2-FramePacer.ps1`, PowerShell 7). Sie nutzt dasselbe Sicherungsformat.
