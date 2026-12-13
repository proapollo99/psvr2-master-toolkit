# Schnittstelle für die PSVR2 Master Tools

Ordner `%LOCALAPPDATA%\Programs\PSVR2-Master-Toolkit\MixedReality\` (`<MR>`):

| Datei | Wer schreibt | Inhalt |
|---|---|---|
| `<MR>\mr_region.ini` | App, Nutzer, Demo (Menü in der Brille) | Einstellungen |
| `<MR>\mr_status.ini` | Layer (je laufendes Spiel) | Zustand, höchstens alle 2 s |
| `<MR>\mr_layer.log`, `.log.old` | Layer | Ereignisse, ab 256 KB rotiert |
| `<MR>\bin\` | Installationsskript | `XR_APILAYER_mr_region.dll`, `.json`, `openvr_api.dll` |

Anderer Ort für Tests: Umgebungsvariable `MR_REGION_INI` (absoluter Pfad der INI; Status und Protokoll liegen daneben).

## Einstellungen `mr_region.ini`

- Textdatei, UTF-8 (BOM erlaubt), `\n` oder `\r\n`, höchstens 64 KiB. `#` beginnt einen Kommentar.
- `schema_version = 1`. Eine höhere Zahl wird gemeldet (Log/Konsole), bekannte Schlüssel gelten weiter.
- **Schreiben nur atomar**: in eine Datei im selben Ordner schreiben, dann mit `File.Move(tmp, ini, overwrite)` bzw.
  `MoveFileEx(REPLACE_EXISTING)` ersetzen. Direktes Überschreiben kann der Layer halb gelesen sehen (leere oder
  unvollständige Datei wird ignoriert, der letzte Stand bleibt).
- **Hot-Reload**: der Layer prüft den Zeitstempel einmal pro Sekunde, die Demo ebenso. Ein neuer Stand beginnt bei
  den Standardwerten; gestrichene Zeilen gelten wieder als Standard, ungültige Zeilen werden ignoriert und im
  Protokoll gemeldet. Nie ein Absturz wegen Inhalt.
- Unbekannte Schlüssel und Kommentare dürfen stehen bleiben; die Demo ändert beim Speichern nur Schlüssel, die der
  Nutzer in der Brille geändert hat.
- Alle Schlüssel, Standardwerte und Bereiche: [README.md](README.md), Abschnitte „Einstellungsdatei“.

Kurzfassung:

```ini
schema_version = 1
enabled = true          # Hauptschalter des Layers
allowed_apps =          # Layer zeichnet nur in diesen Programmen: spiel.exe; anderes.exe  ("*" = alle). Leer = in keinem Spiel
mode = window           # off | window | box (nur für Dateien ohne [regionN])
camera = true
camera_distance = 1.5   # 0.3..20 m
floor_height = auto     # oder -5..5 m
# Bild
preset = eigene         # eigene | normal | dunkel | kontrast | rauscharm
brightness = 0          # -0.5..0.5
contrast = 1            # 0.2..3
gamma = 1               # 0.3..3
exposure = 0            # -3..3
sharpness = 0           # 0..2
denoise = 0             # 0..1
tint = none             # none | warm | green | blue | amber
image_invert = false
smooth = false
camera_zoom = 1         # 0.5..4
camera_offset_x = 0     # -0.5..0.5
camera_offset_y = 0
region_list = true      # gesetzt, sobald [regionN] benutzt werden
[region1]               # 1..16, alle aktiven werden vereinigt
type = window           # window | ellipse | box | sphere | custom
enabled = true
invert = false          # nur window/ellipse/custom
x = 0.5                 # window/ellipse/custom: Anteil 0..1; box/sphere: Meter
y = 0.5
z = 0                   # nur box/sphere
width = 0.4
height = 0.4
depth = 0.4             # nur box/sphere
yaw_deg = 0             # nur box/sphere
feather = 0.03          # nur window/ellipse/custom, 0..0.5
points = 0,-0.5; 0.5,0.5; -0.5,0.5   # nur custom: 3..16 Eckpunkte "x,y;", relativ zur Mitte, je -0.5..0.5
                                      # (x rechts, y unten, Punkt als Dezimalzeichen), gestreckt auf width x height;
                                      # ungueltig -> gemeldet, Standard ist ein Sechseck; Gerade-ungerade-Regel
anchor = view           # nur window/ellipse/custom: view = am Kopf, world = an einem Raumpunkt fixiert
anchor_req = 0          # ganze Zahl >= 0; jede neue Nummer loest ein erneutes Festlegen aus
anchor_dist = 1.0       # Tiefe des Raumpunkts in m (0.2..20); width/height gelten in diesem Abstand
```

Im Raum fixieren (`anchor = world`): Der Layer wartet nach einer neuen `anchor_req` 5 s (Form haengt solange am
Kopf, Zeit zum Hinschauen), legt dann den Punkt in Blickrichtung `x`/`y` (Anteil des Blickfelds) im Abstand
`anchor_dist` fest und zeichnet die Form als Schild, das dem Punkt zugewandt bleibt: Mitte = Bildpunkt des Punkts,
Groesse umgekehrt zur Tiefe. Hinter dem Kopf wird nichts gezeichnet; Tiefentest gegen Spielobjekte gibt es nicht.
Der Punkt steht in `mr_anchor.ini` neben `mr_region.ini` (`[regionN]`, `req`, `pos = x, y, z`, y ueber dem Boden;
vom Layer verwaltet, nicht von Hand aendern) und gilt nach einem Neustart weiter, solange der Bezugsraum des Spiels
gleich bleibt (Stage-Raum; im Local-Raum liegt der Nullpunkt je Sitzung anders). Fehlt der Eintrag oder weicht `req`
von `anchor_req` ab, wird neu festgelegt. Quader/Kugel sind immer im Raum, `anchor` wirkt dort nicht.

Neuen Bereich anlegen: freie Nummer 1..16 wählen, Abschnitt schreiben (und `region_list = true`). Löschen:
Abschnitt entfernen. Ist die letzte Aussparung weg, muss `region_list = true` stehen bleiben, sonst gilt wieder
das alte Einzelfenster.

## Zustand `mr_status.ini`

```ini
schema_version = 1
time_utc = 1765000000    # Unixzeit der letzten Aktualisierung
pid = 12345
app = Spiel.exe
api = d3d11              # d3d11 | d3d12 | none
state = active           # active | idle | disabled | closed
reason = ...             # warum idle/disabled (Text)
fps = 89.9               # Bilder pro Sekunde im Spiel (letzte 2 s)
layer_ms = 0.41          # CPU-Zeit des Layers je Bild (nur aktive Bilder)
regions = 2              # gezeichnete Aussparungen
```

- `active`: Layer zeichnet. `idle`: Spiel läuft, Layer zeichnet nichts (z. B. `enabled = false`, keine Kamera).
  `disabled`: Layer hat sich wegen eines Fehlers für diese Sitzung abgeschaltet (`reason`). `closed`: Sitzung beendet.
- Gilt als **nicht laufend**, wenn `time_utc` älter als etwa 6 s ist (Spiel beendet oder abgestürzt).
- Läuft mehr als ein OpenXR-Spiel, steht der Stand des zuletzt schreibenden (`pid`).
- Nur lesen, nie schreiben. Lesefehler (Datei gerade ersetzt) einfach beim nächsten Mal wiederholen.

## Abschalten

0. Standard ist **aus für alle Spiele**: der Layer zeichnet nur in Programmen aus `allowed_apps` (Dateiname, `;` oder `,` getrennt).
1. `enabled = false` in der INI (ohne Neustart, nach etwa 1 s).
2. Umgebungsvariable `DISABLE_XR_APILAYER_MR_REGION=1` (der Loader lädt den Layer dann nicht).
3. Registry-Wert unter `HKCU\Software\Khronos\OpenXR\1\ApiLayers\Implicit` mit dem Pfad
   `<MR>\bin\XR_APILAYER_mr_region.json` entfernen (macht `Deinstallieren-MR-Layer.ps1`).

## Anbindung an die vorhandenen Teile der App

Registrieren/Abmelden folgt dem Muster von `Core\Foveated.cs` (HKCU, DWORD 0); Installationspfad wie
`Paths.ModulBin` des Foveated-Moduls, nur mit Ordner `MixedReality`. Die genuine `openvr_api.dll` liegt
neben der Layer-DLL (nicht der Foveated-Proxy).
