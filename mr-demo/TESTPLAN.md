# Testplan im Headset

Start (SteamVR läuft):

```powershell
Set-Location "D:\root\+\PSVR2-FramePacer"
.\mr-demo\build\Release\mr_demo.exe
```

| Nr. | Tun | Erwartet |
|---|---|---|
| 1 | Links Quadrat zweimal | Erst überall Kamerabild, dann wieder Aussparung in dunkler Welt |
| 2 | Rechts Trigger, dann rechts Kreuz | Anker-Würfel bleibt im Raum stehen; Kreuz löscht |
| 3 | Links Dreieck | Menü links vor dem Kopf, lesbar; oranger Rahmen um die gewählte Aussparung |
| 4 | Linken Stick hoch/runter und links/rechts | Zeile wandert; Helligkeit, Kontrast usw. wirken sofort im Kamerabild |
| 5 | Voreinstellung durchschalten | `dunkel` heller, `Kontrast` härter, `rauscharm` ruhiger |
| 6 | Rauschfilter 1, dann Hand vor der Kamera bewegen | Ruhigeres Bild, kein deutliches Nachziehen |
| 7 | „Neu: Fenster“, „Neu: Ellipse“, „Neu: Quader“, „Neu: Kugel“ je mit rechtem Trigger | Vier zusätzliche Aussparungen; Quader/Kugel am rechten Controller |
| 8 | Linken Trigger halten und bewegen (an Quader/Kugel; auch bei gewähltem Fenster) | Aussparung folgt und bleibt beim Loslassen |
| 9 | Rechter Stick | Größe bzw. Drehung ändert sich gleichmäßig |
| 10 | „aktiv“ umschalten, „Aussparung löschen“ | Wirkt nur auf die gewählte |
| 11 | Menü schließen, Demo mit Strg+C beenden, neu starten | Alles ist wie vorher |
| 12 | `camera_distance`, `camera_flip`, `camera_swap`, `floor_height` in der INI ändern | Wie in der README beschrieben, Standardwerte passen |
| 13 | Ein bis zwei Minuten laufen lassen | Konsole: Bildrate gleich dem Headset-Takt |

Einstellungsdatei:

```powershell
notepad $env:LOCALAPPDATA\Programs\PSVR2-Master-Toolkit\MixedReality\mr_region.ini
```

Bitte zu jeder Nummer „ok“ oder kurz, was stattdessen passiert, und bei Fehlern die Konsolenausgabe mitschicken.
