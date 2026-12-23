# Bedienung

> Bilder: Selbsttest der App (`--selftest`) vom 13.12.2026; Statusmeldungen zeigen den Zustand des Entwicklungs-PCs.

## Erste Schritte

1. SteamVR starten, Brille aufsetzen.
2. **Einrichtung**: Raumkalibrierung und Blick-Kalibrierung (je einmalig).
3. **Headset-Test**: prüft die Brille komplett – oder **Gesamttest** für alle Prüfungen auf einen Knopf.
4. **Controller & Vibration**: Zitterfilter, Sticks, Trigger, Finger, Vibration.

## Seiten

### Start
- **Übersicht** – Zustand von SteamVR, Brille und PC auf einen Blick.

  ![Übersicht](screenshots/01-uebersicht.png)


### Einstellen
- **SteamVR & Brille** – Bildrate, Auflösung, Zwischenbilder (Motion Smoothing) und Standby. Gilt für alle Spiele ohne eigene Einstellung.

  ![SteamVR & Brille](screenshots/02-steamvr-brille.png)

- **Spiele** – Bildrate, Auflösung und Motion Smoothing pro Spiel; wirkt beim nächsten Spielstart.

  ![Spiele](screenshots/03-spiele.png)

- **Einrichtung** – Zentrieren, Höhe, Raum- und Blick-Kalibrierung; vollständige Liste der Tastenkürzel.

  ![Einrichtung](screenshots/04-einrichtung.png)

- **Controller & Vibration** – Sticks (mit Höchsttempo), Handzittern, Trigger, Fingersensoren, Vibration. Regler wirken erst nach **Übernehmen**.

  ![Controller & Vibration](screenshots/05-feinabstimmung.png)

- **Foveated Rendering** – nur dort scharf rendern, wo man hinschaut (Eye-Tracking + Variable Rate Shading). Spiele einzeln freigeben.

  ![Foveated Rendering](screenshots/06-foveated-rendering.png)

- **Mixed Reality (Versuch)** – Kamerabild an gewählten Stellen ins Spiel einblenden, nur in freigegebenen Spielen. Experimentell: die Kameras der Brille reichen für gute Qualität nicht aus.

  ![Mixed Reality (Versuch)](screenshots/07-mixed-reality.png)

- **System** – Windows, NVIDIA-Treiber, SteamVR-Dienst; meldet, wenn Steam den Toolkit-Treiber ersetzt hat.

  ![System](screenshots/08-system.png)


### Prüfen & Messen
- **Gesamttest** – alle Prüfungen nacheinander mit klarem Ergebnis, ob etwas defekt ist.

  ![Gesamttest](screenshots/09-gesamttest.png)

- **Messung & Optimal** – echte Frame-Zeiten aus SteamVR messen; Hz und Auflösung pro Spiel automatisch anpassen. Wertet jeden verpassten Frame einzeln aus (GPU-Spitze, CPU, gebündelte Aussetzer).

  ![Messung & Optimal](screenshots/10-messung-optimal.png)

- **Headset-Test** – Anschluss, Sensoren (IPD-Rad, Näherungssensor), Display, Vibration, Eye-Tracking, Tracking, Kamera-Bereiche.

  ![Headset-Test](screenshots/11-headset-test.png)

- **Controller-Test** – findet Verbindungs- und Tracking-Abbrüche der Sense-Controller (live und aus dem Treiberprotokoll).

  ![Controller-Test](screenshots/12-controller-test.png)


### Verwalten
- **Sicherungen** – jede Änderung wird vorher gesichert; jeder Stand ist wiederherstellbar.

  ![Sicherungen](screenshots/13-sicherungen.png)

- **Protokoll** – alles, was die App in dieser Sitzung getan hat (auch in `PSVR2-Master-Toolkit.log`).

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
