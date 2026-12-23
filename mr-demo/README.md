# MR-Demo (PSVR2, SteamVR, OpenXR)

Zeigt virtuelle Objekte in der echten Umgebung. Frei wählbare Bereiche werden aus der virtuellen Welt
ausgespart und durch das Kamerabild ersetzt. Das Kamerabild lässt sich dabei verbessern.

## Voraussetzungen

- SteamVR als aktive OpenXR-Runtime, Room View (Kamera) in SteamVR funktioniert.
- Kein Zusatzprogramm nötig: Meldet SteamVR nur `OPAQUE`, holt die Demo das Kamerabild selbst über
  OpenVR („Eigener Passthrough aktiv“ in der Konsole). Die `openvr_api.dll` wird beim Bauen aus
  `FoveatedModul\deps\openvr` neben die exe kopiert.
- Bietet die Runtime selbst `ALPHA_BLEND` oder `ADDITIVE` an, wird stattdessen das verwendet.

## Bauen und starten

```powershell
cmake -S mr-demo -B mr-demo\build -G "Visual Studio 17 2022" -A x64
cmake --build mr-demo\build --config Release
.\mr-demo\build\Release\mr_demo.exe
```

Beenden mit Strg+C (zweimal, falls SteamVR hängt). Schlägt der Bau mit `LNK1104` fehl, läuft die Demo noch.

Selbsttest ohne Headset (Einstellungsdatei, Menülogik, Masken und Bildverbesserung auf dem Software-Rasterizer):

```powershell
.\mr-demo\build\Release\mr_demo.exe --selftest
```

Testbilder ohne Headset (`frame*.bmp` neben der exe, Kamera als Prüfmuster); `--mode window`, `box`,
`multi` (vier Formen) oder `menu`:

```powershell
.\mr-demo\build\Release\mr_demo.exe --dump-frame --mode menu
```

Prüfliste für die Brille: [TESTPLAN.md](TESTPLAN.md).

## Controller (PSVR2 Sense)

| Eingabe | Menü zu | Menü offen |
|---|---|---|
| Links Dreieck | Menü öffnen | Menü schließen (speichert) |
| Links Quadrat | Aussparungen an/aus (ändert die Datei nicht) | wie links |
| Rechts Kreuz | Anker-Würfel löschen | wie links |
| Rechter Trigger | Anker-Würfel setzen | Zeile ausführen („Neu: …“, „Aussparung löschen“) oder Wert weiterschalten |
| Linker Trigger halten | alte Einzelschlüssel mit `mode = box`: Quader ziehen | Aussparung greifen und verschieben |
| Linker Stick | – | hoch/runter: Zeile, links/rechts: Wert (halten wiederholt) |
| Rechter Stick | – | Quader/Kugel: hoch/runter Größe, links/rechts Drehung. Fenster/Ellipse/Eigene Form: Breite und Höhe |

Das Menü steht links vor dem Kopf. Die gewählte Aussparung hat einen orangen Rahmen.

- Greifen: Liegt ein Quader oder eine Kugel in Reichweite der linken Hand, wird diese genommen, sonst die
  gewählte. Quader/Kugel folgen der Hand (Position und Drehung um die Hochachse), Fenster/Ellipse folgen der
  Zielrichtung des Controllers.
- Freihand: Zeile „Neu: Freihand zeichnen“ wählen, rechten Trigger halten und den Umriss mit dem Controller im
  Blickfeld nachfahren (orange Punkte), loslassen. Daraus wird eine eigene Form mit höchstens 16 Punkten; zu kleine
  oder zu kurze Striche werden verworfen. Danach lässt sie sich wie unten beschrieben nachbessern.
- Eigene Form: „Neu: Eigene Form“ legt ein Sechseck an. Zeile „Eckpunkt“ wählt den Punkt (weißes Quadrat),
  „Punkt einfügen“ teilt die Kante zum nächsten Punkt (bis 16), „Punkt löschen“ entfernt ihn (mindestens 3).
  Zielt der Controller beim Greifen auf einen Eckpunkt, wird nur dieser verschoben, sonst die ganze Form.
  Größe: rechter Stick (Breite/Höhe). Eine eigene Form kann auch in der App („Mixed Reality“, Karte
  „Eigene Form“) mit der Maus gezeichnet werden.
- Im Raum fixieren (Fenster/Ellipse/Eigene Form): Zeile „Position“ schaltet zwischen Kopf und Raum, „hier fixieren“
  (R-Trigger) legt die Form an der Stelle fest, auf die ihre Mitte gerade zeigt (Demo sofort, der Layer im Spiel nach
  5 s). Sie bleibt dann beim Kopfdrehen stehen, wird mit dem Abstand kleiner und größer und verschwindet hinter dem
  Kopf. Fixierte Formen lassen sich nicht greifen: erst auf „Kopf“ stellen, verschieben, wieder fixieren.
- Neue Quader und Kugeln entstehen am rechten Controller, neue Fenster und Ellipsen in der Bildmitte.
- Änderungen werden etwa 0,7 s nach der letzten Eingabe gespeichert, außerdem beim Schließen und Beenden.

## Einstellungsdatei `mr_region.ini`

Pfad: `%LOCALAPPDATA%\Programs\PSVR2-Master-Toolkit\MixedReality\mr_region.ini` (Konsole zeigt ihn beim Start;
derselbe Ordner wie bei den PSVR2 Master Tools). Eine ältere Datei aus `%LOCALAPPDATA%\PSVR2-MR` oder neben der exe
wird beim ersten Start einmalig übernommen. Anderer Ort: Umgebungsvariable `MR_REGION_INI` (voller Pfad).

Öffnen:

```powershell
notepad $env:LOCALAPPDATA\Programs\PSVR2-Master-Toolkit\MixedReality\mr_region.ini
```

Änderungen wirken nach etwa einer Sekunde. Ungültige Zeilen werden gemeldet und ignoriert (es gilt der Standardwert), ebenso gestrichene Zeilen. Werte
außerhalb der Grenzen werden begrenzt. Dezimaltrennzeichen: Punkt oder Komma. Höchstens 64 KiB.

### Allgemein

| Schlüssel | Standard | Bedeutung |
|---|---|---|
| `schema_version` | `1` | Formatstand |
| `enabled` | `true` | Hauptschalter für den OpenXR-Layer |
| `allowed_apps` | leer | Programme (Dateiname, mit `;` getrennt, `*` = alle), in denen der Layer zeichnen darf. Leer = in keinem Spiel |
| `mode` | `window` | `off` = Hintergrund komplett echt; `window`/`box` = Aussparungen an |
| `camera` | `true` | eigenen Kamera-Passthrough verwenden |
| `camera_distance` | `1.5` | angenommene Entfernung der Umgebung in Metern (0.3..20) |
| `camera_flip`, `camera_swap` | `false` | Bild auf dem Kopf bzw. Augen vertauscht |
| `floor_height` | `auto` | Höhe des echten Bodens in Metern (-5..5); `auto` = nach 1 s aus der Kopfhöhe |
| `debug_background` | `false` | Magenta/Cyan-Schachbrett statt der dunklen Welt |

### Bildverbesserung

Die Standardwerte lassen das Bild unverändert.

| Schlüssel | Standard | Bereich | Wirkung |
|---|---|---|---|
| `preset` | `eigene` | `eigene`, `normal`, `dunkel`, `kontrast`, `rauscharm` | eingebaute Voreinstellung; außer `eigene` ruhen die Werte darunter (Zoom/Versatz wirken immer) |
| `brightness` | `0` | -0.5..0.5 | Helligkeit |
| `contrast` | `1` | 0.2..3 | Kontrast |
| `gamma` | `1` | 0.3..3 | größer = dunkle Stellen heller |
| `exposure` | `0` | -3..3 | Belichtung in Blendenstufen |
| `sharpness` | `0` | 0..2 | Schärfen |
| `denoise` | `0` | 0..1 | Rauschfilter räumlich (kantenerhaltend) und zeitlich (bei Bewegung aus) |
| `tint` | `none` | `none`, `warm`, `green`, `blue`, `amber` | Einfärben |
| `image_invert` | `false` | | Negativ |
| `smooth` | `false` | | weiches Vergrößern (bikubisch) |
| `camera_zoom` | `1` | 0.5..4 | Ausschnitt vergrößern |
| `camera_offset_x`, `camera_offset_y` | `0` | -0.5..0.5 | Bildausschnitt verschieben |

Wer im Menü einen Bildwert ändert, während eine Voreinstellung aktiv ist, übernimmt deren Werte als eigene.

Voreinstellungen: `dunkel` = Belichtung +1, Gamma 1.3, Rauschfilter 0.6; `kontrast` = Kontrast 1.4,
Schärfe 0.8; `rauscharm` = Rauschfilter 0.8, weich.

### Aussparungen

Bis zu 16 Abschnitte `[region1]` bis `[region16]` am Ende der Datei. Alle aktiven werden vereinigt.

```ini
[region1]
type = ellipse
x = 0.5
y = 0.4
width = 0.5
height = 0.3

[region2]
type = box
x = 0
y = 0.8
z = -0.6
width = 0.8
height = 0.05
depth = 0.4
```

| Schlüssel | `window`, `ellipse`, `custom` (hängen am Kopf) | `box`, `sphere` (stehen im Raum) |
|---|---|---|
| `type` | Standard `window` | |
| `enabled` | `true` | `true` |
| `x`, `y` | Mitte als Anteil des Blickfelds 0..1, y von oben | Meter -50..50, y = Höhe über dem Boden |
| `z` | – | Meter, negativ = vorne |
| `width`, `height` | Anteil 0.01..1 | Meter 0.01..50 |
| `depth` | – | Meter 0.01..50 |
| `yaw_deg` | – | Drehung um die Hochachse |
| `feather` | weiche Kante 0..0.5 (Standard 0.03) | – |
| `invert` | `true`: außen echt, innen virtuell | – |
| `points` | nur `custom`: 3..16 Eckpunkte `x,y; x,y; …` relativ zur Mitte, je -0.5..0.5 (x rechts, y unten, Punkt als Dezimalzeichen); die Form wird auf `width` × `height` gestreckt | – |

Eigene Form (`type = custom`): Standard ist ein Sechseck. Ungültige `points` (weniger als 3, mehr als 16, kein
Zahlenpaar) werden gemeldet, dann gilt das Sechseck. Selbstschneidende Umrisse folgen der Gerade-ungerade-Regel:
doppelt umschlossene Flächen bleiben offen.

```ini
[region3]
type = custom
x = 0.5
y = 0.5
width = 0.4
height = 0.4
feather = 0.02
points = 0,-0.5; 0.5,0.5; -0.5,0.5   # Dreieck
```

Virtuelle Objekte, die näher als ein Quader oder eine Kugel sind, bleiben davor sichtbar.

Ohne Abschnitte (ältere Dateien) gilt wie bisher eine Aussparung: `mode = window` mit `window_center_x/y`,
`window_width/height`, `feather`, `invert` oder `mode = box` mit `box_x/y/z`, `box_width/height/depth`,
`box_yaw_deg`. Beim ersten Bearbeiten im Menü werden daraus Abschnitte (`region_list = true`); die alten
Schlüssel bleiben stehen, wirken dann aber nicht mehr.

## Boden

`auto` nimmt den Nullpunkt von SteamVR, wenn der Kopf mehr als 0,5 m darüber ist, sonst 1,6 m unter dem Kopf.
Sitzend `floor_height` selbst setzen.

## Leistung

Alle 15 s meldet die Konsole Bildrate, Headset-Takt und Rechenzeit je Bild (CPU-Seite; GPU-Zeit zeigt die
Leistungsanzeige von SteamVR). Rauschfilter und Schärfe kosten die meiste GPU-Zeit.

## Grenzen

- Der eigene Passthrough nimmt eine einheitliche Entfernung an (`camera_distance`). Zum Herumlaufen die
  Room-View der PSVR2 verwenden.
- Das Kamerabild der PSVR2 ist schwarzweiß; die Bildverbesserung kann keine Details erzeugen, die die Kamera
  nicht liefert. Scharf ist es nur mit `mr_camera.ini` (schreibt die App aus dem SteamVR-Protokoll): dann wird
  das Rohbild selbst entzerrt, sonst das gröbere Bild von SteamVR verwendet.
- Solange ein Programm die vier Kameras anfordert (Handtracking), kommt kein Kamerabild.
- `invert` gibt es nur für Fenster, Ellipse und eigene Form; Aussparungen drehen sich nur um die Hochachse.
- Nach „Recenter“ oder neuem Room-Setup können Anker und Quader/Kugeln verschoben sein.
- Menü und Greifen brauchen das Touch-Profil (PSVR2 Sense unter SteamVR liefert es).
- Ein fremder OpenXR-Passthrough-Layer ist nicht nötig. Das Installationsprogramm `passthrough-setup.exe`
  von `openxr-steamvr-passthrough` hat Windows Defender auf dem Entwicklungsrechner als
  `Trojan:Win32/Kepavll!rfn` gemeldet; nicht geprüft, ob Fehlalarm. Nicht installieren.
- Geht das D3D-Gerät verloren, beendet sich die Demo mit Fehlermeldung. Beenden von SteamVR bei laufender
  Demo ist nicht getestet.
- `camera` wirkt zur Laufzeit; war es beim Start `false`, die Demo neu starten.
- Kommt 0,5 s lang kein neues Bild, wird der Bereich schwarz statt ein altes Bild zu zeigen.

## OpenXR-Layer für fremde Spiele

`XR_APILAYER_mr_region.dll` legt dasselbe Kamerabild mit denselben Aussparungen und Bildeinstellungen über
OpenXR-Spiele (D3D11 und D3D12). Spieltexturen werden nicht verändert: Der Layer zeichnet in eigene Bilder und
hängt sie hinter das letzte Stereobild des Spiels an. Die Demo bleibt der Prüfstand: gleiche Datei, gleicher Kern.

Bauen: `cmake --build mr-demo\build --config Release` erzeugt `mr-demo\build\layer\Release\` mit DLL, Manifest
und `openvr_api.dll`. Test ohne Headset: `mr-demo\build\Release\mr_layer_test.exe`.

Installieren und entfernen (nur dieser Benutzer, kein Admin; der einzige Registry-Eintrag ist
`HKCU\Software\Khronos\OpenXR\1\ApiLayers\Implicit`):

```powershell
.\mr-demo\layer\Installieren-MR-Layer.ps1
.\mr-demo\layer\Deinstallieren-MR-Layer.ps1
```

Abschalten, ohne zu deinstallieren: `enabled = false` in der INI (wirkt nach etwa einer Sekunde) oder die
Umgebungsvariable `DISABLE_XR_APILAYER_MR_REGION=1`. Protokoll: `mr_layer.log` neben der INI (rotiert bei 256 KB).
Zustand für andere Programme: `mr_status.ini`, siehe [SCHNITTSTELLE.md](SCHNITTSTELLE.md).

Ausfallsicherheit: Jeder Fehler schaltet den Layer still ab, das Spiel läuft unverändert weiter. Der Layer
arbeitet nicht, wenn Easy Anti-Cheat oder BattlEye erkannt werden, und nicht innerhalb von `mr_demo.exe`
(Test dort: `MR_LAYER_IN_DEMO=1`).

Grenzen:

- Nur OpenXR-Spiele mit D3D11 oder D3D12. Vulkan, OpenGL und OpenVR-Spiele laufen unverändert durch.
- Das Kamerabild ist grau, die Entfernung eine Annahme (`camera_distance`).
- Das Kamerabild liegt immer über dem Spielbild; ein Spielobjekt, das näher ist als die Aussparung, verdeckt sie nicht
  (Tiefenvergleich ist nicht umgesetzt).
- Spiele mit eigenem Passthrough: dessen Bild und unseres liegen übereinander. In der INI `enabled = false` setzen.
- Anti-Cheat: Spiele, die fremde Layer melden oder verbieten, können dies als Manipulation werten. Der Layer
  hält sich nur an die erkannten Fälle zurück, nicht an alle.
- Legt ein Spiel nach dem ersten Kamerabild eine neue OpenXR-Instanz an, bleibt der Layer bis zum Neustart aus.
- Nicht in einem echten Spiel getestet, bevor es jemand ausprobiert hat (siehe TESTPLAN).